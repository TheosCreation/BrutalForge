using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Platform;

/// <summary>Discord Presence Settings.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Platform.DiscordPresenceSettings.html">Open in Script Reference</seealso>.</remarks>
public sealed class DiscordPresenceSettings
{
    public bool Enabled;
    public string ApplicationId = "", Details = "Playing", LargeImage = "", LargeImageText = "";
    public static bool ValidApplicationId(string value) => value.Length is > 0 and <= 20
        && value.All(c => c is >= '0' and <= '9') && ulong.TryParse(value, out var id) && id > 0;
}

/// <summary>Discord Activity.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Platform.DiscordActivity.html">Open in Script Reference</seealso>.</remarks>
public sealed record DiscordActivity(string Details, string? State = null, string? LargeImage = null, string? LargeImageText = null, long? StartedAt = null);

// Local desktop IPC only. All connection, retry and throttling work stays off the frame thread.
/// <summary>Discord Presence.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Platform.DiscordPresence.html">Open in Script Reference</seealso>.</remarks>
public sealed class DiscordPresence : IDisposable
{
    private readonly string applicationId;
    private readonly Func<CancellationToken, Task<Stream>> connect;
    private readonly TimeSpan updateInterval, retryInterval;
    private readonly CancellationTokenSource stop = new();
    private DiscordActivity? desired;
    private int disposed;
    private string status = "Waiting for Discord", lastError = "";
    public string Status => Volatile.Read(ref status);
    public string LastError => Volatile.Read(ref lastError);
    internal Task Completion
    {
        get;
    }
    public DiscordPresence(string applicationId) : this(applicationId, ConnectDesktopAsync, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(10)) { }
    internal DiscordPresence(string applicationId, Func<CancellationToken, Task<Stream>> connect, TimeSpan updateInterval, TimeSpan retryInterval)
    {
        if (!DiscordPresenceSettings.ValidApplicationId(applicationId))
            throw new ArgumentException("Enter the numeric Discord Application ID.", nameof(applicationId));
        this.applicationId = applicationId;
        this.connect = connect;
        this.updateInterval = updateInterval;
        this.retryInterval = retryInterval;
        Completion = Task.Run(RunAsync);
    }
    public void SetActivity(DiscordActivity? activity)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        Volatile.Write(ref desired, activity);
    }
    public void Clear() => SetActivity(null);
    private async Task RunAsync()
    {
        var token = stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var stream = await connect(token);
                    await RunConnectionAsync(stream, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) when (error is IOException or SocketException or TimeoutException or OperationCanceledException or JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                    Volatile.Write(ref lastError, error.Message);
                    Volatile.Write(ref status, "Waiting for Discord");
                }
                await Task.Delay(retryInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { Volatile.Write(ref status, "Stopped"); }
    }
    private async Task RunConnectionAsync(Stream stream, CancellationToken token)
    {
        var ready = false;
        try
        {
            await WriteFrameAsync(stream, 0, JsonSerializer.SerializeToUtf8Bytes(new
            {
                v = 1,
                client_id = applicationId
            }), token);
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshake.CancelAfter(TimeSpan.FromSeconds(5));
                while (!ready)
                {
                    var frame = await ReadFrameAsync(stream, handshake.Token);
                    if (frame.Op == 3)
                    {
                        await WriteFrameAsync(stream, 4, frame.Data, handshake.Token);
                        continue;
                    }
                    if (frame.Op != 1)
                        throw new IOException("Discord closed the handshake.");
                    using var message = JsonDocument.Parse(frame.Data);
                    if (message.RootElement.TryGetProperty("evt"u8, out var evt))
                    {
                        if (evt.GetString() == "ERROR")
                            throw new InvalidDataException("Discord rejected the Application ID.");
                        ready = evt.GetString() == "READY";
                    }
                }
            }
            Volatile.Write(ref status, "Connected");
            Volatile.Write(ref lastError, "");
            DiscordActivity? sent = null;
            var first = true;
            string? pending = null;
            var nextSend = DateTimeOffset.MinValue;
            var acknowledgedBy = DateTimeOffset.MaxValue;
            var read = ReadFrameAsync(stream, token);
            var tick = Task.Delay(TimeSpan.FromMilliseconds(100), token);
            while (!token.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow > acknowledgedBy)
                    throw new IOException("Discord did not acknowledge the activity update.");
                var activity = Volatile.Read(ref desired);
                if (pending == null && DateTimeOffset.UtcNow >= nextSend && (first || activity != sent))
                {
                    pending = Guid.NewGuid().ToString("N");
                    await WriteFrameAsync(stream, 1, ActivityPayload(activity, pending), token);
                    sent = activity;
                    first = false;
                    nextSend = DateTimeOffset.UtcNow + updateInterval;
                    acknowledgedBy = DateTimeOffset.UtcNow.AddSeconds(10);
                }
                await Task.WhenAny(read, tick);
                token.ThrowIfCancellationRequested();
                if (read.IsCompleted)
                {
                    var frame = await read;
                    if (frame.Op == 2)
                        throw new IOException("Discord disconnected.");
                    if (frame.Op == 3)
                        await WriteFrameAsync(stream, 4, frame.Data, token);
                    else if (frame.Op == 1)
                    {
                        using var message = JsonDocument.Parse(frame.Data);
                        var value = message.RootElement;
                        if (value.TryGetProperty("evt"u8, out var evt) && evt.GetString() == "ERROR")
                            throw new InvalidDataException("Discord rejected the activity update.");
                        if (value.TryGetProperty("nonce"u8, out var nonce) && nonce.GetString() == pending)
                        {
                            pending = null;
                            acknowledgedBy = DateTimeOffset.MaxValue;
                        }
                    }
                    read = ReadFrameAsync(stream, token);
                }
                if (tick.IsCompleted)
                    tick = Task.Delay(TimeSpan.FromMilliseconds(100), token);
            }
        }
        finally
        {
            if (ready)
            {
                using var clearTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                try
                {
                    await WriteFrameAsync(stream, 1, ActivityPayload(null, Guid.NewGuid().ToString("N")), clearTimeout.Token);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            }
        }
    }
    internal static byte[] ActivityPayload(DiscordActivity? activity, string nonce)
    {
        JsonObject? data = null;
        if (activity != null)
        {
            data = new();
            if (Text(activity.Details) is { } details)
                data["details"] = details;
            if (Text(activity.State) is { } state)
                data["state"] = state;
            if (activity.StartedAt is > 0)
                data["timestamps"] = new JsonObject { ["start"] = activity.StartedAt };
            if (Text(activity.LargeImage) is { } image)
                data["assets"] = new JsonObject { ["large_image"] = image, ["large_text"] = Text(activity.LargeImageText) };
        }
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["cmd"] = "SET_ACTIVITY", ["args"] = new JsonObject { ["pid"] = Environment.ProcessId, ["activity"] = data }, ["nonce"] = nonce });
    }
    private static string? Text(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var result = new StringBuilder();
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 128)
                break;
            result.Append(rune);
            bytes += rune.Utf8SequenceLength;
        }
        if (result.Length == 1)
            result.Append(' ');
        return result.ToString();
    }
    internal static async Task WriteFrameAsync(Stream stream, int opcode, byte[] payload, CancellationToken token)
    {
        var bytes = new byte[payload.Length + 8];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), payload.Length);
        payload.CopyTo(bytes, 8);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }
    internal static async Task<(int Op, byte[] Data)> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[8];
        await stream.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > 1024 * 1024)
            throw new InvalidDataException("Invalid Discord IPC frame size.");
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token);
        return (BinaryPrimitives.ReadInt32LittleEndian(header), payload);
    }
    private static async Task<Stream> ConnectDesktopAsync(CancellationToken token)
    {
        for (var i = 0; i < 10; i++)
        {
            if (OperatingSystem.IsWindows())
            {
                var pipe = new NamedPipeClientStream(".", "discord-ipc-" + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(50, token);
                    return pipe;
                }
                catch (Exception error) when (error is IOException or TimeoutException) { pipe.Dispose(); }
                catch { pipe.Dispose(); throw; }
            }
            else
            {
                var directories = new[] { Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), Environment.GetEnvironmentVariable("TMPDIR"), Environment.GetEnvironmentVariable("TMP"), Environment.GetEnvironmentVariable("TEMP"), "/tmp" }.Where(d => !string.IsNullOrEmpty(d)).Distinct();
                foreach (var directory in directories)
                {
                    var path = Path.Combine(directory!, "discord-ipc-" + i);
                    if (!File.Exists(path))
                        continue;
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(100);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token);
                        return new NetworkStream(socket, true);
                    }
                    catch (Exception error) when (error is SocketException or OperationCanceledException && !token.IsCancellationRequested) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
            }
        }
        throw new IOException("Discord desktop is not running or its IPC connection is unavailable.");
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        stop.Cancel();
        _ = Completion.ContinueWith(_ => stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

/// <summary>Discord Services.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Platform.DiscordServices.html">Open in Script Reference</seealso>.</remarks>
public static class DiscordServices
{
    private static DiscordActivity? defaultActivity;
    private static string? lastState;
    public static DiscordPresence? Current
    {
        get; private set;
    }
    public static void SetState(string state)
    {
        if (Current == null || defaultActivity == null || state == lastState)
            return;
        lastState = state;
        Current.SetActivity(defaultActivity with
        {
            State = state
        });
    }
    public static IDisposable StartSession(PlayerSettings settings, bool editorPlay = false)
    {
        if (Current != null)
            throw new InvalidOperationException("A Discord game session is already running.");
        var options = settings.Discord;
        if (editorPlay || !options.Enabled || !DiscordPresenceSettings.ValidApplicationId(options.ApplicationId))
            return new Session(null);
        var client = Current = new DiscordPresence(options.ApplicationId);
        defaultActivity = new(options.Details, LargeImage: options.LargeImage, LargeImageText: options.LargeImageText, StartedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        lastState = null;
        client.SetActivity(defaultActivity);
        return new Session(client);
    }
    private sealed class Session(DiscordPresence? client) : IDisposable
    {
        public void Dispose()
        {
            client?.Dispose();
            if (ReferenceEquals(Current, client))
            {
                Current = null;
                defaultActivity = null;
                lastState = null;
            }
        }
    }
}
