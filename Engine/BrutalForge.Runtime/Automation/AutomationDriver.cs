using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Logging;
using BrutalForge.Runtime.Player;

namespace BrutalForge.Runtime.Automation;

/// <summary>Makes the step for one command from its JSON arguments.</summary>
public delegate AutomationStep AutomationCommandHandler(JsonObject arguments);

/// <summary>
/// Drives a window from scripted commands instead of the user's devices: holds a synthetic keyboard, mouse and text state,
/// turns it into one <see cref="PlayerInputSnapshot"/> per frame (the same frame the editor forwards to a player) and
/// carries out commands received by its <see cref="AutomationServer"/>. Cursor positions are framebuffer pixels, the same
/// coordinates as screenshots. Hosts add their own commands with <see cref="Register"/>. See AUTOMATION.md.
/// </summary>
/// <remarks>Create with <see cref="FromArguments"/> and call <see cref="Tick"/> once per frame on the window's thread.</remarks>
public sealed class AutomationDriver : IDisposable
{
    /// <summary>The port used when <c>--automation</c> names none.</summary>
    public const int DefaultPort = 47100;

    private sealed record Command(string Description, AutomationCommandHandler Handler);
    private sealed class Running(AutomationServer.Client? client, JsonNode? id, string name, AutomationStep step, double deadline)
    {
        public AutomationServer.Client? Client { get; } = client;
        public JsonNode? Id { get; } = id;
        public string Name { get; } = name;
        public AutomationStep Step { get; } = step;
        public double Deadline { get; } = deadline;
    }
    private sealed class Lane(AutomationServer.Client client)
    {
        public AutomationServer.Client Client { get; } = client;
        public readonly Queue<(JsonObject Request, string Name)> Pending = new();
        public Running? Current;
    }

    private readonly AutomationServer server;
    private readonly Dictionary<string, Command> commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, Lane> lanes = [];
    private readonly List<Running> background = [];
    private readonly bool[] controls = new bool[PlayerConnection.InputControlCount];
    private readonly List<uint> typed = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double lastClock;
    private float2 cursor, previousCursor, look;
    private float scroll;
    private uint[] text = [];
    private PlayerInputSnapshot snapshot;
    private bool disposed;

    private AutomationDriver(int port, string name)
    {
        server = new AutomationServer(port);
        Name = name;
        RegisterBuiltins();
        Active = this;
        DebugConsole.Runtime.Info($"Automation ({name}) listening on 127.0.0.1:{server.Port}.");
    }

    /// <summary>The driver of this process, or null when automation is off.</summary>
    public static AutomationDriver? Active
    {
        get; private set;
    }

    /// <summary>
    /// Starts automation when the command line has <c>--automation [port]</c> or the environment has
    /// <c>BRUTALFORGE_AUTOMATION=port</c>; returns null otherwise. <paramref name="name"/> names the host in replies.
    /// </summary>
    public static AutomationDriver? FromArguments(string[] args, string name)
    {
        if (Active != null)
            return Active;
        int? port = null;
        var index = Array.IndexOf(args, "--automation");
        if (index >= 0)
            port = index + 1 < args.Length && int.TryParse(args[index + 1], out var given) ? given : DefaultPort;
        else if (Environment.GetEnvironmentVariable("BRUTALFORGE_AUTOMATION") is { Length: > 0 } variable)
            port = int.TryParse(variable, out var given) ? given : DefaultPort;
        return port is { } chosen ? new AutomationDriver(chosen, name) : null;
    }

