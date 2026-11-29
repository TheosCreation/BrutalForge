using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace BrutalForge.Runtime;

/// <summary>
/// Finds native libraries a packaged player keeps in <see cref="EnginePaths.NativeLibraries"/>
/// (<c>&lt;name&gt;_Data/Plugins/x86_64</c>) instead of beside the executable. Installed when the engine assembly loads.
/// </summary>
public static class NativeLibraryPaths
{
    private static int installed;

#pragma warning disable CA2255 // Must run before any engine or BRUTAL binding touches a native library.
    [ModuleInitializer]
    internal static void Initialize() => Install();
#pragma warning restore CA2255

    public static void Install()
    {
        if (Interlocked.Exchange(ref installed, 1) != 0)
            return;
        var directory = EnginePaths.NativeLibraries;
        if (!Directory.Exists(directory))
            return;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) => Load(directory, name);
    }

    /// <summary>File names a DllImport name may have on this platform (glfw3 → glfw3.dll, libglfw3.so, ...).</summary>
    public static IEnumerable<string> Candidates(string name)
    {
        yield return name;
        var file = Path.GetFileName(name);
        if (OperatingSystem.IsWindows())
            yield return file + ".dll";
        else
        {
            var extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
            yield return file + extension;
            if (!file.StartsWith("lib", StringComparison.Ordinal))
            {
                yield return "lib" + file;
                yield return "lib" + file + extension;
            }
        }
    }

    private static nint Load(string directory, string name)
    {
        foreach (var candidate in Candidates(name))
        {
            var path = Path.Combine(directory, candidate);
            if (!File.Exists(path))
                continue;
            if (NativeLibrary.TryLoad(path, out var handle))
                return handle;
            // Linux resolves a library's own dependencies only by soname from already-loaded libraries or the system
            // paths (not this folder, unless the library carries an $ORIGIN rpath): load its neighbours first, then retry.
            if (!OperatingSystem.IsWindows())
            {
                foreach (var neighbour in Directory.EnumerateFiles(directory).Where(f => f != path && !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                    NativeLibrary.TryLoad(neighbour, out _);
                if (NativeLibrary.TryLoad(path, out handle))
                    return handle;
            }
        }
        return 0;
    }
}
