using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

internal sealed class QueryObject
{
    public QueryTarget Target;
    public int Slot = -1;
    /// <summary>Submission that wrote the result (0 before the first).</summary>
    public ulong Serial;
    public bool Active, Begun, Reset;
}

internal sealed unsafe partial class VulkanGpu
{
    private const int QuerySlots = 4096;
    private VkQueryPool occlusionPool, timestampPool;
    private int nextOcclusionSlot, nextTimestampSlot;
    private readonly Stack<int> freeOcclusionSlots = new(), freeTimestampSlots = new();
    private QueryObject? activeQuery;

    private void EnsureQueryPools()
    {
        if (!occlusionPool.IsNull())
            return;
        var occlusion = new VkQueryPoolCreateInfo { QueryType = VkQueryType.Occlusion, QueryCount = QuerySlots };
        occlusionPool = Device.CreateQueryPool(in occlusion, null);
        var timestamps = new VkQueryPoolCreateInfo { QueryType = VkQueryType.Timestamp, QueryCount = QuerySlots };
        timestampPool = Device.CreateQueryPool(in timestamps, null);
    }

    public override GpuQuery GenQuery() => new(Queries.Add(new QueryObject()));

    public override void DeleteQuery(GpuQuery query)
    {
        if (Queries[query.Id] is { Slot: >= 0 } item)
            (item.Target == QueryTarget.Timestamp ? freeTimestampSlots : freeOcclusionSlots).Push(item.Slot);
        Queries.Remove(query.Id);
    }

    private int Slot(QueryObject query, bool timestamp)
    {
        if (query.Slot >= 0)
            return query.Slot;
        EnsureQueryPools();
        var free = timestamp ? freeTimestampSlots : freeOcclusionSlots;
        query.Slot = free.Count > 0 ? free.Pop() : timestamp ? nextTimestampSlot++ % QuerySlots : nextOcclusionSlot++ % QuerySlots;
        return query.Slot;
    }

    private void ResetSlot(QueryObject query, VkQueryPool pool)
    {
        // Reset outside any pass, before this submission's main work.
        QueryResetCommands.ResetQueryPool(pool, query.Slot, 1);
        query.Serial = RecordingSerial;
    }

    public override void BeginQuery(QueryTarget target, GpuQuery query)
    {
        if (Queries[query.Id] is not { } item || target is not (QueryTarget.AnySamplesPassed or QueryTarget.AnySamplesPassedConservative or QueryTarget.SamplesPassed))
            return;
        item.Target = target;
        Slot(item, false);
        ResetSlot(item, occlusionPool);
        item.Active = true;
        item.Begun = false;
        activeQuery = item;
        if (passActive)
            BeginActiveQuery();
    }

    private void BeginActiveQuery()
    {
        if (activeQuery is not { Active: true, Begun: false } query)
            return;
        commands.BeginQuery(occlusionPool, query.Slot, 0);
        query.Begun = true;
    }

    /// <summary>A query begun outside a pass starts with the next one.</summary>
    private void BeginQueriesForPass() => BeginActiveQuery();

    /// <summary>Vulkan queries cannot span render passes: one still open ends with its pass.</summary>
    private void EndQueriesForPass()
    {
        if (activeQuery is { Begun: true } query)
        {
            commands.EndQuery(occlusionPool, query.Slot);
            query.Begun = false;
            query.Active = false;
            activeQuery = null;
        }
    }

    public override void EndQuery(QueryTarget target)
    {
        if (activeQuery is not { } query)
            return;
        if (query.Begun)
            commands.EndQuery(occlusionPool, query.Slot);
        else
        {
            // No draw happened inside a pass: nothing passed. Write an empty result so the query completes.
            EnsurePass();
            commands.BeginQuery(occlusionPool, query.Slot, 0);
            commands.EndQuery(occlusionPool, query.Slot);
        }
        query.Begun = false;
        query.Active = false;
        activeQuery = null;
    }

    public override void QueryCounter(GpuQuery query)
    {
        if (Queries[query.Id] is not { } item)
            return;
        item.Target = QueryTarget.Timestamp;
        Slot(item, true);
        ResetSlot(item, timestampPool);
        commands.WriteTimestamp(VkPipelineStageFlags.BottomOfPipeBit, timestampPool, item.Slot);
    }

    public override ulong GetQueryObject(GpuQuery query, QueryResult parameter)
    {
        if (Queries[query.Id] is not { Slot: >= 0 } item || item.Serial == 0)
            return parameter == QueryResult.ResultAvailable ? 1UL : 0UL;
        var pool = item.Target == QueryTarget.Timestamp ? timestampPool : occlusionPool;
        if (parameter == QueryResult.ResultAvailable)
        {
            if (item.Serial >= RecordingSerial)
                return 0;
            var values = stackalloc ulong[2];
            var result = Device.GetQueryPoolResults(pool, item.Slot, 1, new ReadOnlySpan<byte>(values, 16), new ByteSize64(16),
                VkQueryResultFlags._64Bit | VkQueryResultFlags.WithAvailabilityBit);
            return result == VkResult.Success && values[1] != 0 ? 1UL : 0UL;
        }
        ulong value = 0;
        // A result the GPU has written is read straight away: its submission's fence may not have signalled yet (the
        // frame timer's end mark comes just before the present), and waiting for it stalls the next frame.
        if (item.Serial >= RecordingSerial
            || Device.GetQueryPoolResults(pool, item.Slot, 1, new ReadOnlySpan<byte>(&value, 8), new ByteSize64(8), VkQueryResultFlags._64Bit) != VkResult.Success)
        {
            WaitFor(item.Serial);
            Device.GetQueryPoolResults(pool, item.Slot, 1, new ReadOnlySpan<byte>(&value, 8), new ByteSize64(8), VkQueryResultFlags._64Bit | VkQueryResultFlags.WaitBit);
        }
        if (item.Target == QueryTarget.Timestamp)
            return (ulong)(value * (double)Properties.Limits.TimestampPeriod);
        return item.Target == QueryTarget.SamplesPassed ? value : value != 0 ? 1UL : 0UL;
    }

    // ---- Fences: a fence is the submission recording now ----

    public override GpuSync FenceSync() => new((nint)RecordingSerial);

    public override SyncResult ClientWaitSync(GpuSync sync, bool flush, ulong timeoutNanoseconds)
    {
        var serial = (ulong)sync.Handle;
        if (serial <= completedSerial)
            return SyncResult.AlreadySignaled;
        if (serial >= RecordingSerial)
        {
            if (timeoutNanoseconds == 0 && !flush)
                return SyncResult.TimeoutExpired;
            Submit();
        }
        if (timeoutNanoseconds > 0)
            foreach (var submission in pendingSubmissions.ToArray())
                if (submission.Serial <= serial)
                {
                    var fence = submission.Fence;
                    Device.WaitForFences(new ReadOnlySpan<VkFence>(&fence, 1), true, (nint)Math.Min(timeoutNanoseconds, (ulong)nint.MaxValue));
                }
        Retire(false);
        return serial <= completedSerial ? SyncResult.ConditionSatisfied : SyncResult.TimeoutExpired;
    }

    public override void DeleteSync(GpuSync sync) { }

    private void DisposeQueries()
    {
        if (!occlusionPool.IsNull())
            Device.DestroyQueryPool(occlusionPool, null);
        if (!timestampPool.IsNull())
            Device.DestroyQueryPool(timestampPool, null);
    }
}
