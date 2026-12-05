using System.Text.RegularExpressions;
using Brutal.OpenGlApi;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Rendering;

/// <summary>How much rendering a device can afford, used to pick a fresh install's graphics settings.</summary>
public enum DeviceTier
{
    /// <summary>An entry-level phone or tablet (an old or budget GPU, or 3 GB of memory or less): costly effects start off.</summary>
    Low,
    /// <summary>A capable phone or tablet.</summary>
    Medium,
    /// <summary>A desktop or laptop.</summary>
    High
}

/// <summary>
/// Classifies this device once, from the GPU's name (GL_RENDERER) and the memory installed. Desktops are always
/// <see cref="DeviceTier.High"/>. <c>BRUTALFORGE_DEVICE_TIER</c> (Low, Medium or High) overrides it for testing.
/// </summary>
public static class DeviceClass
{
    private static DeviceTier? tier;

    /// <summary>This device's tier. Read it once an OpenGL context is current (the GPU name comes from the driver).</summary>
    public static DeviceTier Tier => tier ?? Detect();

    private static DeviceTier Detect()
    {
        if (Enum.TryParse<DeviceTier>(Environment.GetEnvironmentVariable("BRUTALFORGE_DEVICE_TIER"), true, out var forced))
            return (tier = forced).Value;
        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
            return (tier = DeviceTier.High).Value;
        var gpu = RendererName();
        var memory = InstalledMemoryGigabytes();
        var result = memory is > 0 and <= 3.2 || LowEndGpu(gpu) ? DeviceTier.Low : DeviceTier.Medium;
        // Without a current context the GPU is unknown: answer from memory alone, and ask again later.
        if (gpu.Length == 0)
            return result;
        DebugConsole.Renderer.Info($"Device tier {result}: {gpu}, {memory:0.0} GB memory");
        return (tier = result).Value;
    }

    /// <summary>
    /// Entry-level mobile GPUs: Adreno 3xx-5xx and 600-619 (budget 6xx), Mali Utgard/Midgard (Mali-4xx, Mali-T) and the
    /// small Bifrost/Valhall parts (Mali-G31 to G57), and PowerVR GE/GX parts.
    /// </summary>
    internal static bool LowEndGpu(string renderer)
    {
        if (Regex.Match(renderer, @"Adreno\D*(\d{3})") is { Success: true } adreno)
            return int.Parse(adreno.Groups[1].Value) is < 620;
        if (Regex.IsMatch(renderer, @"Mali-(4\d\d|T\d)"))
            return true;
        if (Regex.Match(renderer, @"Mali-G(\d+)") is { Success: true } mali)
            return int.Parse(mali.Groups[1].Value) is < 60;
        return Regex.IsMatch(renderer, @"PowerVR.*\bG[EX]\d");
    }

    private static unsafe string RendererName()
    {
        if (OpenGl.Native.glGetString == null)
            return "";
        return System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)OpenGl.Native.glGetString((GlEnum)0x1F01)) ?? "";
    }

    // MemTotal from /proc/meminfo (Linux and Android), in gigabytes; 0 when unknown.
    private static double InstalledMemoryGigabytes()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
                if (line.StartsWith("MemTotal:", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(9).Trim().TrimEnd("kB").Trim(), out var kilobytes))
                    return kilobytes / 1048576d;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return 0;
    }
}
