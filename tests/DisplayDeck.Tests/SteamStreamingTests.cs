using DisplayDeck.Integrations;

namespace DisplayDeck.Tests;

/// <summary>Following Steam's streaming_log.txt: the lines below have the shape Steam writes.</summary>
public sealed class SteamStreamingTests : IDisposable
{
    readonly string _log = Path.Combine(Path.GetTempPath(), $"dd-steam-{Guid.NewGuid():N}.txt");

    public void Dispose() { try { File.Delete(_log); } catch { } }

    void Append(params string[] lines) => File.AppendAllText(_log, string.Concat(lines.Select(l => $"[2026-12-14 20:00:00] {l}\n")));

    const string Start = "Streaming started to steamdeck at 10.0.0.20:27031";
    const string Capture = "Maximum capture: 1280x800 59.94 FPS";
    const string End = "Encoding complete";

    [Fact]
    public void Old_streams_in_the_log_are_ignored_at_start()
    {
        Append(Start, Capture, End);
        var w = new SteamStreamWatcher(_log);
        Assert.Equal((null, false), w.Poll());
        Assert.False(w.Active);
    }

    [Fact]
    public void A_stream_running_when_the_app_starts_is_known_but_not_acted_on()
    {
        Append(Start, Capture);
        var w = new SteamStreamWatcher(_log);
        Assert.Equal((null, false), w.Poll());
        Assert.True(w.Active);
        Append(End);
        Assert.Equal((null, true), w.Poll());
    }

    [Fact]
    public void Start_with_the_device_and_its_screen_then_end()
    {
        File.WriteAllText(_log, "");
        var w = new SteamStreamWatcher(_log);
        w.Poll();
        Append("Something else", Start, "Video encoder: NVENC", Capture);
        var (started, ended) = w.Poll();
        Assert.NotNull(started);
        Assert.Equal("steamdeck", started!.Client);
        Assert.Equal((1280, 800), (started.Width, started.Height));
        Assert.Equal(59.94, started.Fps, 2);
        Assert.False(ended);
        Assert.True(w.Active);

        Append(End);
        Assert.Equal((null, true), w.Poll());
        Assert.False(w.Active);
    }

    [Fact]
    public void A_line_written_in_two_parts_is_read_once_whole()
    {
        File.WriteAllText(_log, "");
        var w = new SteamStreamWatcher(_log);
        w.Poll();
        File.AppendAllText(_log, "[2026-12-14 20:00:00] Streaming started to stea");
        Assert.Equal((null, false), w.Poll());
        File.AppendAllText(_log, "mdeck at 10.0.0.20:27031\n");
        Assert.Equal("steamdeck", w.Poll().started?.Client);
    }

    [Fact]
    public void Started_and_ended_between_two_looks_does_nothing()
    {
        File.WriteAllText(_log, "");
        var w = new SteamStreamWatcher(_log);
        w.Poll();
        Append(Start, Capture, End);
        Assert.Equal((null, false), w.Poll());
        Assert.False(w.Active);
    }

    [Fact]
    public void A_new_log_file_is_read_from_the_start()
    {
        Append("A long line from an earlier session, so the new file is shorter than this one was");
        var w = new SteamStreamWatcher(_log);
        w.Poll();
        File.WriteAllText(_log, "");
        Append(Start);
        Assert.Equal("steamdeck", w.Poll().started?.Client);
    }

    [Fact]
    public void Steam_quitting_ends_the_stream()
    {
        File.WriteAllText(_log, "");
        var w = new SteamStreamWatcher(_log);
        w.Poll();
        Append(Start);
        w.Poll();
        Assert.True(w.ForceEnd());
        Assert.False(w.Active);
        Assert.False(w.ForceEnd());
    }

    [Fact]
    public void No_log_no_streams() => Assert.Equal((null, false), new SteamStreamWatcher(_log + ".missing").Poll());
}
