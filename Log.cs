namespace DeskShardling;

/// <summary>
/// A small text log in %LOCALAPPDATA%\DeskShardling\log.txt for things that can't be seen afterwards
/// otherwise: crashes and the steps of a self-update. Nothing is written in normal running.
/// </summary>
internal static class Log
{
    private const long MaxBytes = 256 * 1024;           // past this, start over with the older half dropped
    private static readonly object Gate = new();

    public static string FilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskShardling", "log.txt");

    /// <summary>Record exceptions nothing caught, before the process goes down.</summary>
    public static void CatchCrashes()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write($"CRASH: {e.ExceptionObject}");
    }

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var lines = File.ReadAllLines(FilePath);
                    File.WriteAllLines(FilePath, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Updater.Current} pid {Environment.ProcessId}] {line}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