    /// <summary>The host's name: "player" or "editor".</summary>
    public string Name
    {
        get;
    }
    /// <summary>The TCP port clients connect to.</summary>
    public int Port => server.Port;
    /// <summary>Framebuffer pixels per window unit, set by the host each frame (above 1 on scaled displays).</summary>
    public float2 PixelScale { get; set; } = float2.One;
    /// <summary>The framebuffer size, set by the host each frame; commands clamp the cursor to it.</summary>
    public int2 FramebufferSize
    {
        get; set;
    }
    /// <summary>The synthetic cursor in framebuffer pixels.</summary>
    public float2 CursorPixels => cursor;
    /// <summary>Whether the fake cursor is drawn (the "cursor" command); hidden anyway while the pointer is captured.</summary>
    public bool CursorShown { get; set; } = true;
    /// <summary>Whether the game has captured the pointer (first-person look); set by the host.</summary>
    public bool PointerCaptured
    {
        get; set;
    }
    /// <summary>Whether the fake cursor should be drawn this frame.</summary>
    public bool CursorVisible => CursorShown && !PointerCaptured;
    /// <summary>Seconds since the last automated mouse press, for the click ripple.</summary>
    public double SecondsSinceClick => Time - lastClick;
    private double lastClick = double.NegativeInfinity;
    /// <summary>Whether a mouse button is held by automation (the cursor draws pressed).</summary>
    public bool MouseHeld => controls[349] || controls[350] || controls[351];
    /// <summary>
    /// When set, every frame lasts exactly this long: recordings stay smooth and timing stays repeatable however slowly frames
    /// render. The host applies it to its frame time.
    /// </summary>
    public double? FixedFrameSeconds
    {
        get; set;
    }
    /// <summary>Automation time in seconds: frame times added up (fixed while <see cref="FixedFrameSeconds"/> is set).</summary>
    public double Time
    {
        get; private set;
    }
    /// <summary>This frame's duration in seconds.</summary>
    public float DeltaSeconds
    {
        get; private set;
    }
    /// <summary>Frames ticked so far.</summary>
    public long Frame
    {
        get; private set;
    }
    /// <summary>The input frame built by the last <see cref="Tick"/>.</summary>
    public PlayerInputSnapshot Snapshot => snapshot;
    private IReadOnlyList<InputDemo.Frame>? demo;
    private int demoFrame;
    private float demoDrift;

    /// <summary>Whether an input demo is being replayed (<see cref="PlayDemo"/>).</summary>
    public bool PlayingDemo => demo != null;
    /// <summary>Frames of the demo replayed so far.</summary>
    public int DemoFrame => demoFrame;
    /// <summary>The largest checkpoint correction during the replay, in metres.</summary>
    public float DemoDrift => demoDrift;
    /// <summary>Raised on the frame after the last demo frame was replayed.</summary>
    public event Action? DemoFinished;

    /// <summary>
    /// Replays <paramref name="recording"/> from the next frame: its input and frame times replace the automation's own,
    /// and its checkpoints correct drift (<see cref="InputDemo.ApplyCheckpoint"/>). Start it on the first frame of the
    /// same level the demo was recorded on.
    /// </summary>
    public void PlayDemo(InputDemo.Demo recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        if (recording.Frames.Count == 0)
            throw new InvalidOperationException("The demo has no frames.");
        demo = recording.Frames;
        demoFrame = 0;
        demoDrift = 0;
        // The session reads the frame time before this driver ticks, so each frame's time is set a frame ahead.
        FixedFrameSeconds = demo[0].Seconds;
    }

    /// <summary>Extra fields the host adds to the "state" reply.</summary>
    public Action<JsonObject>? DescribeState
    {
        get; set;
    }

    /// <summary>Adds or replaces a command. Handlers run on the window thread and may return multi-frame steps.</summary>
    public void Register(string name, string description, AutomationCommandHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        commands[name] = new Command(description, handler);
    }

    /// <summary>Starts a command as if a client had sent it; for scripts run inside the host.</summary>
    public AutomationStep Create(JsonObject request)
    {
        var name = (string?)request["cmd"] ?? throw new InvalidOperationException("The command has no \"cmd\".");
        if (!commands.TryGetValue(name, out var command))
            throw new InvalidOperationException($"Unknown command \"{name}\". Send {{\"cmd\":\"help\"}} for the list.");
        return command.Handler(request);
    }

    /// <summary>
    /// Advances one frame: reads the frame time, takes new commands, updates running steps and builds <see cref="Snapshot"/>.
    /// Call once per frame before the frame reads input.
    /// </summary>
    public void Tick()
    {
        var now = clock.Elapsed.TotalSeconds;
        DeltaSeconds = (float)(FixedFrameSeconds ?? Math.Clamp(now - lastClock, 0, .1));
        lastClock = now;
        Time += DeltaSeconds;
        Frame++;
        previousCursor = cursor;
        look = float2.Zero;
        scroll = 0;
        while (server.TryTakeClosed(out var closed))
            lanes.Remove(closed.Id);
        while (server.TryTake(out var client, out var line))
            Receive(client, line);
        foreach (var (_, lane) in lanes)
            AdvanceLane(lane);
        for (var index = background.Count - 1; index >= 0; index--)
            if (Advance(background[index]))
                background.RemoveAt(index);
        BuildSnapshot();
        if (demo != null)
            ReplayDemoFrame();
    }

