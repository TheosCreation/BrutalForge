using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;

namespace BrutalForge.Editor;

// Prefab editors run in separate processes, while the Content window belongs to the main editor.
internal sealed class MainEditorContentSession : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly ConcurrentQueue<string> reveals = new();
    private static string? snapshot;
    internal static void PublishSnapshot(string json) => Volatile.Write(ref snapshot, json);

    internal static string ReadSnapshot(string name)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(1000);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, leaveOpen: true);
        writer.WriteLine("snapshot");
        return reader.ReadLine() ?? throw new IOException("Main editor asset snapshot is unavailable.");
    }
    public string Name { get; } = "BrutalForge.Content." + Guid.NewGuid().ToString("N");

    public MainEditorContentSession() => _ = Listen();
    public bool TakeReveal(out string reference) => reveals.TryDequeue(out reference!);

    public static bool SendReveal(string name, string reference)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(500);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, leaveOpen: true);
            writer.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(reference)));
            return reader.ReadLine() == "ok";
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    private async Task Listen()
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation.Token);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var encoded = await reader.ReadLineAsync(cancellation.Token);
                if (encoded == null)
                    continue;
                if (encoded == "snapshot")
                {
                    await writer.WriteLineAsync(Volatile.Read(ref snapshot) ?? "null");
                    continue;
                }
                try
                {
                    reveals.Enqueue(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
                    await writer.WriteLineAsync("ok");
                }
                catch (FormatException) { await writer.WriteLineAsync("invalid"); }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    public void Dispose()
    {
        cancellation.Cancel();
        cancellation.Dispose();
    }
}
