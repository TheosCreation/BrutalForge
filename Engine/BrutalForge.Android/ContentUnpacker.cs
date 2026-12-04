using Android.Content.Res;

namespace BrutalForge.Android;

/// <summary>
/// Unpacks a player's content (the <c>&lt;name&gt;_Data</c> folder) from the APK's <c>Content/</c> assets into app
/// storage, where the engine reads it with ordinary file APIs. <c>Content/files.txt</c> lists every file (lines starting
/// with <c>#</c> are comments); when it matches the copy from the last unpack, nothing is copied.
/// </summary>
internal static class ContentUnpacker
{
    private const string AssetRoot = "Content";
    private const string ListName = "files.txt";

    /// <summary>Returns the unpacked content folder.</summary>
    public static string Unpack(AssetManager assets, string destination)
    {
        string list;
        using (var reader = new StreamReader(assets.Open($"{AssetRoot}/{ListName}")))
            list = reader.ReadToEnd();
        var stamp = Path.Combine(destination, ListName);
        if (File.Exists(stamp) && File.ReadAllText(stamp) == list)
            return destination;
        // A changed list means a new build: start from an empty folder so removed files do not linger.
        if (Directory.Exists(destination))
            Directory.Delete(destination, recursive: true);
        Directory.CreateDirectory(destination);
        var buffer = new byte[1 << 20];
        foreach (var line in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith('#'))
                continue;
            var target = Path.Combine(destination, line.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = assets.Open($"{AssetRoot}/{line}");
            using var output = File.Create(target);
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                output.Write(buffer, 0, read);
        }
        // Written last: an interrupted unpack has no stamp and runs again.
        File.WriteAllText(stamp, list);
        return destination;
    }
}
