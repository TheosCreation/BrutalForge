using Brutal.Concurrency.Jobs;

namespace BrutalForge.Runtime.Threading;

/// <summary>Background Jobs.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Threading.BackgroundJobs.html">Open in Script Reference</seealso>.</remarks>
public static class BackgroundJobs
{
    private sealed class WorkJob(Action run) : IJob
    {
        public void Run() => run();
    }

    public static Task<T> RunAsync<T>(Func<T> operation, string name)
    {
        return Await(RunParallelAsync([operation], name));

        static async Task<T> Await(Task<T[]> task) => (await task.ConfigureAwait(false))[0];
    }

    public static Task<T[]> RunParallelAsync<T>(IReadOnlyList<Func<T>> operations, string name)
    {
        if (operations.Count == 0)
            return Task.FromResult(Array.Empty<T>());
        var runnerCount = (uint)Math.Clamp(Math.Min(operations.Count, Environment.ProcessorCount - 1), 1, 8);
        var scheduler = new JobScheduler(runnerCount, name, ThreadPriority.BelowNormal);
        var completions = new TaskCompletionSource<T>[operations.Count];
        for (var i = 0; i < operations.Count; i++)
        {
            var index = i;
            var completion = completions[i] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            scheduler.Queue(new WorkJob(() =>
            {
                try
                {
                    completion.TrySetResult(operations[index]());
                }
                catch (Exception error) { completion.TrySetException(error); }
            }), 1);
        }
        scheduler.ExecuteJobs();
        return AwaitAll(Task.WhenAll(completions.Select(completion => completion.Task)), scheduler);

        static async Task<T[]> AwaitAll(Task<T[]> all, JobScheduler scheduler)
        {
            try
            {
                var result = await all.ConfigureAwait(false);
                scheduler.Wait();
                return result;
            }
            finally { GC.KeepAlive(scheduler); }
        }
    }
}
