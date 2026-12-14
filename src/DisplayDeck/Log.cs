using DisplayDeck.Config;

namespace DisplayDeck;

/// <summary>Tiny rolling text log next to config.json.</summary>
public static class Log
{
    static readonly object Sync = new();
    public static string FilePath => Path.Combine(AppConfig.Folder, "switcher.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    static readonly Dictionary<string, (string Msg, int Count)> Failing = [];

    /// <summary>
    /// A warning from something that runs every few seconds: written once, and again only if the message changes,
    /// so a lasting problem (such as a locked session) doesn't fill the log. <see cref="Recovered"/> ends it.
    /// </summary>
    public static void WarnRepeating(string key, string msg)
    {
        lock (Failing)
        {
            if (Failing.TryGetValue(key, out var f) && f.Msg == msg) { Failing[key] = (msg, f.Count + 1); return; }
            Failing[key] = (msg, 1);
        }
        Write("WARN", $"{key}: {msg} (not logged again while it keeps failing)");
    }

    /// <summary>Ends a <see cref="WarnRepeating"/> streak, noting how often it failed.</summary>
    public static void Recovered(string key)
    {
        (string Msg, int Count) f;
        lock (Failing) { if (!Failing.Remove(key, out f)) return; }
        Write("INFO", $"{key}: working again after {f.Count} failure{(f.Count == 1 ? "" : "s")}.");
    }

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
