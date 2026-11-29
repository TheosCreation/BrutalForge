using System.Collections.Concurrent;
namespace BrutalForge.Editor;

// Keep the editor responsive even if the player prints faster than a frame can consume.
internal sealed class ConsoleMessageQueue
{
    internal const int Capacity = 4096;
    internal const int FrameBudget = 256;
    private readonly ConcurrentQueue<string> pending = new();
    private int count, dropped;
    internal void Enqueue(string message)
    {
        if (Interlocked.Increment(ref count) > Capacity)
        {
            Interlocked.Decrement(ref count);
            Interlocked.Increment(ref dropped);
            return;
        }
        pending.Enqueue(message);
    }
    internal bool TryDequeue(out string message)
    {
        if (pending.TryDequeue(out message!))
        {
            Interlocked.Decrement(ref count);
            return true;
        }
        message = "";
        return false;
    }
    internal IEnumerable<string> Drain()
    {
        // Never let a busy producer keep the UI thread in an endless drain loop.
        for (var i = 0; i < FrameBudget && TryDequeue(out var message); i++)
            yield return message;
        var skipped = Interlocked.Exchange(ref dropped, 0);
        if (skipped > 0)
            yield return $"[warn] Console flood: {skipped} additional messages omitted to keep the editor responsive. Earlier queued messages are preserved.";
    }
}
