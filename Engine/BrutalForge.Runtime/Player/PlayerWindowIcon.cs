using Brutal.GlfwApi;
using Brutal.StbApi;
using BrutalForge.Runtime.Projects;

namespace BrutalForge.Runtime.Player;

/// <summary>Player Window Icon.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.Player.PlayerWindowIcon.html">Open in Script Reference</seealso>.</remarks>
public static class PlayerWindowIcon
{
    public static unsafe void Apply(GlfwWindow window, StartupConfiguration configuration)
    {
        var icon = configuration.Settings.Icon;
        if (string.IsNullOrWhiteSpace(icon))
        {
            EngineWindowIcon.Apply(window);
            return;
        }
        var path = PlayerSettings.ResolveImage(configuration.Root, icon);
        if (!File.Exists(path))
            throw new FileNotFoundException("The configured player icon could not be found.", path);
        using var image = Stb.Load(path, 4);
        if (image.IsNull())
            throw new InvalidDataException("The configured player icon could not be decoded: " + path);
        window.SetIcon(1, new GlfwImage { Width = image.Width, Height = image.Height, Pixels = image.Data });
    }
}
