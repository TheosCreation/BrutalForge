using System.Text.Json;

namespace BrutalForge.Editor;

internal static class RecentProjects
{
    private const int Limit = 8;
    private static string HistoryPath => Path.Combine(Path.GetDirectoryName(UserPreferences.FilePath)!, "recent-projects.json");

    internal static string[] Read()
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(File.ReadAllText(HistoryPath)) ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static void Remember(string project)
    {
        var path = HistoryPath;
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var mutex = new Mutex(false, "BrutalForge.RecentProjects");
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromMilliseconds(250)))
                    return;
            }
            catch (AbandonedMutexException) { /* This process now owns the mutex. */ }
            try
            {
                var recent = Read().Prepend(Path.GetFullPath(project))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();
                File.WriteAllText(temporary, JsonSerializer.Serialize(recent));
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
