using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DisplayDeck.Integrations;

/// <summary>A Steam Remote Play stream that started, with the device's screen size when Steam logged it.</summary>
public sealed record SteamStreamStart(string Client, int Width, int Height, double Fps);

/// <summary>
/// Notices Steam Remote Play streams from this PC by following Steam's logs\streaming_log.txt, which Steam writes
/// as it goes: "Streaming started to &lt;device&gt; at …" and "Maximum capture: WxH N FPS" when a stream starts, and
/// "Encoding complete", "SessionStats" or "Restoring default audio device" when it ends.
/// </summary>
public sealed class SteamStreamWatcher
{
    static readonly Regex Started = new(@"Streaming started to (.+?) at \S+", RegexOptions.Compiled);
    static readonly Regex Capture = new(@"Maximum capture: (\d+)x(\d+) ([\d.]+) FPS", RegexOptions.Compiled);
    static readonly Regex Ended = new(@"Encoding complete|""SessionStats""|Restoring default audio device", RegexOptions.Compiled);

    string? _path;
    long _pos = -1;

    /// <param name="logPath">Log to follow; null finds Steam's own.</param>
    public SteamStreamWatcher(string? logPath = null) => _path = logPath;
    string _partial = "";

    /// <summary>A stream is running now, as far as the log says.</summary>
    public bool Active { get; private set; }

    static string? LogPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string sp && sp.Length > 0)
                return Path.Combine(sp.Replace('/', '\\'), "logs", "streaming_log.txt");
        }
        catch { }
        return null;
    }

    /// <summary>Reads what Steam added since the last call. Returns a stream that started, and whether one ended (in that order).</summary>
    public (SteamStreamStart? started, bool ended) Poll()
    {
        _path ??= LogPath();
        if (_path is null || !File.Exists(_path)) return (null, false);
        string text;
        try
        {
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (_pos < 0)
            {
                // First look: don't act on old streams, but know whether one is running now.
                Active = RunningAtEndOf(fs);
                _pos = fs.Length;
                return (null, false);
            }
            if (fs.Length < _pos) { _pos = 0; _partial = ""; }    // Steam started a new log file
            if (fs.Length == _pos) return (null, false);
            fs.Seek(_pos, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8, false, 4096, leaveOpen: true);
            text = sr.ReadToEnd();
            _pos = fs.Length;
        }
        catch (IOException) { return (null, false); }

        text = _partial + text;
        int cut = text.LastIndexOf('\n');
        _partial = cut < 0 ? text : text[(cut + 1)..];
        if (cut < 0) return (null, false);

        SteamStreamStart? start = null;
        bool ended = false;
        foreach (var line in text[..cut].Split('\n'))
        {
            if (Started.Match(line) is { Success: true } s)
            {
                if (ended && start is null) ended = false;   // ended and started again in the same breath: treat as still streaming
                start = new SteamStreamStart(s.Groups[1].Value.Trim(), 0, 0, 0);
                Active = true;
            }
            else if (Active && start is not null && start.Width == 0 && Capture.Match(line) is { Success: true } c)
            {
                start = start with
                {
                    Width = int.Parse(c.Groups[1].Value), Height = int.Parse(c.Groups[2].Value),
                    Fps = double.Parse(c.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture),
                };
            }
            else if (Active && Ended.IsMatch(line))
            {
                Active = false;
                if (start is not null) start = null;   // started and ended within one look: nothing to do
                else ended = true;
            }
        }
        return (start, ended);
    }

    /// <summary>Steam quit while streaming: the log won't say the stream ended.</summary>
    public bool ForceEnd()
    {
        if (!Active) return false;
        Active = false;
        return true;
    }

    static bool RunningAtEndOf(FileStream fs)
    {
        // The last ~64 KB is plenty to find the latest start and anything after it.
        long from = Math.Max(0, fs.Length - 65536);
        fs.Seek(from, SeekOrigin.Begin);
        using var sr = new StreamReader(fs, Encoding.UTF8, false, 4096, leaveOpen: true);
        bool active = false;
        foreach (var line in sr.ReadToEnd().Split('\n'))
        {
            if (Started.IsMatch(line)) active = true;
            else if (active && Ended.IsMatch(line)) active = false;
        }
        return active;
    }
}