    private void ReplayDemoFrame()
    {
        var frames = demo!;
        var frame = frames[demoFrame];
        if (frame.Checkpoint != null && InputDemo.ApplyCheckpoint is { } apply)
        {
            var drift = apply(frame.Checkpoint);
            if (drift > .25f)
                DebugConsole.Runtime.Info($"Demo frame {demoFrame}: corrected {drift:0.00} m of drift.");
            demoDrift = Math.Max(demoDrift, drift);
        }
        cursor = frame.MousePosition * new float2(Math.Max(PixelScale.X, .01f), Math.Max(PixelScale.Y, .01f));
        snapshot = new PlayerInputSnapshot(frame.Controls, frame.MousePosition, frame.MouseDelta, frame.Scroll, snapshot.ViewSize, frame.Focused, false)
        {
            Text = snapshot.Text,
            TextSequence = snapshot.TextSequence
        };
        demoFrame++;
        if (demoFrame < frames.Count)
        {
            FixedFrameSeconds = frames[demoFrame].Seconds;
            return;
        }
        demo = null;
        FixedFrameSeconds = null;
        DebugConsole.Runtime.Info($"Demo replay finished: {demoFrame} frames, largest correction {demoDrift:0.00} m.");
        DemoFinished?.Invoke();
    }

    private void Receive(AutomationServer.Client client, string line)
    {
        JsonObject request;
        try
        {
            request = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }
        catch (JsonException error)
        {
            Reply(client, null, false, JsonValue.Create("Invalid JSON: " + error.Message));
            return;
        }
        var name = (string?)request["cmd"];
        if (name == null)
        {
            Reply(client, request["id"], false, JsonValue.Create("The command has no \"cmd\"."));
            return;
        }
        if (!lanes.TryGetValue(client.Id, out var lane))
            lanes[client.Id] = lane = new Lane(client);
        lane.Pending.Enqueue((request, name));
    }

    // Commands on one connection run in order; "async": true lets the next one start at once (its reply comes later).
    private void AdvanceLane(Lane lane)
    {
        while (true)
        {
            if (lane.Current != null)
            {
                if (!Advance(lane.Current))
                    return;
                lane.Current = null;
            }
            if (!lane.Pending.TryDequeue(out var next))
                return;
            var running = Start(lane.Client, next.Request, next.Name);
            if (running == null)
                continue;
            if (next.Request["async"] is JsonValue asyncValue && asyncValue.TryGetValue<bool>(out var isAsync) && isAsync)
                background.Add(running);
            else
                lane.Current = running;
        }
    }

    private Running? Start(AutomationServer.Client? client, JsonObject request, string name)
    {
        var id = request["id"]?.DeepClone();
        try
        {
            var step = Create(request);
            var timeout = request["timeout"] is JsonValue value && value.TryGetValue<double>(out var seconds) ? seconds : 300;
            return new Running(client, id, name, step, Time + timeout);
        }
        catch (Exception error)
        {
            Reply(client, id, false, JsonValue.Create(error.Message));
            return null;
        }
    }

    private bool Advance(Running running)
    {
        try
        {
            if (running.Step.Update(this))
            {
                Reply(running.Client, running.Id, true, running.Step.Result);
                return true;
            }
            if (Time > running.Deadline)
            {
                Reply(running.Client, running.Id, false, JsonValue.Create($"\"{running.Name}\" timed out."));
                return true;
            }
            return false;
        }
        catch (Exception error)
        {
            Reply(running.Client, running.Id, false, JsonValue.Create(error.Message));
            return true;
        }
    }

    private static void Reply(AutomationServer.Client? client, JsonNode? id, bool ok, JsonNode? payload)
    {
        if (client == null)
            return;
        var reply = new JsonObject { ["id"] = id?.DeepClone(), ["ok"] = ok };
        reply[ok ? "result" : "error"] = payload?.DeepClone();
        client.Send(reply.ToJsonString());
    }

    private void BuildSnapshot()
    {
        if (typed.Count != text.Length)
            text = typed.Count > PlayerConnection.InputTextCapacity ? typed.GetRange(typed.Count - PlayerConnection.InputTextCapacity,
                PlayerConnection.InputTextCapacity).ToArray() : typed.ToArray();
        var scale = new float2(Math.Max(PixelScale.X, .01f), Math.Max(PixelScale.Y, .01f));
        snapshot = new PlayerInputSnapshot(controls, cursor / scale, (cursor - previousCursor) / scale + look, scroll,
            FramebufferSize.X > 0 ? new float2(FramebufferSize.X, FramebufferSize.Y) / scale : float2.Zero, Focused: true, ViewVisible: false)
        {
            Text = text,
            TextSequence = typed.Count
        };
    }

