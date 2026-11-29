namespace BrutalForge.Editor;

/// <summary>
/// The dotnet executable the editor uses to build game code. It must be the same SDK the IDE builds with:
/// two SDKs writing the same obj/bin folders invalidate each other's incremental state and cold-start
/// separate build servers, which turned a ~2 s Play build into 18 s or more.
/// </summary>
internal static class DotnetHost
{
    private static readonly Lazy<string> path = new(Resolve);
    public static string Path => path.Value;

    private static string Resolve()
    {
        // Set by dotnet build/run and IDE launchers: the host that started this process tree.
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host) && HasSdk(System.IO.Path.GetDirectoryName(host)!))
            return host;
        // First dotnet on PATH: what IDEs and terminals build with by default.
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = System.IO.Path.Combine(directory.Trim('"'), name);
            if (File.Exists(candidate) && HasSdk(directory.Trim('"')))
                return candidate;
        }
        // Otherwise the installation running the editor (…\dotnet\shared\Microsoft.NETCore.App\<version>\ -> …\dotnet\).
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var executable = System.IO.Path.Combine(root, name);
        return File.Exists(executable) && HasSdk(root) ? executable : "dotnet";
    }

    private static bool HasSdk(string root) => Directory.Exists(System.IO.Path.Combine(root, "sdk")) && Directory.EnumerateDirectories(System.IO.Path.Combine(root, "sdk")).Any();
}
