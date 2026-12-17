using System;
using System.IO;
using System.Text;

namespace StealYourVoice;

/// <summary>
/// Small text log in %AppData%\StealYourVoice\log.txt: start/exit, update checks, settings trouble and every crash.
/// Never throws. Past 512 KB the file moves to log.old.txt and a fresh one starts.
/// </summary>
public static class Log
{
    private const long MaxSize = 512 * 1024;
    private static readonly object Gate = new();

    public static string Dir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StealYourVoice");
    public static string FilePath { get; } = Path.Combine(Dir, "log.txt");
    private static string OldPath => Path.Combine(Dir, "log.old.txt");

    public static void Info(string message) => Write("    ", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string where, Exception? ex) =>
        Write("ERR ", ex == null ? where : $"{where}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > MaxSize)
                {
                    try { File.Copy(FilePath, OldPath, true); File.Delete(FilePath); } catch { /* keep writing to the big one */ }
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { /* a log must never take the app down */ }
    }

    /// <summary>Open the log in the default text editor (Notepad). Returns false if there is no log yet or it would not open.</summary>
    public static bool Open()
    {
        try
        {
            if (!File.Exists(FilePath)) Info("журнал открыт, записей пока нет");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FilePath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Error("не удалось открыть журнал", ex);
            return false;
        }
    }
}