    // ---- State the commands change ----

    /// <summary>Presses or releases a control: a key code, or a mouse button as -1 (left) to -8.</summary>
    public void SetControl(int control, bool down)
    {
        var index = control >= 0 && control < 349 ? control : control is >= -8 and <= -1 ? 348 - control : -1;
        if (index < 0 || index >= controls.Length)
            throw new ArgumentOutOfRangeException(nameof(control), $"Control {control} is not a key or mouse button.");
        if (down && !controls[index] && control < 0)
            lastClick = Time;
        controls[index] = down;
    }

    /// <summary>Moves the synthetic cursor to framebuffer pixel <paramref name="pixels"/>.</summary>
    public void MoveCursor(float2 pixels)
    {
        if (FramebufferSize.X > 0 && FramebufferSize.Y > 0)
            pixels = new float2(Math.Clamp(pixels.X, 0, FramebufferSize.X - 1), Math.Clamp(pixels.Y, 0, FramebufferSize.Y - 1));
        cursor = pixels;
    }

    /// <summary>Adds raw mouse movement this frame without moving the cursor (first-person look).</summary>
    public void AddLook(float2 delta) => look += delta;

    /// <summary>Scrolls the wheel this frame (positive is away from the user).</summary>
    public void AddScroll(float amount) => scroll += amount;

    /// <summary>Types characters into the focused text field.</summary>
    public void TypeText(string value)
    {
        foreach (var rune in value.EnumerateRunes())
            typed.Add((uint)rune.Value);
    }

    /// <summary>Releases every key and button.</summary>
    public void ReleaseAll() => Array.Clear(controls);

    // ---- Built-in commands ----

    private static float Number(JsonObject arguments, string name, float fallback)
        => arguments[name] is JsonValue value && value.TryGetValue<double>(out var number) ? (float)number : fallback;

