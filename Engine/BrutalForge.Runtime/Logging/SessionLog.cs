using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace BrutalForge.Runtime.Logging;

/// <summary>A log file read for a bug report: <see cref="Name"/> is the file name, <see cref="Data"/> its UTF-8 text.</summary>
public sealed record SessionLogFile(string Name, byte[] Data);

/// <summary>
/// Writes everything the player prints (console output, log messages and unhandled exceptions) to
/// <c>session.log</c> in a folder of the game's choosing. Starting a session renames the last one to
/// <c>previous-session.log</c>, so after a crash the next launch still has the crashed session's log; older sessions are
/// discarded. A session that ended normally finishes with a "Session ended" line, so a log without it was cut off by a crash.
/// </summary>
/// <remarks>Call <see cref="Start"/> once at launch, before the log system is initialized, so log output reaches the file.</remarks>
public static class SessionLog
{
    /// <summary>File name of the running session's log.</summary>
    public const string CurrentFileName = "session.log";
    /// <summary>File name of the session before it.</summary>
    public const string PreviousFileName = "previous-session.log";
    private const long MaxChars = 16_000_000;
    private static readonly Lock gate = new();
    private static StreamWriter? file;
    private static long written;

    /// <summary>The running session's log file, or null before <see cref="Start"/> (or when it could not open one).</summary>
    public static string? CurrentPath { get; private set; }
    /// <summary>The previous session's log file, or null before <see cref="Start"/>.</summary>
    public static string? PreviousPath { get; private set; }

