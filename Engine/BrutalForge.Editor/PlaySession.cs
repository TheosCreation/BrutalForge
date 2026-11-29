using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Xml;
using Brutal.GlfwApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Projects;
using BrutalForge.Runtime.Player;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Logging;
using BrutalForge.Editor.Contracts;
using System.Text;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace BrutalForge.Editor;

internal enum PlayLaunchMode { Standalone, ConnectedPair, IndependentPair }

internal sealed class PlaySession : IDisposable
{
    private readonly GameProject project;
    private readonly EditorDocument source;
    private readonly ConsoleMessageQueue messages = new();
    private readonly ConcurrentQueue<string> commands = new();
    private readonly string pipeName = "BrutalForge-" + Guid.NewGuid().ToString("N");
    private readonly MemoryMappedFile? sceneFrameMap;
    private readonly MemoryMappedViewAccessor? sceneFrame;
    private readonly MemoryMappedFile? gameFrameMap;
    private readonly MemoryMappedViewAccessor? gameFrame;
    private readonly MemoryMappedFile? inputMap;
    private readonly MemoryMappedViewAccessor? input;
    private readonly bool[] inputControls = new bool[PlayerConnection.InputControlCount];
    private readonly byte[] inputControlBytes = new byte[PlayerConnection.InputControlCount];
    private byte[]? sceneFramePixels;
    private byte[]? gameFramePixels;
    private readonly object inspectionSelectionGate = new();
    private readonly Dictionary<string, AssetNode> inspectionSelections = new(StringComparer.Ordinal);
    private readonly Queue<string> inspectionSelectionOrder = [];
    private readonly CancellationTokenSource cancellation = new();
    private readonly NamedPipeServerStream pipe;
    private Process? process;
    private Process? secondPlayer;
    private Process? serverProcess;
    public bool SecondPlayerRunning => secondPlayer is { HasExited: false };
    private readonly object processGate = new();
    private volatile bool building;
    private bool disposed;
    private string? snapshot;
    private volatile bool framePresented;
    private SceneInspectionSnapshot? inspection;
    private const int CachedInspectionSelectionLimit = 64;
    private long lastPlayerHeartbeat;
    private long lastSceneFrameVersion;
    private long lastGameFrameVersion, inputVersion;
    private long inputTextSequence;
    // Running wheel total: the player reads the latest snapshot only, so per-frame wheel values would drop ticks.
    private float scrollTotal;
    private string? lastSceneCamera;
    private bool editorPointerCaptured;
    public SceneInspectionSnapshot? Inspection => Volatile.Read(ref inspection);
    public void InspectObject(string id) => commands.Enqueue("inspect " + id);
    public void EditValue(SceneValueEdit edit) => commands.Enqueue("edit " + edit.Encode());
    public void CallMethod(SceneMethodCall call) => commands.Enqueue("call " + call.Encode());
    public void SetPhysicsDebugGizmos(bool enabled) => commands.Enqueue(enabled ? "physics-gizmos on" : "physics-gizmos off");
    public void SetDebugFilter(string id, bool enabled)
    {
        if (!DebugLogFilters.IsValidId(id))
            throw new ArgumentException($"Invalid debug filter ID '{id}'.", nameof(id));
        commands.Enqueue($"debug-filter {id} {(enabled ? "on" : "off")}");
    }
    public bool GameViewInputActive
    {
        get; private set;
    }
    public bool PointerCaptureRequested => input?.ReadInt32(PlayerConnection.InputPointerCaptureOffset) == 1;
    public bool PointerCaptured => PointerCaptureRequested && !Paused && IsPlayerResponsive;
    internal static bool IsGameViewInputFocused(bool editorWindowFocused, bool gameWindowFocused, bool hovered, bool itemFocused,
        bool pointerCaptureRequested, bool pointerCaptured)
        => editorWindowFocused && (pointerCaptured || gameWindowFocused && (hovered || itemFocused || pointerCaptureRequested));
    public bool Detached
    {
        get; private set;
    }
    public bool Paused
    {
        get; private set;
    }
    public bool SceneFrameReceived
    {
        get; private set;
    }
    public bool GameFrameReceived
    {
        get; private set;
    }
    public bool IsPlayerResponsive
    {
        get
        {
            var heartbeat = Interlocked.Read(ref lastPlayerHeartbeat);
            return heartbeat != 0 && Stopwatch.GetElapsedTime(heartbeat) < TimeSpan.FromMilliseconds(750);
        }
    }
    public AssetNode? GetInspectionSelection(string id)
    {
        var current = Inspection?.Selection;
        if (string.Equals((string?)current?.Property("id"), id, StringComparison.Ordinal))
            return current;
        lock (inspectionSelectionGate)
            return inspectionSelections.GetValueOrDefault(id);
    }
    public bool Ready => pipe.IsConnected && framePresented;
    public string Status { get; private set; } = "Building project player...";
    public bool Building => building;
    public PlaySession(GameProject project, EditorDocument source)
    {
        this.project = project;
        this.source = source;
        pipe = new(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        if (OperatingSystem.IsWindows())
        {
            sceneFrameMap = MemoryMappedFile.CreateOrOpen(pipeName + "-scene-frame", PlayerConnection.FrameHeaderSize + (long)PlayerConnection.MaxFrameWidth * PlayerConnection.MaxFrameHeight * 4, MemoryMappedFileAccess.ReadWrite);
            sceneFrame = sceneFrameMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            gameFrameMap = MemoryMappedFile.CreateOrOpen(pipeName + "-game-frame", PlayerConnection.FrameHeaderSize + (long)PlayerConnection.MaxFrameWidth * PlayerConnection.MaxFrameHeight * 4, MemoryMappedFileAccess.ReadWrite);
            gameFrame = gameFrameMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            inputMap = MemoryMappedFile.CreateOrOpen(pipeName + "-game-input", PlayerConnection.InputMapSize, MemoryMappedFileAccess.ReadWrite);
            input = inputMap.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
        }
    }
    public void SetSceneCamera(ViewCamera camera, int width, int height, bool grid, SceneViewMode viewMode = SceneViewMode.Lit)
    {
        width = Math.Clamp(width, 1, 2048);
        height = Math.Clamp(height, 1, 2048);
        var value = FormattableString.Invariant($"{width} {height} {camera.Eye.X:R} {camera.Eye.Y:R} {camera.Eye.Z:R} {camera.Forward.X:R} {camera.Forward.Y:R} {camera.Forward.Z:R} {camera.Up.X:R} {camera.Up.Y:R} {camera.Up.Z:R} {camera.Fov:R} {grid} {(camera.Orthographic ? camera.OrthographicHeight : 0):R} {viewMode}");
        if (value == lastSceneCamera)
            return;
        lastSceneCamera = value;
        commands.Enqueue("scene-camera " + value);
    }
    public void ClearSceneCamera()
    {
        if (lastSceneCamera == null)
            return;
        lastSceneCamera = null;
        commands.Enqueue("scene-camera off");
    }
    public bool TryReadSceneFrame(out int width, out int height, out byte[]? pixels)
    {
        width = height = 0;
        pixels = null;
        if (sceneFrame == null)
            return false;
        var before = sceneFrame.ReadInt64(0);
        if (before <= 0 || (before & 1) != 0 || before == lastSceneFrameVersion)
            return false;
        width = sceneFrame.ReadInt32(8);
        height = sceneFrame.ReadInt32(12);
        if (width < 1 || height < 1 || width > 2048 || height > 2048)
            return false;
        var length = width * height * 4;
        if (sceneFramePixels == null || sceneFramePixels.Length != length)
            sceneFramePixels = new byte[length];
        sceneFrame.ReadArray(16, sceneFramePixels, 0, length);
        var after = sceneFrame.ReadInt64(0);
        if (before != after || (after & 1) != 0)
            return false;
        lastSceneFrameVersion = after;
        SceneFrameReceived = true;
        pixels = sceneFramePixels;
        return true;
    }
    public bool TryReadGameFrame(out int width, out int height, out byte[]? pixels)
    {
        width = height = 0;
        pixels = null;
        if (gameFrame == null)
            return false;
        var before = gameFrame.ReadInt64(0);
        if (before <= 0 || (before & 1) != 0 || before == lastGameFrameVersion)
            return false;
        width = gameFrame.ReadInt32(8);
        height = gameFrame.ReadInt32(12);
        if (width < 1 || height < 1 || width > PlayerConnection.MaxFrameWidth || height > PlayerConnection.MaxFrameHeight)
            return false;
        var length = width * height * 4;
        if (gameFramePixels == null || gameFramePixels.Length != length)
            gameFramePixels = new byte[length];
        gameFrame.ReadArray(PlayerConnection.FrameHeaderSize, gameFramePixels, 0, length);
        var after = gameFrame.ReadInt64(0);
        if (before != after || (after & 1) != 0)
        {
            pixels = null;
            return false;
        }
        lastGameFrameVersion = after;
        GameFrameReceived = true;
        // A new game frame proves the player is running, independent of the slower inspection snapshots.
        Interlocked.Exchange(ref lastPlayerHeartbeat, Stopwatch.GetTimestamp());
        pixels = gameFramePixels;
        return true;
    }
    public void PublishInputSnapshot(ReadOnlySpan<bool> controls, float2 mousePosition, float2 mouseDelta, float scroll,
        float2 viewSize, bool focused, bool viewVisible, ReadOnlySpan<uint> text = default, BrutalForge.Runtime.Input.GamepadSnapshot? gamepad = null)
    {
        if (input == null)
            return;
        if (controls.Length < PlayerConnection.InputControlCount)
            throw new ArgumentException("Player input snapshots must contain at least 357 controls.", nameof(controls));
        focused &= viewVisible;
        GameViewInputActive = focused;
        Array.Clear(inputControls);
        if (focused)
            controls[..PlayerConnection.InputControlCount].CopyTo(inputControls);
        for (var index = 0; index < inputControls.Length; index++)
            inputControlBytes[index] = inputControls[index] ? (byte)1 : (byte)0;
        var version = Interlocked.Add(ref inputVersion, 2);
        input.Write(0, version - 1);
        input.Write(8, (focused ? 1 : 0) | (viewVisible ? 2 : 0));
        input.Write(12, mousePosition.X);
        input.Write(16, mousePosition.Y);
        input.Write(20, mouseDelta.X);
        input.Write(24, mouseDelta.Y);
        if (focused)
            scrollTotal += scroll;
        input.Write(28, scrollTotal);
        input.Write(32, viewSize.X);
        input.Write(36, viewSize.Y);
        input.WriteArray(PlayerConnection.InputControlsOffset, inputControlBytes, 0, inputControlBytes.Length);
        // Keep text across overwritten frame snapshots. The player consumes each sequence once.
        if (focused)
            foreach (var character in text)
            {
                input.Write(PlayerConnection.InputTextOffset + inputTextSequence % PlayerConnection.InputTextCapacity * sizeof(uint), character);
                inputTextSequence++;
            }
        var padOffset = PlayerConnection.InputGamepadOffset;
        input.Write(padOffset, gamepad.HasValue ? 1 : 0);
        if (gamepad is { } pad)
        {
            input.Write(padOffset + 4, pad.Device);
            input.Write(padOffset + 8, pad.Buttons);
            input.Write(padOffset + 12, pad.Move.X); input.Write(padOffset + 16, pad.Move.Y);
            input.Write(padOffset + 20, pad.Look.X); input.Write(padOffset + 24, pad.Look.Y);
            input.Write(padOffset + 28, (pad.Fire ? 1 : 0) | (pad.Aim ? 2 : 0));
            var name = Encoding.UTF8.GetBytes(pad.Name);
            var length = Math.Min(256, name.Length);
            input.Write(padOffset + 32, length);
            input.WriteArray(padOffset + 36, name, 0, length);
        }
        input.Write(PlayerConnection.InputTextSequenceOffset, inputTextSequence);
        input.Write(0, version);
    }
    public void SetDetached(bool detached) => Detached = detached;
    public void ApplyEditorPointerCapture(GlfwWindow editorWindow, bool gameViewActive)
    {
        var capture = gameViewActive && PointerCaptured;
        if (capture == editorPointerCaptured)
            return;
        editorWindow.SetInputMode(GlfwInputMode.Cursor, (int)(capture ? GlfwCursorMode.Disabled : GlfwCursorMode.Normal));
        if (Glfw.RawMotionSupported())
            editorWindow.SetInputMode(GlfwInputMode.RawMouseMotion, capture ? 1 : 0);
        editorPointerCaptured = capture;
    }
    public void ReleaseEditorPointerCapture(GlfwWindow editorWindow)
    {
        if (!editorPointerCaptured)
            return;
        editorWindow.SetInputMode(GlfwInputMode.Cursor, (int)GlfwCursorMode.Normal);
        if (Glfw.RawMotionSupported())
            editorWindow.SetInputMode(GlfwInputMode.RawMouseMotion, 0);
        editorPointerCaptured = false;
    }
    public void Hide()
    {
        if (input == null)
            return;
        Array.Clear(inputControls);
        Array.Clear(inputControlBytes);
        var version = Interlocked.Add(ref inputVersion, 2);
        input.Write(0, version - 1);
        input.Write(8, 0);
        input.Write(12, 0f);
        input.Write(16, 0f);
        input.Write(20, 0f);
        input.Write(24, 0f);
        input.Write(28, scrollTotal);
        input.WriteArray(PlayerConnection.InputControlsOffset, inputControlBytes, 0, inputControlBytes.Length);
        input.Write(0, version);
        GameViewInputActive = false;
    }
    private static string Dotnet => DotnetHost.Path;
    internal static string PlayerExecutablePath(GameProject project, string? projectFile = null)
    {
        projectFile ??= project.PlayerProject;
        string? assemblyName;
        var document = new XmlDocument { XmlResolver = null };
        document.Load(projectFile);
        var element = document.GetElementsByTagName("AssemblyName").Cast<XmlElement>().FirstOrDefault();
        assemblyName = element?.InnerText?.Trim();
        if (string.IsNullOrWhiteSpace(assemblyName))
            assemblyName = Path.GetFileNameWithoutExtension(projectFile);
        return Path.Combine(project.BuildOutputDirectory(projectFile), assemblyName + ".exe");
    }
    public void Start(bool buildProject = true, PlayLaunchMode launchMode = PlayLaunchMode.Standalone)
    {
        // Commit an isolated snapshot before starting any background work.
        var directory = source.Scene.Root.Name == "level" ? Path.Combine(project.AssetRoot, ".editor", "play-" + Guid.NewGuid().ToString("N")) : Path.Combine(Path.GetTempPath(), "BrutalForge-play-" + Guid.NewGuid().ToString("N"));
        snapshot = Path.Combine(directory, source.Scene.Root.Name == "level" ? "level.json" : "scene.json");
        // Clone on the UI thread (milliseconds) so later edits cannot leak in; write and fingerprint in the background.
        var sceneCopy = source.Scene.Clone();
        building = buildProject;
        Status = buildProject ? "Checking game build..." : "Loading player...";
        _ = Task.Run(async () =>
        {
            try
            {
                // Check the build while the snapshot is written; both only read the project.
                var check = buildProject ? Task.Run(() => PlayerBuildCache.Check(project)) : null;
                sceneCopy.Save(snapshot);
                if (check != null && (await check).Current)
                {
                    buildProject = false;
                    building = false;
                    Status = "Loading player...";
                }
                else if (check != null)
                    messages.Enqueue("Building the game before Play: " + (await check).Reason + ".");
                if (buildProject)
                {
                    var build = Info(Dotnet);
                    GameBuildArguments.AddBuild(build, project, project.PlayerProject);
                    build.ArgumentList.Add("-v");
                    build.ArgumentList.Add("quiet");
                    build.ArgumentList.Add("-clp:NoSummary");
                    var started = DateTime.UtcNow;
                    process = Start(build);
                    await process.WaitForExitAsync(cancellation.Token);
                    if (process.ExitCode != 0)
                        throw new InvalidOperationException("Player build failed; see Console.");
                    process.Dispose();
                    PlayerBuildCache.RecordRestore(project, project.PlayerProject, started);
                    PlayerBuildCache.Record(project);
                }
                if (project.ServerProject is { } serverProject && !PlayerBuildCache.IsCurrent(project, server: true))
                {
                    building = true; Status = "Building dedicated server...";
                    var build = Info(Dotnet);
                    GameBuildArguments.AddBuild(build, project, serverProject);
                    foreach (var argument in new[] { "-v", "quiet", "-clp:NoSummary" }) build.ArgumentList.Add(argument);
                    var started = DateTime.UtcNow;
                    process = Start(build);
                    await process.WaitForExitAsync(cancellation.Token);
                    if (process.ExitCode != 0) throw new InvalidOperationException("Server build failed; see Console.");
                    process.Dispose(); PlayerBuildCache.RecordRestore(project, serverProject, started); PlayerBuildCache.Record(project, server: true);
                }
                building = false;
                if (cancellation.IsCancellationRequested)
                    return;
                var exe = PlayerExecutablePath(project);
                var info = Info(exe);
                if (Path.IsPathRooted(Dotnet))
                    info.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(Dotnet)!;
                if (!string.Equals(project.PreviewScenePath(source.Path), source.Path, StringComparison.OrdinalIgnoreCase))
                {
                    info.ArgumentList.Add("--ui-layout");
                    info.ArgumentList.Add(snapshot);
                    info.ArgumentList.Add("--skip-bootstrap");
                }
                else
                {
                    info.ArgumentList.Add(project.SceneArgument);
                    info.ArgumentList.Add(snapshot);
                }
                info.ArgumentList.Add("--background-simulation");
                info.ArgumentList.Add("--network-mode");
                info.ArgumentList.Add(launchMode == PlayLaunchMode.ConnectedPair ? project.ServerProject == null ? "host" : "join"
                    : launchMode == PlayLaunchMode.Standalone && project.ServerProject != null ? "menu" : "standalone");
                var networkPort = Random.Shared.Next(30000, 60000).ToString(System.Globalization.CultureInfo.InvariantCulture);
                info.ArgumentList.Add("--network-port");
                info.ArgumentList.Add(networkPort);
                if (project.ServerProject != null)
                {
                    var serverExecutable = PlayerExecutablePath(project, project.ServerProject);
                    info.ArgumentList.Add("--server-executable"); info.ArgumentList.Add(serverExecutable);
                    info.ArgumentList.Add("--server-project-file"); info.ArgumentList.Add(project.FilePath);
                    if (launchMode == PlayLaunchMode.ConnectedPair)
                    {
                        var serverInfo = Info(serverExecutable);
                        foreach (var argument in new[] { "--project", project.FilePath, "--scene", snapshot, "--port", networkPort, "--parent-pid", Environment.ProcessId.ToString() }) serverInfo.ArgumentList.Add(argument);
                        foreach (var variable in info.Environment) serverInfo.Environment[variable.Key] = variable.Value;
                        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        lock (processGate)
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            serverProcess = new Process { StartInfo = serverInfo, EnableRaisingEvents = true };
                            serverProcess.OutputDataReceived += (_, e) =>
                            {
                                if (e.Data?.StartsWith("WALKINGSIM_SERVER_READY ", StringComparison.Ordinal) == true) ready.TrySetResult();
                                if (e.Data != null) messages.Enqueue("Server: " + e.Data);
                            };
                            serverProcess.ErrorDataReceived += (_, e) => { if (e.Data != null) messages.Enqueue("Server: " + e.Data); };
                            serverProcess.Exited += (_, _) => ready.TrySetException(new IOException("Dedicated server exited."));
                            serverProcess.Start(); serverProcess.BeginOutputReadLine(); serverProcess.BeginErrorReadLine();
                        }
                        await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
                    }
                }
                if (launchMode != PlayLaunchMode.Standalone)
                {
                    var second = Info(exe);
                    foreach (var argument in info.ArgumentList) second.ArgumentList.Add(argument);
                    foreach (var variable in info.Environment) second.Environment[variable.Key] = variable.Value;
                    var modeIndex = second.ArgumentList.IndexOf("--network-mode") + 1;
                    second.ArgumentList[modeIndex] = launchMode == PlayLaunchMode.ConnectedPair ? "join" : "standalone";
                    // No editor pipe: this player owns its visible window and input.
                    lock (processGate)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        secondPlayer = new Process { StartInfo = second };
                        secondPlayer.OutputDataReceived += (_, e) => { if (e.Data != null) messages.Enqueue("Player 2: " + e.Data); };
                        secondPlayer.ErrorDataReceived += (_, e) => { if (e.Data != null) messages.Enqueue("Player 2: " + e.Data); };
                        secondPlayer.Start();
                        secondPlayer.BeginOutputReadLine(); secondPlayer.BeginErrorReadLine();
                    }
                }
                info.ArgumentList.Add("--player-connection");
                info.ArgumentList.Add(pipeName);
                process = Start(info);
                Status = "Loading player...";
                await pipe.WaitForConnectionAsync(cancellation.Token);
                await SendCommandsAsync(process.WaitForExitAsync(cancellation.Token), ReadInspection());
            }
            catch (OperationCanceledException) { building = false; }
            catch (Exception error) { building = false; Status = error.Message; messages.Enqueue(error.ToString()); }
        });
    }
    internal async Task SendCommandsAsync(Task playerExited, Task inspectionEnded)
    {
        try
        {
            // Disposal flushes too, so it must share the disconnect handling with writes.
            using var writer = new StreamWriter(pipe, Encoding.UTF8, 4096, true) { AutoFlush = true };
            while (!cancellation.IsCancellationRequested && !playerExited.IsCompleted && !inspectionEnded.IsCompleted)
            {
                while (!cancellation.IsCancellationRequested && !playerExited.IsCompleted && !inspectionEnded.IsCompleted && commands.TryDequeue(out var command))
                    await writer.WriteLineAsync(command.AsMemory(), cancellation.Token);
                await Task.WhenAny(Task.Delay(15, cancellation.Token), playerExited, inspectionEnded);
            }
        }
        catch (IOException)
        {
            // The player closed its connection; its stdout/stderr retain any game error.
        }
        catch (ObjectDisposedException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            framePresented = false;
            Status = "Player stopped.";
        }
    }
    private ProcessStartInfo Info(string executable) => new(executable) { WorkingDirectory = project.Root, CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    private Process Start(ProcessStartInfo info)
    {
        lock (processGate)
        {
            cancellation.Token.ThrowIfCancellationRequested();
            var child = new Process { StartInfo = info };
            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data == BrutalForge.Runtime.Player.PlayerConnection.FrameReadyMessage)
                {
                    framePresented = true;
                    Interlocked.Exchange(ref lastPlayerHeartbeat, Stopwatch.GetTimestamp());
                    Status = "Playing " + project.Name;
                }
                else if (e.Data != null)
                    messages.Enqueue(e.Data);
            };
            child.ErrorDataReceived += (_, e) => { if (e.Data != null) messages.Enqueue(e.Data); };
            child.Start();
            process = child;
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            return child;
        }
    }
    public void TogglePause()
    {
        Paused = !Paused;
        commands.Enqueue(Paused ? "pause" : "resume");
    }
    public void Step()
    {
        Paused = true;
        commands.Enqueue("step");
    }
    public IEnumerable<string> DrainMessages() => messages.Drain();
    private async Task ReadInspection()
    {
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, true, 4096, true);
            string? lastError = null;
            while (await reader.ReadLineAsync(cancellation.Token) is { } line)
            {
                // Any line proves the player is alive, even one that cannot be decoded.
                Interlocked.Exchange(ref lastPlayerHeartbeat, Stopwatch.GetTimestamp());
                try
                {
                    var snapshot = SceneInspectionSnapshot.Decode(line);
                    CacheInspectionSelection(snapshot.Selection);
                    Volatile.Write(ref inspection, snapshot);
                    lastError = null;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Skip the bad snapshot; ending the loop would stop inspection (and pointer capture) for the rest of Play.
                    if (error.Message != lastError)
                        messages.Enqueue("Runtime inspection: " + error.Message);
                    lastError = error.Message;
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception error) { messages.Enqueue("Runtime inspection: " + error.Message); }
    }
    private void CacheInspectionSelection(AssetNode? selection)
    {
        if (selection == null || selection.Property("id") is not { } id)
            return;
        lock (inspectionSelectionGate)
        {
            if (!inspectionSelections.ContainsKey(id.Value))
            {
                while (inspectionSelections.Count >= CachedInspectionSelectionLimit && inspectionSelectionOrder.TryDequeue(out var expired))
                    inspectionSelections.Remove(expired);
                inspectionSelectionOrder.Enqueue(id.Value);
            }
            inspectionSelections[id.Value] = selection;
        }
    }
    public void Dispose()
    {
        if (editorPointerCaptured)
            editorPointerCaptured = false;
        lock (processGate)
        {
            if (disposed)
                return;
            disposed = true;
            // EOF asks the player to stop its frame loop. Let it save preferences and
            // dispose services before using the emergency kill path for an unresponsive player.
            var gracefulStop = !building && pipe.IsConnected;
            cancellation.Cancel();
            pipe.Dispose();
            try
            {
                if (process is { HasExited: false })
                {
                    if (!gracefulStop || !process.WaitForExit(1500))
                    {
                        process.Kill(true);
                        process.WaitForExit(250);
                    }
                }
            }
            catch (InvalidOperationException) { }
            process?.Dispose();
            process = null;
            try
            {
                if (secondPlayer is { HasExited: false }
                    && (!secondPlayer.CloseMainWindow() || !secondPlayer.WaitForExit(1500)))
                {
                    secondPlayer.Kill(true);
                    secondPlayer.WaitForExit(250);
                }
            }
            catch (InvalidOperationException) { }
            secondPlayer?.Dispose(); secondPlayer = null;
            try { if (serverProcess is { HasExited: false }) { serverProcess.Kill(true); serverProcess.WaitForExit(500); } }
            catch (InvalidOperationException) { }
            serverProcess?.Dispose(); serverProcess = null;
        }
        if (snapshot != null && File.Exists(snapshot))
        {
            try
            {
                File.Delete(snapshot);
                Directory.Delete(Path.GetDirectoryName(snapshot)!);
            }
            catch (IOException) { }
            snapshot = null;
        }
        sceneFrame?.Dispose();
        sceneFrameMap?.Dispose();
        gameFrame?.Dispose();
        gameFrameMap?.Dispose();
        input?.Dispose();
        inputMap?.Dispose();
    }
}


