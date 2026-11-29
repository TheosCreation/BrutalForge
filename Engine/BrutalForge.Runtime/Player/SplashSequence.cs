using Brutal.Numerics;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Player;

/// <summary>Splash Slide.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.SplashSlide.html">Open in Script Reference</seealso>.</remarks>
public sealed record SplashSlide(string Name, string Image, float3 Background, double Seconds, bool Brutal);
/// <summary>Splash Sequence.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.SplashSequence.html">Open in Script Reference</seealso>.</remarks>
public static class SplashSequence
{
    public static bool UseBlackLogo(float3 background)
    {
        static double Linear(float channel) => channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
        var luminance = .2126 * Linear(background.X) + .7152 * Linear(background.Y) + .0722 * Linear(background.Z);
        return (luminance + .05) / .05 >= 1.05 / (luminance + .05);
    }
    public static SplashSlide[] Build(PlayerSettings settings, string root, bool skipBrutal = false)
    {
        settings.Validate(root);
        var duration = Math.Max(settings.BrutalSeconds, settings.Splashes.Select(s => (double)s.Seconds).DefaultIfEmpty(0).Max());
        var custom = settings.Splashes.Select(s => new SplashSlide(s.Name, PlayerSettings.ResolveImage(root, s.Image), s.Background, s.Seconds, false));
        return skipBrutal ? custom.ToArray() :
            [new("BRUTAL", UseBlackLogo(settings.BrutalBackground) ? "Branding/BRUTAL/LOGO_BRUTAL_BLK.png" : "Branding/BRUTAL/LOGO_BRUTAL_WHT.png", settings.BrutalBackground, duration, true), .. custom];
    }
    public static int At(IReadOnlyList<SplashSlide> slides, double seconds)
    {
        if (seconds < 0)
            return 0;
        for (var i = 0; i < slides.Count; i++)
        {
            if (seconds < slides[i].Seconds)
                return i;
            seconds -= slides[i].Seconds;
        }
        return -1;
    }
    public static float2 Fit(int width, int height, float2 available)
    {
        float2 bounds = available * new float2(.65f, .44f);
        var scale = Math.Min(bounds.X / width, bounds.Y / height);
        var result = new float2(width, height) * scale;
        // Other logos cannot occupy more display area than the BRUTAL artwork.
        var brutalScale = Math.Min(bounds.X / 712, bounds.Y / 168);
        var brutalArea = 712 * 168 * brutalScale * brutalScale;
        var area = result.X * result.Y;
        if (area > brutalArea)
            result *= MathF.Sqrt(brutalArea / area);
        return result;
    }
}