    private static bool Flag(JsonObject arguments, string name, bool fallback)
        => arguments[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;

    private static string Text(JsonObject arguments, string name)
        => (string?)arguments[name] ?? throw new InvalidOperationException($"\"{name}\" is required.");

    private static float2? Point(JsonObject arguments, string x, string y)
        => arguments[x] != null && arguments[y] != null ? new float2(Number(arguments, x, 0), Number(arguments, y, 0)) : null;

    /// <summary>Waits until automation time has advanced by <paramref name="seconds"/> (at least one frame).</summary>
    public IEnumerable Wait(double seconds)
    {
        var until = Time + seconds;
        do
            yield return null;
        while (Time < until);
    }

    /// <summary>Glides the cursor to <paramref name="target"/> along a slight arc with eased speed, like a hand on a mouse.</summary>
    public IEnumerable Glide(float2 target, double seconds = -1)
    {
        var start = cursor;
        var distance = (target - start).Length();
        if (seconds < 0)
            seconds = Math.Clamp(.18 + distance * .00045, .2, .75);
        if (distance < .5f || seconds <= 0)
        {
            MoveCursor(target);
            yield break;
        }
        var direction = (target - start) / distance;
        var normal = new float2(-direction.Y, direction.X);
        var bend = Math.Min(distance * .06f, 40f);
        var began = Time;
        while (true)
        {
            var t = (float)Math.Clamp((Time - began) / seconds, 0, 1);
            var eased = t < .5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
            MoveCursor(float2.Lerp(start, target, eased) + normal * (MathF.Sin(eased * MathF.PI) * bend));
            if (t >= 1)
                yield break;
            yield return null;
        }
    }

    private void RegisterBuiltins()
    {
        Register("help", "Lists the commands.", _ =>
        {
            var list = new JsonObject();
            foreach (var (name, command) in commands.OrderBy(entry => entry.Key, StringComparer.Ordinal))
                list[name] = command.Description;
            return AutomationStep.Done(list);
        });
        Register("state", "Reports time, frame, cursor and window state.", _ =>
        {
            var state = new JsonObject
            {
                ["host"] = Name,
                ["frame"] = Frame,
                ["time"] = Math.Round(Time, 4),
                ["cursor"] = new JsonArray(MathF.Round(cursor.X, 1), MathF.Round(cursor.Y, 1)),
                ["framebuffer"] = new JsonArray(FramebufferSize.X, FramebufferSize.Y),
                ["pointerCaptured"] = PointerCaptured,
                ["fixedFrameSeconds"] = FixedFrameSeconds
            };
            DescribeState?.Invoke(state);
            return AutomationStep.Done(state);
        });
        Register("wait", "Waits {seconds} or {frames}.", arguments =>
        {
            if (arguments["frames"] is JsonValue frames && frames.TryGetValue<int>(out var count))
            {
                var until = Frame + Math.Max(1, count);
                return AutomationStep.Until(() => Frame >= until);
            }
            var seconds = Number(arguments, "seconds", Number(arguments, "ms", 0) / 1000);
            return AutomationStep.Run(_ => Wait(seconds));
        });
        Register("key", "Presses (down: true) or releases (down: false) {key}; a combo like \"ctrl+s\" presses each.", arguments =>
        {
            var keys = AutomationControls.ParseCombo(Text(arguments, "key"));
            var down = Flag(arguments, "down", true);
            foreach (var key in down ? keys : keys.AsEnumerable().Reverse())
                SetControl(key, down);
            return AutomationStep.Done();
        });
        Register("tap", "Presses and releases {key} (or a combo like \"ctrl+shift+z\"), held {seconds} (0.06).", arguments =>
        {
            var keys = AutomationControls.ParseCombo(Text(arguments, "key"));
            var seconds = Number(arguments, "seconds", .06f);
            var count = Math.Max(1, (int)Number(arguments, "count", 1));
            return AutomationStep.Run(_ => Tap(keys, seconds, count));
        });
        Register("hold", "Holds {key} or combo for {seconds}.", arguments =>
        {
            var keys = AutomationControls.ParseCombo(Text(arguments, "key"));
            return AutomationStep.Run(_ => Tap(keys, Number(arguments, "seconds", .5f), 1));
        });
        Register("move", "Glides the cursor to {x, y} framebuffer pixels over {seconds} (automatic when omitted).", arguments =>
        {
            var target = Point(arguments, "x", "y") ?? throw new InvalidOperationException("\"x\" and \"y\" are required.");
            return AutomationStep.Run(_ => Glide(target, Number(arguments, "seconds", -1)));
        });
        Register("click", "Glides to {x, y} when given, then clicks {button} (left/right/middle) {count} times.", arguments =>
        {
            var target = Point(arguments, "x", "y");
            var button = AutomationControls.ParseMouseButton((string?)arguments["button"] ?? "left");
            var count = Math.Max(1, (int)Number(arguments, "count", 1));
            var modifiers = arguments["modifiers"] is JsonNode node ? AutomationControls.ParseCombo((string)node!) : [];
            return AutomationStep.Run(_ => Click(target, button, count, modifiers, Number(arguments, "seconds", -1)));
        });
        Register("drag", "Drags {button} from {fromX, fromY} (or the cursor) to {x, y} over {seconds}.", arguments =>
        {
            var from = Point(arguments, "fromX", "fromY");
            var to = Point(arguments, "x", "y") ?? throw new InvalidOperationException("\"x\" and \"y\" are required.");
            var button = AutomationControls.ParseMouseButton((string?)arguments["button"] ?? "left");
            var modifiers = arguments["modifiers"] is JsonNode node ? AutomationControls.ParseCombo((string)node!) : [];
            return AutomationStep.Run(_ => Drag(from, to, button, modifiers, Number(arguments, "seconds", .6f)));
        });
        Register("scroll", "Scrolls the wheel by {amount} notches, spread over {seconds}.", arguments =>
        {
            var amount = Number(arguments, "amount", 1);
            var seconds = Number(arguments, "seconds", 0);
            return AutomationStep.Run(_ => Spread(seconds, fraction => AddScroll(amount * fraction)));
        });
        Register("look", "Turns a first-person view by raw mouse counts {dx, dy}, spread over {seconds}.", arguments =>
        {
            var delta = new float2(Number(arguments, "dx", 0), Number(arguments, "dy", 0));
            var seconds = Number(arguments, "seconds", 0);
            return AutomationStep.Run(_ => Spread(seconds, fraction => AddLook(delta * fraction)));
        });
        Register("type", "Types {text} at {cps} characters per second (25).", arguments =>
        {
            var value = Text(arguments, "text");
            var perSecond = Math.Max(1, Number(arguments, "cps", 25));
            return AutomationStep.Run(_ => Type(value, perSecond));
        });
        Register("cursor", "Shows or hides the fake cursor {visible}.", arguments =>
        {
            CursorShown = Flag(arguments, "visible", true);
            return AutomationStep.Done();
        });
        Register("release", "Releases every key and mouse button.", _ =>
        {
            ReleaseAll();
            return AutomationStep.Done();
        });
        Register("sequence", "Runs {steps} (an array of commands) one after another.", arguments =>
        {
            var steps = arguments["steps"] as JsonArray ?? throw new InvalidOperationException("\"steps\" must be an array.");
            return AutomationStep.Run(_ => steps.Select(step => (object)Create(step as JsonObject
                ?? throw new InvalidOperationException("Each step must be an object."))));
        });
        Register("together", "Runs {steps} at the same time; finishes when all have.", arguments =>
        {
            var steps = (arguments["steps"] as JsonArray ?? throw new InvalidOperationException("\"steps\" must be an array."))
                .Select(step => Create(step as JsonObject ?? throw new InvalidOperationException("Each step must be an object."))).ToList();
            return AutomationStep.Run(_ => Together(steps));
        });
    }

    private IEnumerable Together(List<AutomationStep> steps)
    {
        var running = new List<AutomationStep>(steps);
        while (true)
        {
            running.RemoveAll(step => step.Update(this));
            if (running.Count == 0)
                yield break;
            yield return null;
        }
    }

    private IEnumerable Tap(int[] keys, double seconds, int count)
    {
        for (var repeat = 0; repeat < count; repeat++)
        {
            foreach (var key in keys)
                SetControl(key, true);
            // Hold for at least two frames so a fixed simulation step sees the press.
            var until = Frame + 2;
            foreach (var _ in Wait(seconds))
                yield return null;
            while (Frame < until)
                yield return null;
            for (var index = keys.Length - 1; index >= 0; index--)
                SetControl(keys[index], false);
            yield return null;
            if (repeat + 1 < count)
                foreach (var _ in Wait(.05))
                    yield return null;
        }
    }

    private IEnumerable Click(float2? target, int button, int count, int[] modifiers, double seconds)
    {
        if (target is { } point)
        {
            foreach (var _ in Glide(point, seconds))
                yield return null;
            foreach (var _ in Wait(.08))
                yield return null;
        }
        foreach (var key in modifiers)
            SetControl(key, true);
        for (var repeat = 0; repeat < count; repeat++)
        {
            SetControl(button, true);
            yield return null;
            yield return null;
            SetControl(button, false);
            yield return null;
            if (repeat + 1 < count)
                yield return null;
        }
        for (var index = modifiers.Length - 1; index >= 0; index--)
            SetControl(modifiers[index], false);
        foreach (var _ in Wait(.06))
            yield return null;
    }

    private IEnumerable Drag(float2? from, float2 to, int button, int[] modifiers, double seconds)
    {
        if (from is { } start)
        {
            foreach (var _ in Glide(start))
                yield return null;
            foreach (var _ in Wait(.08))
                yield return null;
        }
        foreach (var key in modifiers)
            SetControl(key, true);
        SetControl(button, true);
        foreach (var _ in Wait(.1))
            yield return null;
        foreach (var _ in Glide(to, seconds))
            yield return null;
        foreach (var _ in Wait(.1))
            yield return null;
        SetControl(button, false);
        for (var index = modifiers.Length - 1; index >= 0; index--)
            SetControl(modifiers[index], false);
        yield return null;
    }

    private IEnumerable Spread(double seconds, Action<float> apply)
    {
        if (seconds <= 0)
        {
            apply(1);
            yield return null;
            yield break;
        }
        var began = Time;
        var applied = 0.0;
        while (true)
        {
            yield return null;
            var t = Math.Clamp((Time - began) / seconds, 0, 1);
            // Smooth start and stop: the share of the total that belongs to this frame.
            var eased = t * t * (3 - 2 * t);
            apply((float)(eased - applied));
            applied = eased;
            if (t >= 1)
                yield break;
        }
    }

    private IEnumerable Type(string value, float perSecond)
    {
        var interval = 1.0 / perSecond;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value == '\n')
            {
                foreach (var _ in Tap([(int)GlfwKey.Enter], .03, 1))
                    yield return null;
                continue;
            }
            typed.Add((uint)rune.Value);
            foreach (var _ in Wait(interval))
                yield return null;
        }
    }

    /// <summary>Stops the server.</summary>
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        server.Dispose();
        if (Active == this)
            Active = null;
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"Automation {Name} on port {Port}");
}
