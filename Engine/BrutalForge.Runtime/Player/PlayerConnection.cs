using System.IO.Pipes;
using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;
using System.Text;
using System.Threading.Channels;
using System.IO.MemoryMappedFiles;
using Brutal.Numerics;
using System.Globalization;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Player;

// Optional player control transport. No editor assembly is loaded by the player.
/// <summary>Player Connection.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Player.PlayerConnection.html">Open in Script Reference</seealso>.</remarks>
public sealed class PlayerConnection : IDisposable
{
    public const int MaxFrameWidth = 2048, MaxFrameHeight = 2048, FrameHeaderSize = 16;
    public const int InputControlsOffset = 40, InputControlCount = 357, InputPointerCaptureOffset = 400;
    public const int InputTextSequenceOffset = 408, InputTextOffset = 416, InputTextCapacity = 16384;
    public const int InputGamepadOffset = InputTextOffset + InputTextCapacity * sizeof(uint);
    public const int InputMapSize = InputGamepadOffset + 292;
    private NamedPipeClientStream? pipe;
    private MemoryMappedFile? sceneFrameMap;
    private MemoryMappedViewAccessor? sceneFrame;
    private MemoryMappedFile? gameFrameMap;
    private MemoryMappedViewAccessor? gameFrame;
    private MemoryMappedFile? inputMap;
    private MemoryMappedViewAccessor? input;
    private readonly bool[] inputControls = new bool[InputControlCount];
    private readonly byte[] inputControlBytes = new byte[InputControlCount];
    private long lastInputVersion;
    private float lastScrollTotal;
    private PlayerInputSnapshot? inputSnapshot;
    private volatile bool paused, step, stop, refocus;
    private volatile bool debugGizmosEnabled;
    private SceneCameraRequest? sceneCamera;
    private long frameVersion;
    /// <summary>Scene Camera Request.</summary>
    /// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.Player.SceneCameraRequest.html">Open in Script Reference</seealso>.</remarks>
    public sealed record SceneCameraRequest(int Width, int Height, float3 Eye, float3 Forward, float3 Up, float Fov, bool Grid, float OrthographicHeight = 0,
        Rendering.SceneViewMode ViewMode = Rendering.SceneViewMode.Lit);
    private bool framePresented;
    private string? inspectedObject;
    private long nextInspection;
    private readonly System.Collections.Concurrent.ConcurrentQueue<SceneValueEdit> edits = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<SceneMethodCall> calls = new();
    private string? editError;
    private long editRevision;
    public void ApplyInspectionEdits(Action<SceneValueEdit> apply)
    {
        while (edits.TryDequeue(out var edit))
        {
            try
            {
                apply(edit);
                editError = null;
            }
            catch (Exception error) { editError = error.Message; }
            editRevision++;
            nextInspection = 0;
        }
    }
    public void ApplyInspectionCalls(Action<SceneMethodCall> apply)
    {
        while (calls.TryDequeue(out var call))
        {
            try
            {
                apply(call);
                editError = null;
            }
            catch (Exception error) { editError = error.Message; }
            editRevision++;
            nextInspection = 0;
        }
    }
    // Snapshots are detached copies, so they are encoded on the pipe writer thread instead of stalling the game frame.
    private readonly Channel<SceneInspectionSnapshot> snapshots = Channel.CreateBounded<SceneInspectionSnapshot>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    public void PublishInspection(Func<string?, SceneInspectionSnapshot> capture)
    {
        if (!Attached || Environment.TickCount64 < nextInspection)
            return;
        nextInspection = Environment.TickCount64 + 200;
        snapshots.Writer.TryWrite(capture(Volatile.Read(ref inspectedObject)) with
        {
            EditError = editError,
            EditRevision = editRevision
        });
    }
    private async Task WriteInspections()
    {
        try
        {
            using var writer = new StreamWriter(pipe!, Encoding.UTF8, 4096, true) { AutoFlush = true };
            await foreach (var snapshot in snapshots.Reader.ReadAllAsync())
            {
                string encoded;
                try { encoded = snapshot.Encode(); }
                catch (Exception error) when (error is not (IOException or ObjectDisposedException))
                {
                    // One unencodable snapshot must not end inspection (the editor also treats snapshots as a liveness signal).
                    Console.Error.WriteLine("Runtime inspection snapshot skipped: " + error.Message);
                    continue;
                }
                await writer.WriteLineAsync(encoded);
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
    public const string FrameReadyMessage = "BRUTALFORGE_PLAYER_FRAME_READY";
    /// <summary>When the next editor capture at <paramref name="framesPerSecond"/> may start. Hosted players may be paced
    /// to the capture rate, so a frame up to a quarter interval early still captures instead of waiting a whole extra frame.</summary>
    public static long NextCaptureTime(long captureTime, int framesPerSecond)
    {
        var interval = System.Diagnostics.Stopwatch.Frequency / Math.Max(1, framesPerSecond);
        return captureTime + interval - interval / 4;
    }
    public bool Attached => pipe?.IsConnected == true;
    public bool RemoteInputAvailable => input != null || automation != null;
    public PlayerInputSnapshot? InputSnapshot => inputSnapshot;
    public bool PointerCaptureRequested => automation?.PointerCaptured ?? input?.ReadInt32(InputPointerCaptureOffset) == 1;
    private Automation.AutomationDriver? automation;

    /// <summary>
    /// Takes input from <paramref name="driver"/> instead of the window or an editor (see AUTOMATION.md): each
    /// <see cref="PollEvents"/> ticks the driver and uses its frame, and pointer capture stays with the driver.
    /// </summary>
    public void UseAutomation(Automation.AutomationDriver driver) => automation = driver;
    public bool GameViewVisible => inputSnapshot?.ViewVisible == true;
    public bool StopRequested => stop;
    public bool Paused => paused;
    public bool DebugGizmosEnabled => debugGizmosEnabled;
    public SceneCameraRequest? SceneCamera => Volatile.Read(ref sceneCamera);
    public void PublishGameFrame(int width, int height, byte[] pixels)
    {
        if (gameFrame == null || width < 1 || height < 1 || width > MaxFrameWidth || height > MaxFrameHeight || pixels.Length < width * height * 4)
            return;
        var version = Interlocked.Add(ref frameVersion, 2);
        gameFrame.Write(0, version - 1);
        gameFrame.Write(8, width);
        gameFrame.Write(12, height);
        gameFrame.WriteArray(FrameHeaderSize, pixels, 0, width * height * 4);
        gameFrame.Write(0, version);
    }
    public bool TryReadInputSnapshot(out PlayerInputSnapshot snapshot)
    {
        snapshot = default;
        if (input == null)
            return false;
        // The wheel is an edge: a reused snapshot must not repeat it.
        if (inputSnapshot is { Scroll: not 0 } stale)
            inputSnapshot = stale with { Scroll = 0 };
        var before = input.ReadInt64(0);
        if (before <= 0 || (before & 1) != 0)
            return inputSnapshot is { } cached && SetCached(out snapshot, cached);
        if (before != lastInputVersion)
        {
            var flags = input.ReadInt32(8);
            var mousePosition = new float2(input.ReadSingle(12), input.ReadSingle(16));
            var mouseDelta = new float2(input.ReadSingle(20), input.ReadSingle(24));
            // The editor writes a running wheel total, so ticks between two player frames add up instead of dropping.
            var scrollTotal = input.ReadSingle(28);
            var viewSize = new float2(input.ReadSingle(32), input.ReadSingle(36));
            input.ReadArray(InputControlsOffset, inputControlBytes, 0, inputControlBytes.Length);
            var textSequence = input.ReadInt64(InputTextSequenceOffset);
            var text = inputSnapshot?.Text ?? ReadOnlyMemory<uint>.Empty;
            if (textSequence != (inputSnapshot?.TextSequence ?? 0))
            {
                var characters = new uint[(int)Math.Clamp(textSequence, 0, InputTextCapacity)];
                var first = textSequence - characters.Length;
                for (var index = 0; index < characters.Length; index++)
                    characters[index] = input.ReadUInt32(InputTextOffset + (first + index) % InputTextCapacity * sizeof(uint));
                text = characters;
            }
            BrutalForge.Runtime.Input.GamepadSnapshot? gamepad = null;
            if (input.ReadInt32(InputGamepadOffset) == 1)
            {
                var nameBytes = new byte[Math.Clamp(input.ReadInt32(InputGamepadOffset + 32), 0, 256)];
                input.ReadArray(InputGamepadOffset + 36, nameBytes, 0, nameBytes.Length);
                gamepad = new(input.ReadInt32(InputGamepadOffset + 4), System.Text.Encoding.UTF8.GetString(nameBytes),
                    input.ReadUInt16(InputGamepadOffset + 8),
                    new(input.ReadSingle(InputGamepadOffset + 12), input.ReadSingle(InputGamepadOffset + 16)),
                    new(input.ReadSingle(InputGamepadOffset + 20), input.ReadSingle(InputGamepadOffset + 24)),
                    (input.ReadInt32(InputGamepadOffset + 28) & 1) != 0, (input.ReadInt32(InputGamepadOffset + 28) & 2) != 0);
            }
            var after = input.ReadInt64(0);
            if (before != after || (after & 1) != 0)
                return inputSnapshot is { } cached && SetCached(out snapshot, cached);
            for (var index = 0; index < inputControls.Length; index++)
                inputControls[index] = inputControlBytes[index] != 0;
            lastInputVersion = after;
            var scroll = scrollTotal - lastScrollTotal;
            lastScrollTotal = scrollTotal;
            inputSnapshot = new(inputControls, mousePosition, mouseDelta, scroll, viewSize, (flags & 1) != 0, (flags & 2) != 0)
                { Text = text, TextSequence = textSequence, Gamepad = gamepad };
        }
        if (inputSnapshot is not { } current)
            return false;
        snapshot = current;
        return true;
    }
    private static bool SetCached(out PlayerInputSnapshot snapshot, PlayerInputSnapshot cached)
    {
        snapshot = cached;
        return true;
    }
    public void SetPointerCaptureRequested(bool captured)
    {
        if (automation != null)
            automation.PointerCaptured = captured;
        else
            input?.Write(InputPointerCaptureOffset, captured ? 1 : 0);
    }
    public void PublishSceneFrame(int width, int height, byte[] pixels)
    {
        if (sceneFrame == null || width < 1 || height < 1 || width > MaxFrameWidth || height > MaxFrameHeight || pixels.Length < width * height * 4)
            return;
        var version = Interlocked.Add(ref frameVersion, 2);
        sceneFrame.Write(0, version - 1);
        sceneFrame.Write(8, width);
        sceneFrame.Write(12, height);
        sceneFrame.WriteArray(FrameHeaderSize, pixels, 0, width * height * 4);
        sceneFrame.Write(0, version);
    }
    public bool ConsumeRefocus() => Interlocked.Exchange(ref refocus, false);
    public static bool IsWindowFocused(GlfwWindow window)
    {
        if (OperatingSystem.IsWindows())
        {
            var state = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            return GetGUIThreadInfo(0, ref state) && state.Focus == window.GetWin32Window();
        }
        return window.GetAttribute(GlfwWindowAttribute.Focused) != 0;
    }
    public static void ReleasePointerCapture()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var capture = GetCapture();
        if (capture == 0)
            return;
        GetWindowThreadProcessId(capture, out var owner);
        if (owner == (uint)Environment.ProcessId)
            ReleaseCapture();
    }
    public void RefocusWindow()
    {
        if (!OperatingSystem.IsWindows())
            return;
        nint result = 0;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner != (uint)Environment.ProcessId)
                return true;
            if (!IsWindowVisible(handle))
                return true;
            var name = new StringBuilder(256);
            GetClassName(handle, name, name.Capacity);
            if (!name.ToString().StartsWith("GLFW", StringComparison.Ordinal))
                return true;
            result = handle;
            return false;
        }, 0);
        if (result == 0)
            return;
        SetForegroundWindow(result);
        SetFocus(result);
        if (PollWindowMessages(result))
            stop = true;
    }
    public bool Advance()
    {
        if (!paused)
            return true;
        if (!step)
            return false;
        step = false;
        return true;
    }
    public void FramePresented()
    {
        if (!Attached || framePresented)
            return;
        framePresented = true;
        Console.WriteLine(FrameReadyMessage);
        Console.Out.Flush();
    }
    public void PollEvents(GlfwWindow window)
    {
        if (automation != null)
        {
            automation.Tick();
            inputSnapshot = automation.Snapshot;
        }
        else
            TryReadInputSnapshot(out _);
        Glfw.PollEvents();
    }
    public static bool PollEditorEvents()
    {
        if (!OperatingSystem.IsWindows())
        {
            Glfw.PollEvents();
            return false;
        }
        // Keep editor-owned windows responsive while the player is being debugged.
        var process = (uint)Environment.ProcessId;
        var quit = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == process)
                quit |= PollWindowMessages(window);
            return true;
        }, 0);
        return quit;
    }
    public static bool PollEmbeddedEvents()
    {
        if (!OperatingSystem.IsWindows())
        {
            Glfw.PollEvents();
            return false;
        }
        return PollWindowMessages(0);
    }
    private static bool PollWindowMessages(nint window)
    {
        var quit = false;
        for (var count = 0; count < 128 && PeekMessage(out var message, window, 0, 0, 1); count++)
        {
            if (message.Message == 0x12)
            {
                quit = true;
                continue;
            }
            // Activating a native child window activates its editor parent, but
            // does not give the child keyboard focus. Restore it before GLFW handles the click.
            if (message.Window != 0 && message.Message is 0x201 or 0x203 or 0x204 or 0x206 or 0x207 or 0x209 or 0x20B or 0x20D
                && (GetWindowLong(message.Window, -16) & 0x40000000) != 0)
            {
                SetFocus(message.Window);
            }
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
        return quit;
    }
    public PlayerConnection(string[] args)
    {
        var index = Array.IndexOf(args, "--player-connection");
        if (index < 0 || index + 1 >= args.Length)
            return;
        var pipeName = args[index + 1];
        if (OperatingSystem.IsWindows())
        {
            sceneFrameMap = MemoryMappedFile.CreateOrOpen(pipeName + "-scene-frame", FrameHeaderSize + (long)MaxFrameWidth * MaxFrameHeight * 4, MemoryMappedFileAccess.ReadWrite);
            sceneFrame = sceneFrameMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            gameFrameMap = MemoryMappedFile.CreateOrOpen(pipeName + "-game-frame", FrameHeaderSize + (long)MaxFrameWidth * MaxFrameHeight * 4, MemoryMappedFileAccess.ReadWrite);
            gameFrame = gameFrameMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            inputMap = MemoryMappedFile.CreateOrOpen(pipeName + "-game-input", InputMapSize, MemoryMappedFileAccess.ReadWrite);
            input = inputMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        }
        pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(10000);
        DebugLogFilters.SetRegistrationSink(AnnounceDebugFilter);
        DebugLogFilters.AnnounceRegistered();
        _ = Task.Run(WriteInspections);
        _ = Task.Run(async () => { try { using var reader = new StreamReader(pipe, Encoding.UTF8, true, 4096, true); while (await reader.ReadLineAsync() is { } command) HandleCommand(command); } catch (IOException) { } catch (ObjectDisposedException) { } finally { stop = true; } });
    }
    private void HandleCommand(string command)
    {
        switch (command)
        {
            case "pause":
                paused = true;
                break;
            case "resume":
                paused = false;
                refocus = true;
                break;
            case "step":
                paused = true;
                step = true;
                break;
            case "stop":
                stop = true;
                break;
            case "physics-gizmos on":
                debugGizmosEnabled = true;
                break;
            case "physics-gizmos off":
                debugGizmosEnabled = false;
                break;
            default:
                if (command.StartsWith("edit ", StringComparison.Ordinal))
                {
                    try
                    {
                        edits.Enqueue(SceneValueEdit.Decode(command[5..]));
                    }
                    catch (FormatException) { }
                }
                else if (command.StartsWith("call ", StringComparison.Ordinal))
                {
                    try
                    {
                        calls.Enqueue(SceneMethodCall.Decode(command[5..]));
                    }
                    catch (FormatException) { }
                }
                else if (command.StartsWith("inspect ", StringComparison.Ordinal))
                {
                    Volatile.Write(ref inspectedObject, command[8..]);
                    nextInspection = 0;
                }
                else if (command.StartsWith("scene-camera ", StringComparison.Ordinal))
                    ParseSceneCamera(command[13..]);
                else if (command.StartsWith("debug-filter ", StringComparison.Ordinal))
                {
                    var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 3 && DebugLogFilters.IsValidId(parts[1]) && parts[2] is "on" or "off")
                        DebugLogFilters.SetEnabled(parts[1], parts[2] == "on");
                }
                break;
        }
    }
    private static void AnnounceDebugFilter(string id) => Console.WriteLine($"[BF-FILTER-REGISTER:{id}]");
    private void ParseSceneCamera(string value)
    {
        if (value == "off")
        {
            Volatile.Write(ref sceneCamera, null);
            return;
        }
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 13 or > 15 || !int.TryParse(parts[0], out var width) || !int.TryParse(parts[1], out var height) || width < 1 || height < 1 || width > MaxFrameWidth || height > MaxFrameHeight)
            return;
        var numbers = new float[10];
        for (var i = 0; i < numbers.Length; i++)
        if (!float.TryParse(parts[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !float.IsFinite(numbers[i]))
            return;
        if (!bool.TryParse(parts[12], out var grid))
            return;
        var orthographicHeight = 0f;
        if(parts.Length >= 14 && (!float.TryParse(parts[13], NumberStyles.Float, CultureInfo.InvariantCulture, out orthographicHeight) || !float.IsFinite(orthographicHeight) || orthographicHeight < 0)) return;
        // The editor's Scene view mode (Lit, Unlit, Wireframe); older editors send none.
        var viewMode = Rendering.SceneViewMode.Lit;
        if (parts.Length == 15 && (!Enum.TryParse(parts[14], out viewMode) || !Enum.IsDefined(viewMode)))
            return;
        Volatile.Write(ref sceneCamera, new(width, height, new(numbers[0], numbers[1], numbers[2]), new(numbers[3], numbers[4], numbers[5]), new(numbers[6], numbers[7], numbers[8]), numbers[9], grid, orthographicHeight, viewMode));
    }
    public void Dispose()
    {
        DebugLogFilters.SetRegistrationSink(null);
        snapshots.Writer.TryComplete();
        pipe?.Dispose();
        sceneFrame?.Dispose();
        sceneFrameMap?.Dispose();
        gameFrame?.Dispose();
        gameFrameMap?.Dispose();
        input?.Dispose();
        inputMap?.Dispose();
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Window; public uint Message; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private;
    }
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] private static extern bool PeekMessage(out NativeMessage message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref NativeMessage message);
    private delegate bool EnumWindowsCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags; public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret; public int Left, Top, Right, Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern nint GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
}
