using System.Runtime.Versioning;
using Vortice.Direct3D12;

namespace BrutalForge.Graphics.D3D12;

[SupportedOSPlatform("windows")]
internal sealed class D3D12Query
{
    public QueryTarget Target;
    public int Slot = -1;
    /// <summary>Submission that wrote the result (0 before the first).</summary>
    public ulong Serial;
    public bool Active;
}

[SupportedOSPlatform("windows")]
internal sealed unsafe partial class D3D12Gpu
{
    private const int QuerySlots = 4096;
    private ID3D12QueryHeap? occlusionHeap, timestampHeap;
    /// <summary>Where results are resolved: occlusion results first, then timestamps, 8 bytes each.</summary>
    private ID3D12Resource? queryResults;
    private ulong* queryValues;
    private ulong timestampFrequency = 1;
    private int nextOcclusionSlot, nextTimestampSlot;
    private readonly Stack<int> freeOcclusionSlots = new(), freeTimestampSlots = new();
    private D3D12Query? activeQuery;

    private void EnsureQueryHeaps()
    {
        if (occlusionHeap != null)
            return;
        occlusionHeap = Device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Occlusion, QuerySlots));
        timestampHeap = Device.CreateQueryHeap<ID3D12QueryHeap>(new QueryHeapDescription(QueryHeapType.Timestamp, QuerySlots));
        queryResults = Device.CreateCommittedResource(HeapType.Readback, HeapFlags.None, ResourceDescription.Buffer(QuerySlots * 2 * 8), ResourceStates.CopyDest);
        void* pointer;
        queryResults.Map(0, null, &pointer).CheckError();
        queryValues = (ulong*)pointer;
        Queue.GetTimestampFrequency(out timestampFrequency);
    }

    public override GpuQuery GenQuery() => new(Queries.Add(new D3D12Query()));

    public override void DeleteQuery(GpuQuery query)
    {
        if (Queries[query.Id] is { Slot: >= 0 } item)
            (item.Target == QueryTarget.Timestamp ? freeTimestampSlots : freeOcclusionSlots).Push(item.Slot);
        Queries.Remove(query.Id);
    }

    private int Slot(D3D12Query query, bool timestamp)
    {
        if (query.Slot >= 0)
            return query.Slot;
        EnsureQueryHeaps();
        var free = timestamp ? freeTimestampSlots : freeOcclusionSlots;
        query.Slot = free.Count > 0 ? free.Pop() : timestamp ? nextTimestampSlot++ % QuerySlots : nextOcclusionSlot++ % QuerySlots;
        return query.Slot;
    }

    private static QueryType OcclusionType(QueryTarget target) => target == QueryTarget.SamplesPassed ? QueryType.Occlusion : QueryType.BinaryOcclusion;

    public override void BeginQuery(QueryTarget target, GpuQuery query)
    {
        if (Queries[query.Id] is not { } item || target is not (QueryTarget.AnySamplesPassed or QueryTarget.AnySamplesPassedConservative or QueryTarget.SamplesPassed))
            return;
        item.Target = target;
        Slot(item, false);
        Commands.BeginQuery(occlusionHeap, OcclusionType(target), (uint)item.Slot);
        item.Active = true;
        item.Serial = RecordingSerial;
        activeQuery = item;
    }

    public override void EndQuery(QueryTarget target)
    {
        if (activeQuery is not { Active: true } query)
            return;
        // A query begun in an earlier submission ends here: its result is only defined within one, so it starts again.
        if (query.Serial != RecordingSerial)
            Commands.BeginQuery(occlusionHeap, OcclusionType(query.Target), (uint)query.Slot);
        Commands.EndQuery(occlusionHeap, OcclusionType(query.Target), (uint)query.Slot);
        Commands.ResolveQueryData(occlusionHeap, OcclusionType(query.Target), (uint)query.Slot, 1, queryResults, (ulong)query.Slot * 8);
        query.Active = false;
        query.Serial = RecordingSerial;
        activeQuery = null;
    }

    public override void QueryCounter(GpuQuery query)
    {
        if (Queries[query.Id] is not { } item)
            return;
        item.Target = QueryTarget.Timestamp;
        Slot(item, true);
        Commands.EndQuery(timestampHeap, QueryType.Timestamp, (uint)item.Slot);
        Commands.ResolveQueryData(timestampHeap, QueryType.Timestamp, (uint)item.Slot, 1, queryResults, (ulong)(QuerySlots + item.Slot) * 8);
        item.Serial = RecordingSerial;
    }

    public override ulong GetQueryObject(GpuQuery query, QueryResult parameter)
    {
        if (Queries[query.Id] is not { Slot: >= 0 } item || item.Serial == 0)
            return parameter == QueryResult.ResultAvailable ? 1UL : 0UL;
        if (parameter == QueryResult.ResultAvailable)
        {
            if (item.Serial > completedSerial)
                Retire(false);
            return item.Serial <= completedSerial ? 1UL : 0UL;
        }
        WaitFor(item.Serial);
        if (item.Target == QueryTarget.Timestamp)
            return (ulong)(queryValues[QuerySlots + item.Slot] * (1e9 / timestampFrequency));
        var value = queryValues[item.Slot];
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
        if (timeoutNanoseconds > 0 && fence.CompletedValue < serial)
        {
            fence.SetEventOnCompletion(serial, fenceEvent).CheckError();
            fenceEvent.WaitOne(TimeSpan.FromMilliseconds(Math.Min(timeoutNanoseconds / 1e6, int.MaxValue)));
        }
        Retire(false);
        return serial <= completedSerial ? SyncResult.ConditionSatisfied : SyncResult.TimeoutExpired;
    }

    public override void DeleteSync(GpuSync sync) { }

    private void DisposeQueries()
    {
        occlusionHeap?.Dispose();
        timestampHeap?.Dispose();
        queryResults?.Dispose();
    }
}
