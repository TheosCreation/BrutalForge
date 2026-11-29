namespace BrutalForge.Runtime;

/// <summary>Runtime Content.</summary>
/// <remarks>Full reference: <seealso href="file:///C:/Users/Theo/RiderProjects/HelloBrutal/.build/ScriptReference/BrutalForge.Runtime.RuntimeContent.html">Open in Script Reference</seealso>.</remarks>
public static class RuntimeContent
{
    public static byte[] Read(string relative)
    {
        var path = Path.Combine(EnginePaths.ContentRoot, relative);
        if (File.Exists(path))
            return File.ReadAllBytes(path);
        var assembly = typeof(RuntimeContent).Assembly;
        var suffix = "." + relative.Replace('/', '.').Replace('\\', '.');
        var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.Ordinal));
        using var stream = name == null ? null : assembly.GetManifestResourceStream(name);
        if (stream == null)
            throw new FileNotFoundException("Engine content is missing: " + relative);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
    public static string Text(string relative) => System.Text.Encoding.UTF8.GetString(Read(relative));
}
