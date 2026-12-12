using System.Globalization;
using System.Text;

namespace SasSelector.Core.Diagnostics;

/// <summary>
/// Tiny append-only diagnostics log. The rack has no other logging, and "the first click after a long
/// idle does nothing" cannot be diagnosed from the outside, so every command attempt, HTTP exchange,
/// confirmation read, retry and poll failure is written to
/// <c>%APPDATA%\SAS-Selector\logs\sas-diag-YYYYMMDD.log</c> with millisecond timestamps.
/// </summary>
/// <remarks>Never throws: logging must not be able to break a click.</remarks>
public static class DiagnosticsLog
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int FilesToKeep = 3;

    private static readonly object Gate = new();

    /// <summary>Set to false to stop writing (tests).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Optional directory override (tests); default is <c>%APPDATA%\SAS-Selector\logs</c>.</summary>
    public static string? DirectoryOverride { get; set; }

    public static void Write(string category, string message)
    {
        if (!Enabled)
            return;

        try
        {
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"{DateTime.Now:HH:mm:ss.fff} [{category,-8}] {message}{Environment.NewLine}");

            lock (Gate)
            {
                AppendCore(line);
            }
        }
        catch
        {
            // Diagnostics must never break the UI.
        }
    }

    public static void WriteException(string category, Exception ex) =>
        Write(category, $"{ex.GetType().Name}: {ex.Message}");

    /// <summary>Returns the log file that is currently being written (for the handoff / support).</summary>
    public static string CurrentPath
    {
        get
        {
            try
            {
                var dir = ResolveDirectory();
                return Path.Combine(dir, FileName());
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    private static string FileName() => $"sas-diag-{DateTime.Now:yyyyMMdd}.log";

    private static string ResolveDirectory()
    {
        var directory = DirectoryOverride;
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SAS-Selector",
                "logs");
        }

        return directory;
    }

    private static void AppendCore(string line)
    {
        var directory = ResolveDirectory();
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, FileName());
        if (File.Exists(path) && new FileInfo(path).Length > MaxFileBytes)
            Roll(path);

        File.AppendAllText(path, line, Encoding.UTF8);
    }

    private static void Roll(string path)
    {
        var oldest = $"{path}.{FilesToKeep}";
        if (File.Exists(oldest))
            File.Delete(oldest);

        for (var i = FilesToKeep - 1; i >= 1; i--)
        {
            var source = $"{path}.{i}";
            if (File.Exists(source))
                File.Move(source, $"{path}.{i + 1}", overwrite: true);
        }

        File.Move(path, $"{path}.1", overwrite: true);
    }
}
