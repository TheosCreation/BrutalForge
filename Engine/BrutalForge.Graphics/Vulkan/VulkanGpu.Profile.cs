using Brutal;
using Brutal.VulkanApi;

namespace BrutalForge.Graphics.Vulkan;

/// <summary>
/// BRUTALFORGE_VULKAN_PROFILE=1: GPU timestamps at every render pass, dispatch and present, logged once a second as the
/// GPU time between consecutive marks (what ran after each mark). Tile-based GPUs overlap passes, so the split is
/// approximate; the total is the frame's GPU time.
/// </summary>
internal sealed unsafe partial class VulkanGpu
{
    internal static readonly bool Profile = Environment.GetEnvironmentVariable("BRUTALFORGE_VULKAN_PROFILE") == "1";
    private const int ProfileFrames = 4, ProfileMarks = 128;
    private VkQueryPool profilePool;
    private readonly string[][] profileLabels = [.. Enumerable.Range(0, ProfileFrames).Select(_ => new string[ProfileMarks])];
    private readonly int[] profileCounts = new int[ProfileFrames];
    private readonly ulong[] profileSerials = new ulong[ProfileFrames];
    private int profileFrame;
    private long nextProfileLog;
    private readonly Dictionary<string, (double Total, int Count)> profileSums = [];
    private int profileSummedFrames;

    /// <summary>Writes a timestamp labelled <paramref name="label"/> into this frame's marks (outside render passes only).</summary>
    internal void ProfileMark(string label)
    {
        if (!Profile || passActive)
            return;
        if (profilePool.IsNull())
        {
            var info = new VkQueryPoolCreateInfo { QueryType = VkQueryType.Timestamp, QueryCount = ProfileFrames * ProfileMarks };
            profilePool = Device.CreateQueryPool(in info, null);
        }
        var frame = profileFrame;
        var count = profileCounts[frame];
        if (count >= ProfileMarks)
            return;
        if (count == 0)
            commands.ResetQueryPool(profilePool, frame * ProfileMarks, ProfileMarks);
        commands.WriteTimestamp(VkPipelineStageFlags.BottomOfPipeBit, profilePool, frame * ProfileMarks + count);
        profileLabels[frame][count] = label;
        profileCounts[frame] = count + 1;
        profileSerials[frame] = RecordingSerial;
    }

    /// <summary>Ends the frame's marks; reads back the oldest finished frame and logs averages once a second.</summary>
    internal void ProfileFrameEnd()
    {
        if (!Profile)
            return;
        ProfileMark("(end)");
        profileFrame = (profileFrame + 1) % ProfileFrames;
        var frame = profileFrame;
        var count = profileCounts[frame];
        if (count > 1 && profileSerials[frame] <= completedSerial)
        {
            var values = new ulong[count];
            fixed (ulong* pointer = values)
                if (Device.GetQueryPoolResults(profilePool, frame * ProfileMarks, count, new ReadOnlySpan<byte>(pointer, count * 8),
                        new ByteSize64(8), VkQueryResultFlags._64Bit) == VkResult.Success)
                {
                    var period = Properties.Limits.TimestampPeriod / 1e6;
                    for (var i = 0; i + 1 < count; i++)
                    {
                        var label = profileLabels[frame][i];
                        var milliseconds = (values[i + 1] - values[i]) * period;
                        profileSums[label] = profileSums.TryGetValue(label, out var sum) ? (sum.Total + milliseconds, sum.Count + 1) : (milliseconds, 1);
                    }
                    profileSums["TOTAL"] = profileSums.TryGetValue("TOTAL", out var total)
                        ? (total.Total + (values[count - 1] - values[0]) * period, total.Count + 1) : ((values[count - 1] - values[0]) * period, 1);
                    profileSummedFrames++;
                }
        }
        profileCounts[frame] = 0;
        var now = Environment.TickCount64;
        if (now < nextProfileLog || profileSummedFrames == 0)
            return;
        nextProfileLog = now + 1000;
        var lines = profileSums.OrderByDescending(pair => pair.Value.Total)
            .Select(pair => $"{pair.Value.Total / profileSummedFrames:0.00} ms {pair.Key} (x{pair.Value.Count / (double)profileSummedFrames:0.#})");
        Console.Error.WriteLine($"[vk profile] {profileSummedFrames} frames: {string.Join(" | ", lines)}");
        profileSums.Clear();
        profileSummedFrames = 0;
    }

    private void DisposeProfile()
    {
        if (!profilePool.IsNull())
            Device.DestroyQueryPool(profilePool, null);
    }
}