/// <summary>Whether the development player (or server) build is current, from the content of its build inputs.</summary>
/// <remarks>
/// The stamp beside the player executable lists every input with its size, write time and SHA-256. A file whose size
/// and time are unchanged is trusted; otherwise its content is hashed, so rewrites with identical bytes (checkouts,
/// copies of identical builds, tools that save unchanged files) do not cost a build. When a build is needed the
/// reason names the inputs that changed.
/// </remarks>
internal static class PlayerBuildCache
{
    private const string StampName = ".brutalforge-play-build.inputs";
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".build", ".git", ".editor", ".cache", "artifacts", ".idea", ".vs" };
    private readonly record struct Input(long Length, long Ticks, string Hash);
    internal readonly record struct Result(bool Current, string Reason);

    public static bool IsCurrent(GameProject project, bool server = false) => Check(project, server).Current;

    public static Result Check(GameProject project, bool server = false)
    {
        try
        {
            if (!File.Exists(PlaySession.PlayerExecutablePath(project, server ? project.ServerProject : null)))
                return new(false, "the game has not been built yet");
            var stamp = StampPath(project, server);
            if (!File.Exists(stamp))
                return new(false, "there is no record of the last game build");
            var recorded = Read(stamp);
            var changed = new List<string>();
            var current = new Dictionary<string, Input>(StringComparer.OrdinalIgnoreCase);
            var rehashed = false;
            foreach (var path in Inputs(project, server))
            {
                var file = new FileInfo(path);
                if (!recorded.TryGetValue(path, out var previous))
                {
                    changed.Add(path);
                    continue;
                }
                if (file.Length == previous.Length && file.LastWriteTimeUtc.Ticks == previous.Ticks)
                {
                    current[path] = previous;
                    continue;
                }
                var input = new Input(file.Length, file.LastWriteTimeUtc.Ticks, Hash(path));
                if (input.Hash != previous.Hash)
                    changed.Add(path);
                current[path] = input;
                rehashed = true;
            }
            changed.AddRange(recorded.Keys.Where(path => !current.ContainsKey(path) && !changed.Contains(path, StringComparer.OrdinalIgnoreCase)));
            if (changed.Count > 0)
                return new(false, Describe(project, changed));
            // Same content with new write times: remember the times so the next check needs no hashing.
            if (rehashed)
                Write(stamp, current);
            return new(true, "no game code, project or plugin file changed since the last build");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or FormatException)
        {
            return new(false, "the build record could not be read (" + error.Message + ")");
        }
    }

    public static void Record(GameProject project, bool server = false)
    {
        // A failed cache update must never turn a successful build into a failed Play.
        try
        {
            var stamp = StampPath(project, server);
            var recorded = File.Exists(stamp) ? Read(stamp) : new Dictionary<string, Input>(StringComparer.OrdinalIgnoreCase);
            var inputs = new Dictionary<string, Input>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Inputs(project, server))
            {
                var file = new FileInfo(path);
                inputs[path] = recorded.TryGetValue(path, out var previous) && previous.Length == file.Length && previous.Ticks == file.LastWriteTimeUtc.Ticks
                    ? previous : new(file.Length, file.LastWriteTimeUtc.Ticks, Hash(path));
            }
            Write(stamp, inputs);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or FormatException) { }
    }

    /// <summary>
    /// True when the last restore of <paramref name="projectFile"/> is newer than every project and MSBuild file in
    /// its reference graph, so <c>--no-restore</c> is safe. The restore time is the newer of the assets file and the
    /// marker <see cref="RecordRestore"/> leaves, because a restore with nothing to do does not rewrite the assets file.
    /// </summary>
    public static bool RestoreIsCurrent(GameProject project, string projectFile)
    {
        try
        {
            if (project.BuildRoot is not { } buildRoot)
                return false;
            var objects = Path.Combine(buildRoot, "obj", Path.GetFileNameWithoutExtension(projectFile));
            var assets = new FileInfo(Path.Combine(objects, "project.assets.json"));
            if (!assets.Exists)
                return false;
            var marker = new FileInfo(Path.Combine(objects, RestoreMarkerName));
            var restored = marker.Exists && marker.LastWriteTimeUtc > assets.LastWriteTimeUtc ? marker.LastWriteTimeUtc : assets.LastWriteTimeUtc;
            return ProjectFiles(projectFile).Concat(BuildFiles(project)).Where(File.Exists).All(path => File.GetLastWriteTimeUtc(path) <= restored);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException) { return false; }
    }

    /// <summary>After a successful build that started at <paramref name="startedUtc"/>, project files older than that
    /// are known to be restored.</summary>
    public static void RecordRestore(GameProject project, string projectFile, DateTime startedUtc)
    {
        try
        {
            if (project.BuildRoot is not { } buildRoot)
                return;
            var objects = Path.Combine(buildRoot, "obj", Path.GetFileNameWithoutExtension(projectFile));
            if (!Directory.Exists(objects))
                return;
            var marker = Path.Combine(objects, RestoreMarkerName);
            File.WriteAllText(marker, "");
            File.SetLastWriteTimeUtc(marker, startedUtc);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
    private const string RestoreMarkerName = ".brutalforge-restore.stamp";

    private static string StampPath(GameProject project, bool server)
        => Path.Combine(project.BuildOutputDirectory(server ? project.ServerProject! : project.PlayerProject), StampName);

    private static IEnumerable<string> Inputs(GameProject project, bool server)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var projectFile in ProjectFiles(project.PlayerProject).Concat(server && project.ServerProject != null ? ProjectFiles(project.ServerProject) : []))
        {
            files.Add(projectFile);
            var directory = Path.GetDirectoryName(projectFile)!;
            AddTree(directory, "*", true, files);
            if (File.Exists(projectFile))
                AddCompileIncludes(projectFile, directory, files);
        }
        // Assets are not build inputs: the development player reads them live from the project, so editing a scene or
        // asset must never force a rebuild. Installed plugin packages are staged into the build output, so they count.
        AddTree(Path.Combine(project.Root, "Packages", "Installed"), "*", true, files);
        AddTree(Path.Combine(project.Root, "ProjectSettings"), "*", true, files);
        files.Add(Path.Combine(project.Root, "Packages", "packages.lock.json"));
        files.UnionWith(BuildFiles(project));
        return files.Where(File.Exists).Order(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> BuildFiles(GameProject project)
    {
        yield return Path.Combine(project.Root, "game.project.json");
        yield return Path.Combine(project.Root, "game.project.xml");
        for (var directory = new DirectoryInfo(project.Root); directory != null; directory = directory.Parent)
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json" })
                yield return Path.Combine(directory.FullName, name);
    }

    /// <summary>The project and every project it references, by full path.</summary>
    private static List<string> ProjectFiles(string projectFile)
    {
        var visited = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        pending.Enqueue(Path.GetFullPath(projectFile));
        while (pending.TryDequeue(out var path))
        {
            if (!seen.Add(path))
                continue;
            visited.Add(path);
            if (!File.Exists(path))
                continue;
            var document = new XmlDocument { XmlResolver = null };
            document.Load(path);
            foreach (var reference in document.GetElementsByTagName("ProjectReference").Cast<XmlElement>())
            {
                var include = reference.GetAttribute("Include");
                if (!string.IsNullOrWhiteSpace(include) && !include.Contains("$(", StringComparison.Ordinal))
                    pending.Enqueue(Path.GetFullPath(include, Path.GetDirectoryName(path)!));
            }
        }
        return visited;
    }

    /// <summary>Source compiled from outside the project folder (for example <c>../Editor/*.cs</c>) is a build input too.</summary>
    private static void AddCompileIncludes(string projectFile, string projectDirectory, HashSet<string> files)
    {
        var document = new XmlDocument { XmlResolver = null };
        document.Load(projectFile);
        var inside = Path.TrimEndingDirectorySeparator(projectDirectory) + Path.DirectorySeparatorChar;
        foreach (var element in document.GetElementsByTagName("Compile").Cast<XmlElement>())
            foreach (var include in element.GetAttribute("Include").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (include.Contains("$(", StringComparison.Ordinal))
                    continue;
                var full = Path.GetFullPath(include, projectDirectory);
                if (full.StartsWith(inside, StringComparison.OrdinalIgnoreCase))
                    continue;
                var wildcard = full.IndexOfAny(['*', '?']);
                if (wildcard < 0)
                    files.Add(full);
                else
                    AddTree(Path.GetDirectoryName(full[..wildcard] + "_")!, Path.GetFileName(full), include.Contains("**", StringComparison.Ordinal), files);
            }
    }

    private static void AddTree(string directory, string pattern, bool recursive, HashSet<string> files)
    {
        if (!Directory.Exists(directory))
            return;
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            foreach (var file in Directory.EnumerateFiles(current, pattern))
                if (!Ignored(file))
                    files.Add(file);
            if (recursive)
                foreach (var child in Directory.EnumerateDirectories(current))
                    if (!SkippedDirectories.Contains(Path.GetFileName(child)))
                        pending.Push(child);
        }
    }

    // Documentation and per-user IDE state never reach the build output.
    private static bool Ignored(string file)
        => file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".user", StringComparison.OrdinalIgnoreCase)
           || file.EndsWith(".DotSettings", StringComparison.OrdinalIgnoreCase);

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Describe(GameProject project, List<string> changed)
    {
        var repository = new DirectoryInfo(project.Root);
        while (repository != null && !Directory.Exists(Path.Combine(repository.FullName, ".git")))
            repository = repository.Parent;
        var root = repository?.FullName ?? project.Root;
        var names = changed.Take(3).Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));
        return changed.Count == 1 ? names.Single() + " changed"
            : string.Join(", ", names) + (changed.Count > 3 ? $" and {changed.Count - 3} more files changed" : " changed");
    }

    private static Dictionary<string, Input> Read(string stamp)
    {
        var inputs = new Dictionary<string, Input>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(stamp))
        {
            var fields = line.Split('\t');
            if (fields.Length != 4)
                throw new FormatException("Unexpected build record line.");
            inputs[fields[0]] = new(long.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture), long.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture), fields[3]);
        }
        return inputs;
    }

    private static void Write(string stamp, Dictionary<string, Input> inputs)
    {
        var text = new StringBuilder();
        foreach (var (path, input) in inputs.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            text.Append(path).Append('\t').Append(input.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\t')
                .Append(input.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('\t').Append(input.Hash).Append('\n');
        var pending = stamp + ".pending-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(pending, text.ToString());
            File.Move(pending, stamp, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}

/// <summary>Arguments shared by the editor's game builds.</summary>
internal static class GameBuildArguments
{
    /// <summary>
    /// MSBuild keeps worker nodes resident (~150 MB each) for several minutes after a build, and by default starts one
    /// per CPU core. The game's project graph is a narrow chain, so more than a few nodes add memory, not speed.
    /// </summary>
    internal const int MaxNodes = 4;

    public static void AddBuild(ProcessStartInfo info, GameProject project, string projectFile)
    {
        info.ArgumentList.Add("build");
        info.ArgumentList.Add(projectFile);
        if (PlayerBuildCache.RestoreIsCurrent(project, projectFile))
            info.ArgumentList.Add("--no-restore");
        info.ArgumentList.Add("-maxcpucount:" + Math.Clamp(Environment.ProcessorCount - 1, 1, MaxNodes));
        // Play and Compile must build the player identically, or each alternation relinks the executable.
        if (OperatingSystem.IsWindows() && string.Equals(Path.GetFullPath(projectFile), Path.GetFullPath(project.PlayerProject), StringComparison.OrdinalIgnoreCase))
            try
            {
                var icon = PlayerSettings.WriteWindowsIcon(project, PlayerSettings.Load(project).Icon, Path.Combine(AppContext.BaseDirectory, "Branding", "engine-icon.png"));
                info.ArgumentList.Add("-p:ApplicationIcon=" + icon);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
    }
}