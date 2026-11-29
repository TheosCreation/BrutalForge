using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace BrutalForge.Editor;

// One editor window per asset, even when it is opened from another editor process.
internal sealed class PrefabWindowSession : IDisposable
{
    private readonly Mutex mutex;
    private readonly CancellationTokenSource cancellation = new();
    private readonly string key;
    private readonly List<PrefabWindowSession> renamedSessions = [];
    private int focusRequested;
    private readonly ConcurrentQueue<PrefabDrop> drops = new();
    internal readonly record struct PrefabDrop(string Reference, int X, int Y);
    public nint WindowHandle;
    private PrefabWindowSession(Mutex mutex, string key)
    {
        this.mutex = mutex;
        this.key = key;
        _ = Listen();
    }
    internal static string Key(string path) => "BrutalForge.Prefab." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
    public static PrefabWindowSession? Acquire(string path)
    {
        var key = Key(path);
        var mutex = new Mutex(false, @"Local\" + key);
        var acquired = false;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException) { acquired = true; }
        if (acquired)
            return new(mutex, key);
        mutex.Dispose();
        FocusExisting(path);
        return null;
    }
    public void FollowRename(string path)
    {
        var nextKey = Key(path);
        if (nextKey == key || renamedSessions.Any(s => s.key == nextKey))
            return;
        var alias = Acquire(path) ?? throw new InvalidOperationException("The renamed prefab is already open in another window.");
        alias.WindowHandle = WindowHandle;
        renamedSessions.Add(alias);
    }
    public bool TakeFocus()
    {
        var requested = Interlocked.Exchange(ref focusRequested, 0) != 0;
        foreach (var alias in renamedSessions)
            requested |= alias.TakeFocus();
        return requested;
    }
    public bool TakeDrop(out PrefabDrop drop)
    {
        if (drops.TryDequeue(out drop))
            return true;
        foreach (var alias in renamedSessions)
        if (alias.TakeDrop(out drop))
            return true;
        drop = default;
        return false;
    }
    public static bool SendDrop(string path, string reference, int x, int y)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Key(path), PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(200);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine($"drop\t{Convert.ToBase64String(Encoding.UTF8.GetBytes(reference))}\t{x}\t{y}");
            return reader.ReadLine() == "ok";
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }
    public static bool FocusExisting(string path)
    {
        var key = Key(path);
        if (!Mutex.TryOpenExisting(@"Local\" + key, out var existing))
            return false;
        existing.Dispose();
        try
        {
            using var pipe = new NamedPipeClientStream(".", key, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(1000);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine("focus");
            var reply = reader.ReadLine()?.Split(' ');
            if (reply is { Length: 2 } && int.TryParse(reply[0], out var pid) && long.TryParse(reply[1], out var handle))
            {
                AllowSetForegroundWindow((uint)pid);
                FocusWindow((nint)handle);
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { }
        return true;
    }
    internal static void FocusWindow(nint handle)
    {
        if (handle == 0)
            return;
        if (IsIconic(handle))
            ShowWindow(handle, 9);
        SetForegroundWindow(handle);
    }
    private async Task Listen()
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(key, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation.Token);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var message = await reader.ReadLineAsync(cancellation.Token);
                if (message == "focus")
                {
                    Interlocked.Exchange(ref focusRequested, 1);
                    await writer.WriteLineAsync($"{Environment.ProcessId} {Volatile.Read(ref WindowHandle).ToInt64()}");
                }
                else if (message?.Split('\t') is ["drop", var encoded, var x, var y]
                    && int.TryParse(x, out var cursorX) && int.TryParse(y, out var cursorY))
                {
                    try
                    {
                        drops.Enqueue(new(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)), cursorX, cursorY));
                        await writer.WriteLineAsync("ok");
                    }
                    catch (FormatException) { await writer.WriteLineAsync("invalid"); }
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }
    public void Dispose()
    {
        foreach (var alias in renamedSessions)
            alias.Dispose();
        cancellation.Cancel();
        mutex.ReleaseMutex();
        mutex.Dispose();
        cancellation.Dispose();
    }
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint process);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}