    /// <summary>Starts logging to <paramref name="directory"/>. Returns false, and logs only to the console, when the folder
    /// cannot be written. A second call does nothing.</summary>
    public static bool Start(string directory)
    {
        lock (gate)
        {
            if (file != null)
                return true;
            try
            {
                Directory.CreateDirectory(directory);
                var current = Path.Combine(directory, CurrentFileName);
                var previous = Path.Combine(directory, PreviousFileName);
                string path;
                try
                {
                    if (File.Exists(current))
                        File.Move(current, previous, overwrite: true);
                    path = current;
                }
                // Another copy of the game holds session.log: keep its log and write this one beside it.
                catch (IOException) { path = Path.Combine(directory, $"session-{Environment.ProcessId}.log"); }
                file = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
                CurrentPath = path;
                PreviousPath = previous;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"Could not start the session log in {directory}: {exception.Message}");
                return false;
            }
            var entry = Assembly.GetEntryAssembly()?.GetName();
            Append($"Session started {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC (local {DateTime.Now:yyyy-MM-dd HH:mm:ss}){Environment.NewLine}"
                + $"{entry?.Name} {entry?.Version}, {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}{Environment.NewLine}");
        }
        if (PreviousPath is { } previousLog && EndedAbruptly(previousLog, out var previousStart))
        {
            Append($"The previous session did not end normally (a crash, a forced close or power loss): see {PreviousFileName}.{Environment.NewLine}");
            // A native crash (in a driver, a native library or the runtime) runs no managed handler, so the log above stops
            // without a reason. Windows records the crash itself: add those records to the crashed session's log.
            if (OperatingSystem.IsWindows())
                _ = Task.Run(() => AppendWindowsCrashRecords(previousLog, previousStart));
        }
        Console.SetOut(new Tee(Console.Out));
        Console.SetError(new Tee(Console.Error));
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Append($"{Environment.NewLine}UNHANDLED EXCEPTION{(e.IsTerminating ? " (the game closed)" : "")}: {e.ExceptionObject}{Environment.NewLine}");
        TaskScheduler.UnobservedTaskException += (_, e) => Append($"Unobserved task exception: {e.Exception}{Environment.NewLine}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Append($"Session ended {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC{Environment.NewLine}");
        return true;
    }

    /// <summary>Reads the previous and the current session's logs for a bug report, each cut to its last
    /// <paramref name="maxBytesPerLog"/> bytes. Logs that do not exist or cannot be read are left out.</summary>
    public static IReadOnlyList<SessionLogFile> Collect(int maxBytesPerLog)
    {
        lock (gate)
            file?.Flush();
        var logs = new List<SessionLogFile>(2);
        foreach (var path in new[] { PreviousPath, CurrentPath })
        {
            if (path == null)
                continue;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length == 0)
                    continue;
                var start = Math.Max(0, stream.Length - maxBytesPerLog);
                stream.Position = start;
                var data = new byte[stream.Length - start];
                stream.ReadExactly(data);
                if (start > 0)
                {
                    // Start at a whole line, which is also a whole UTF-8 character.
                    var line = Array.IndexOf(data, (byte)'\n') + 1;
                    data = [.. "[earlier lines omitted]\n"u8, .. data.AsSpan(line)];
                }
                logs.Add(new(Path.GetFileName(path), data));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return logs;
    }

    // True when the log exists, is not empty, and has no "Session ended" line in its last part. A log that reached its size
    // limit cannot record its end, so it does not count.
    private static bool EndedAbruptly(string path, out DateTime started)
    {
        started = default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
                return false;
            var head = new byte[Math.Min(stream.Length, 256)];
            stream.ReadExactly(head);
            var first = Encoding.UTF8.GetString(head);
            const string startMarker = "Session started ";
            if (first.StartsWith(startMarker, StringComparison.Ordinal) && first.Length >= startMarker.Length + 19)
                DateTime.TryParseExact(first.AsSpan(startMarker.Length, 19), "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out started);
            var tail = new byte[Math.Min(stream.Length, 4096)];
            stream.Position = stream.Length - tail.Length;
            stream.ReadExactly(tail);
            var end = Encoding.UTF8.GetString(tail);
            return !end.Contains("Session ended ", StringComparison.Ordinal) && !end.Contains("[log limit reached", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    // Reads Windows' own records of this program crashing ("Application Error": the faulting module and exception code;
    // ".NET Runtime": the runtime's fatal error or unhandled exception with its stack) during the crashed session, and
    // appends them to its log, so a bug report sent from this session carries the cause.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AppendWindowsCrashRecords(string previousLog, DateTime started)
    {
        try
        {
            var program = Path.GetFileName(Environment.ProcessPath);
            if (string.IsNullOrEmpty(program))
                return;
            var ended = File.GetLastWriteTimeUtc(previousLog);
            var from = (started == default ? ended.AddDays(-1) : started).AddSeconds(-5);
            var until = ended.AddMinutes(5);
            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "qe", "Application", "/rd:true", "/c:40", "/f:text",
                         $"/q:*[System[(Provider[@Name='Application Error'] or Provider[@Name='.NET Runtime'] or Provider[@Name='Windows Error Reporting']) and TimeCreated[@SystemTime>='{from:yyyy-MM-ddTHH:mm:ss}Z' and @SystemTime<='{until:yyyy-MM-ddTHH:mm:ss}Z']]]" })
                start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start);
            if (process == null)
                return;
            var errorRead = process.StandardError.ReadToEndAsync();
            var outputRead = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(15000))
            {
                process.Kill();
                return;
            }
            var output = outputRead.GetAwaiter().GetResult();
            _ = errorRead.GetAwaiter().GetResult();
            // Text output is one block per event, each starting with "Event[n]"; keep the events about this program.
            var records = output.Split("Event[", StringSplitOptions.RemoveEmptyEntries)
                .Where(record => record.Contains(program, StringComparison.OrdinalIgnoreCase))
                .Select(record => "Event[" + record.TrimEnd())
                .ToArray();
            var text = records.Length > 0
                ? $"{Environment.NewLine}Windows crash records for this session (added by the next launch):{Environment.NewLine}{string.Join(Environment.NewLine, records)}{Environment.NewLine}"
                : $"{Environment.NewLine}This session ended without a \"Session ended\" line and Windows recorded no crash for {program}: the game was probably closed by force (Task Manager, Steam, shutdown).{Environment.NewLine}";
            File.AppendAllText(previousLog, text, new UTF8Encoding(false));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Append($"Could not read the Windows crash records: {exception.Message}{Environment.NewLine}");
        }
    }

    private static void Append(string text)
    {
        lock (gate)
        {
            if (file == null || written > MaxChars)
                return;
            try
            {
                written += text.Length;
                file.Write(written > MaxChars ? $"{text}[log limit reached: later output is not saved]{Environment.NewLine}" : text);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException) { file = null; }
        }
    }

    // Writes to the original console and to the log file.
    private sealed class Tee(TextWriter console) : TextWriter
    {
        public override Encoding Encoding => console.Encoding;
        public override void Write(char value)
        {
            console.Write(value);
            Append(value.ToString());
        }
        public override void Write(string? value)
        {
            console.Write(value);
            if (!string.IsNullOrEmpty(value))
                Append(value);
        }
        public override void Write(char[] buffer, int index, int count)
        {
            console.Write(buffer, index, count);
            Append(new string(buffer, index, count));
        }
        public override void Write(ReadOnlySpan<char> buffer)
        {
            console.Write(buffer);
            Append(new string(buffer));
        }
        public override void WriteLine(string? value)
        {
            console.WriteLine(value);
            Append(value + Environment.NewLine);
        }
        public override void Flush() => console.Flush();
    }
}
