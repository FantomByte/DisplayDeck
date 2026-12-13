using SmartDisplayProfileSwitcher.Config;

namespace SmartDisplayProfileSwitcher;

/// <summary>Tiny rolling text log next to config.json.</summary>
public static class Log
{
    static readonly object Sync = new();
    public static string FilePath => Path.Combine(AppConfig.Folder, "switcher.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    static void Write(string level, string msg)
    {
        try
        {
            lock (Sync)
            {
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level,-5} {msg}{Environment.NewLine}");
            }
        }
        catch { /* logging must never take the app down */ }
    }
}
