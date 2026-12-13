namespace BrutalForge.Runtime;
/// <summary>Engine Paths.</summary>
/// <remarks>Full reference: <seealso href="https://deviousdevs.co.nz/brutalforge/reference/BrutalForge.Runtime.EnginePaths.html">Open in Script Reference</seealso>.</remarks>
public static class EnginePaths
{
    /// <summary>Suffix of a packaged player's content folder: <c>&lt;executable name&gt;_Data</c> beside the executable.</summary>
    public const string DataFolderSuffix = "_Data";
    /// <summary>
    /// Where a player's content (game.project.json, Assets, Shaders, Plugins, ThirdParty) is: the <c>&lt;name&gt;_Data</c>
    /// folder beside a packaged executable, else the executable's own folder (development builds, older packages).
    /// </summary>
    public static string ContentRoot => contentRoot ??= FindContentRoot();
    private static string? contentRoot;
    /// <summary>
    /// Sets <see cref="ContentRoot"/> for hosts whose content is not beside the executable (an Android app unpacks its
    /// <c>&lt;name&gt;_Data</c> folder into app storage). Call it before anything reads a content path.
    /// </summary>
    public static void UseContentRoot(string path)
    {
        contentRoot = Path.GetFullPath(path);
        shaders = null;
    }
    /// <summary>Native libraries of a packaged player: <c>&lt;name&gt;_Data/Plugins/&lt;architecture&gt;</c>.</summary>
    public static string NativeLibraries => Path.Combine(ContentRoot, "Plugins", NativeArchitectureFolder(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture));
    public static string NativeArchitectureFolder(System.Runtime.InteropServices.Architecture architecture) =>
        architecture == System.Runtime.InteropServices.Architecture.X64 ? "x86_64" : architecture.ToString().ToLowerInvariant();
    public static string Shaders
    {
        get => shaders ??= FindShaders();
        set => shaders = value;
    }
    private static string? shaders;
    /// <summary>
    /// Where runtime caches for a project go: <c>&lt;project&gt;/.cache</c> in development, the user's local app data
    /// for an installed player (its install folder stays as shipped).
    /// </summary>
    public static string CacheDirectory(string projectRoot)
    {
        var root = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var install = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!ContentRoot.Equals(AppContext.BaseDirectory, StringComparison.Ordinal)
            && (root + Path.DirectorySeparatorChar).StartsWith(install + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return installedCache.Value;
        return Path.Combine(root, ".cache");
    }
    private static readonly Lazy<string> installedCache = new(() =>
    {
        var name = Path.GetFileName(ContentRoot)[..^DataFolderSuffix.Length];
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), name, "Cache");
        // Older players wrote caches into the install folder.
        foreach (var legacy in new[] { Path.Combine(AppContext.BaseDirectory, ".cache"), Path.Combine(ContentRoot, ".cache") })
            try
            {
                if (Directory.Exists(legacy))
                    Directory.Delete(legacy, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return cache;
    });
    private static string FindContentRoot()
    {
        var baseDirectory = AppContext.BaseDirectory;
        foreach (var name in new[] { Path.GetFileNameWithoutExtension(Environment.ProcessPath), System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name })
            if (!string.IsNullOrEmpty(name) && Path.Combine(baseDirectory, name + DataFolderSuffix) is var named && Directory.Exists(named))
                return named;
        // A renamed executable: the one data folder holding a project.
        try
        {
            var folders = Directory.GetDirectories(baseDirectory, "*" + DataFolderSuffix).Where(d => File.Exists(Path.Combine(d, "game.project.json"))).ToArray();
            if (folders.Length == 1)
                return folders[0];
        }
        // ArgumentException: hosts such as Android may report an empty or unusual base directory.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        return baseDirectory;
    }
    private static string FindShaders()
    {
        var packaged = Path.Combine(ContentRoot, "Shaders");
        if (Directory.Exists(packaged))
            return packaged;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var path = Path.Combine(d.FullName, "Engine", "BrutalForge.Runtime", "Shaders");
            if (Directory.Exists(path))
                return path;
        }
        throw new DirectoryNotFoundException("Engine shaders are missing.");
    }
}
