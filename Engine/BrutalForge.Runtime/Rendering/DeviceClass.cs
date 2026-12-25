using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrutalForge.Graphics;
using BrutalForge.Runtime.Logging;

namespace BrutalForge.Runtime.Rendering;

/// <summary>How much rendering a device can afford, used to pick a fresh install's graphics settings.</summary>
public enum DeviceTier
{
    /// <summary>
    /// An entry-level GPU (an old or budget phone GPU, a phone with 3 GB of memory or less, or a weak desktop GPU such as a
    /// GeForce GT or Intel HD Graphics): the costliest shader paths are compiled out, the world renders at a lower
    /// resolution, half the particles spawn, and shadows and reflections start off.
    /// </summary>
    Low,
    /// <summary>A capable phone or tablet.</summary>
    Medium,
    /// <summary>A desktop or laptop with a capable GPU.</summary>
    High
}

/// <summary>
/// Classifies this device once, from the GPU's name and the memory installed, unless the player chose a tier
/// (<see cref="Chosen"/>, kept per machine). <c>BRUTALFORGE_DEVICE_TIER</c> (Low, Medium or High) overrides both for testing.
/// </summary>
public static class DeviceClass
{
    private static DeviceTier? tier, detected;

    private static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrutalForge", "device-tier.json");

    /// <summary>
    /// This device's tier: <see cref="Chosen"/> when the player picked one, else <see cref="Detected"/>. Read it once a
    /// graphics device exists (the GPU name comes from the driver). It is fixed for the run: a new choice applies on the next.
    /// </summary>
    public static DeviceTier Tier => tier ?? Resolve();

    /// <summary>The tier this hardware was classified as, before the player's choice.</summary>
    public static DeviceTier Detected => detected ?? Detect();

    /// <summary>True on a phone or tablet, where <see cref="DeviceTier.Low"/> also means a CPU that cannot afford much.</summary>
    public static bool Mobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>
    /// The tier the player chose in a settings menu, or null to use <see cref="Detected"/>. Saved per machine and read at
    /// start: setting it does not change <see cref="Tier"/> for this run (restart the session to apply it).
    /// </summary>
    public static DeviceTier? Chosen
    {
        get
        {
            try
            {
                return File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath))?["Tier"]?.GetValue<string>() is { } name
                    && Enum.TryParse<DeviceTier>(name, true, out var chosen) ? chosen : null;
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        set
        {
            try
            {
                if (value == null)
                {
                    if (File.Exists(SettingsPath))
                        File.Delete(SettingsPath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                var pending = SettingsPath + ".pending-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(pending, new JsonObject { ["Tier"] = value.Value.ToString() }.ToJsonString());
                    File.Move(pending, SettingsPath, true);
                }
                finally
                {
                    if (File.Exists(pending))
                        File.Delete(pending);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                DebugConsole.Renderer.Warning($"Could not save the GPU tier: {error.Message}");
            }
        }
    }

    private static DeviceTier Resolve()
    {
        if (Enum.TryParse<DeviceTier>(Environment.GetEnvironmentVariable("BRUTALFORGE_DEVICE_TIER"), true, out var forced))
            return (tier = forced).Value;
        if (Chosen is { } chosen)
            return (tier = chosen).Value;
        var result = Detect();
        // Without a graphics device the GPU is unknown: answer for now, and ask again later.
        if (detected != null)
            tier = result;
        return result;
    }

    private static DeviceTier Detect()
    {
        var gpu = RendererName();
        DeviceTier result;
        if (Mobile)
        {
            var memory = InstalledMemoryGigabytes();
            result = memory is > 0 and <= 3.2 || LowEndGpu(gpu) ? DeviceTier.Low : DeviceTier.Medium;
            if (gpu.Length > 0)
                DebugConsole.Renderer.Info($"Device tier {result}: {gpu}, {memory:0.0} GB memory");
        }
        else
        {
            result = LowEndDesktopGpu(gpu) ? DeviceTier.Low : DeviceTier.High;
            if (gpu.Length > 0)
                DebugConsole.Renderer.Info($"Device tier {result}: {gpu}");
        }
        if (gpu.Length > 0)
            detected = result;
        return result;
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

    /// <summary>
    /// Entry-level desktop and laptop GPUs: NVIDIA GeForce GT (GT 610 to GT 1030), the old GeForce 8000/9000 and 200-400
    /// numbering, and GeForce MX100/MX200; Intel HD and UHD Graphics (not Iris or Arc); AMD Radeon HD and the R5/R7 APUs.
    /// </summary>
    internal static bool LowEndDesktopGpu(string renderer)
        => Regex.IsMatch(renderer, @"GeForce\s+(GT\s*\d|[89]\d{3}\b|[2-4]\d{2}\b|MX\s*[12]\d{2}\b)", RegexOptions.IgnoreCase)
           || Regex.IsMatch(renderer, @"Intel.*\bU?HD\s+Graphics", RegexOptions.IgnoreCase)
           || Regex.IsMatch(renderer, @"Radeon(\(TM\))?\s+(HD\s*\d|R[2-7]\b)", RegexOptions.IgnoreCase);

    // Empty until a graphics device exists. Mobile players without the graphics layer have their context current anyway.
    private static string RendererName()
    {
        if (GraphicsDevice.Current is { } device)
            return device.DeviceName;
        if (!Mobile)
            return "";
        try
        {
            return Gpu.GetString(StringName.Renderer) ?? "";
        }
        catch (Exception error) when (error is NullReferenceException or InvalidOperationException or EntryPointNotFoundException)
        {
            return "";
        }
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
