using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Microsoft.Win32;
using DisplayDeck.Audio;
using DisplayDeck.Config;
using DisplayDeck.Display;
using DisplayDeck.Hotkeys;
using DisplayDeck.Integrations;
using DisplayDeck.Mqtt;
using DisplayDeck.Switching;
using DisplayDeck.Updates;
using Wpf.Ui.Appearance;
using Forms = System.Windows.Forms;

namespace DisplayDeck.UI;

/// <summary>Owns the tray icon, hotkeys, Home Assistant bridge, CLI pipe and the windows. Lives on the UI thread.</summary>
public sealed class AppController
{
    public static AppController? Instance { get; private set; }
    public static void Start() => Instance = new AppController();

    AppConfig _config;
    readonly Forms.NotifyIcon _icon;
    readonly HotkeyManager _hotkeys = new();
    readonly System.Windows.Threading.DispatcherTimer _poll = new();
    readonly CancellationTokenSource _cts = new();
    HomeAssistantBridge? _bridge;
    string? _bridgeKey;
    bool _switching;
    string? _lastSwitchedId;   // preferred when several profiles use the same screens
    readonly System.Windows.Threading.DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(3) };
    HashSet<string>? _triggered;                                   // profiles whose programs were running at the last look
    readonly Dictionary<string, string?> _autoReturnTo = new();    // profile switched to by a program → where to go back
    DateTime? _noScreenSince;
    bool _fallbackTried;
    SettingsWindow? _settings;
    TrayFlyout? _flyout;
    DateTime _flyoutClosedAt;

    public AppConfig Config => _config;
    public string? CurrentProfileId { get; private set; }
    public string? SwitchingToId { get; private set; }
    public IReadOnlyList<string> HotkeyErrors { get; private set; } = [];
    public event Action? Changed;                 // profiles, current profile or settings changed
    public event Action? BridgeStatusChanged;
    public event Action? UpdateStatusChanged;

    readonly System.Windows.Threading.DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    string? _notifiedVersion;
    public ReleaseInfo? AvailableUpdate { get; private set; }
    public string UpdateStatus { get; private set; } = "";
    public bool CheckingForUpdates { get; private set; }

    AppController()
    {
        ApplicationThemeManager.ApplySystemTheme(true);
        _config = AppConfig.Load();
        _icon = new Forms.NotifyIcon { Icon = TrayIcon.Create(), Text = "DisplayDeck", Visible = true };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ToggleFlyout();
            else if (e.Button == Forms.MouseButtons.Right) ShowContextMenu();
        };
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        bool firstRun = _config.Profiles.Count == 0;
        if (firstRun)
        {
            _config.Profiles.Add(new Profile { Id = "current", Name = "Current layout", Layout = DisplayManager.CaptureCurrent() });
            _config.Save();
        }

        if (string.IsNullOrEmpty(_config.ApiToken))
        {
            _config.ApiToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            _config.Save();
        }
        var ui = Application.Current.Dispatcher;
        _api = new Integrations.LocalApi(_config.StreamDeckPort, _config.ApiToken!,
            (cmd, q) => ui.InvokeAsync(() => RunCommandAsync(cmd, k => q[k], "Stream Deck")).Task.Unwrap());
        _api.Start();
        Changed += PublishApiState;

        ApplyConfig();
        _poll.Tick += (_, _) => RefreshCurrent();
        _poll.Start();
        _watch.Tick += (_, _) => WatchTick();
        _watch.Start();
        _ = Task.Run(() => PipeServerAsync(_cts.Token));
        Updater.CleanUp();
        Startup.MigrateOldEntry();
        _icon.BalloonTipClicked += (_, _) => { if (AvailableUpdate is not null) OpenSettings(typeof(Pages.AboutPage)); };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(12);   // first check shortly after start, then twice a day
            if (_config.CheckForUpdates) await CheckForUpdatesAsync(manual: false);
        };
        _updateTimer.Start();
        Log.Info($"Started. Config: {AppConfig.FilePath}");

        if (AppConfig.LoadProblem is { } problem)
        {
            // Shown once the tray is up, so a broken config.json never leaves the app silently half-started.
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
                MessageBox.Show(problem, "DisplayDeck: settings couldn't be read", MessageBoxButton.OK, MessageBoxImage.Warning));
        }
        else if (firstRun)
        {
            Notify("DisplayDeck", "Your current layout was saved as a first profile. Arrange your screens and save more layouts from Settings.");
            OpenSettings();
        }
    }

    void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            ApplicationThemeManager.ApplySystemTheme(true);
            var old = _icon.Icon;
            _icon.Icon = TrayIcon.Create();
            old?.Dispose();
        });
    }

    // ---------- configuration ----------

    readonly Audio.SoundFollower _sound = new();
    Integrations.LocalApi? _api;
    public bool StreamDeckConnectionReady => _api?.Listening == true;

    /// <summary>What the Stream Deck plugin shows: the active profile, one being switched to, and the list of profiles.</summary>
    void PublishApiState()
    {
        // Home Assistant shows the same controls; it only sends what changed.
        if (_bridge is not null && BridgeConnected) _ = _bridge.PublishExtrasAsync();
        if (_api is null) return;
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            active = CurrentProfileId,
            switching = SwitchingToId,
            rescue = _config.RescueProfile?.Id,
            soundFollows = _config.SoundFollowsWindow,
            soundReady = _config.ScreenSounds.Any(s => !string.IsNullOrEmpty(s.DeviceId)),
            profiles = _config.Profiles.Select(p => new { id = p.Id, name = p.Name, hotkey = p.Hotkey }),
            workspaces = _config.Workspaces.Select(w => new { id = w.Id, name = w.Name }),
            tv = TvConfigured ? new { name = _config.Tv!.Name, on = TvIsOn } : null,
            outputs = Outputs.Select(o => new { key = o.Key, id = o.Id, name = o.Name, volume = o.Volume, muted = o.Muted, isDefault = o.IsDefault }),
            apps = Apps.Select(a => new { key = a.Key, id = a.Key, name = a.Name, volume = a.Volume, muted = a.Muted }),
            mics = Mics.Select(m => new { key = m.Key, id = m.Id, name = m.Name, muted = m.Muted, isDefault = m.IsDefault }),
            screens = _screens.Select(s => new
            {
                key = s.Key, name = s.Name, hdrSupported = s.HdrSupported, hdr = s.Hdr, isVirtual = s.Virtual,
                brightness = _brightness.GetValueOrDefault(s.DevicePath),
                input = _inputs.GetValueOrDefault(s.DevicePath),
                inputs = InputsOf(s).Select(c => new { code = c, name = Display.Ddc.InputName(c) }),
            }),
        });
        _api.Publish(json);
    }

    // ---------- commands (Stream Deck, Home Assistant) ----------

    static bool? OnOff(string? v) => v?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "on" or "yes" => true,
        "false" or "0" or "off" or "no" => false,
        _ => null,
    };

    /// <summary>Runs a command from Stream Deck or Home Assistant. Returns false if the command is unknown.</summary>
    public async Task<bool> RunCommandAsync(string command, Func<string, string?> arg, string source)
    {
        switch (command)
        {
            case "switch" when !string.IsNullOrEmpty(arg("id")): await SwitchAsync(arg("id")!, source); return true;
            case "rescue": await RescueAsync(source); return true;
            case "sound-follow": SetSoundFollows(OnOff(arg("on")), source); return true;
            case "workspace" when !string.IsNullOrEmpty(arg("id")): await OpenWorkspaceAsync(arg("id")!, source); return true;
            case "tv": await SetTvAsync(OnOff(arg("on")), source); return true;
            case "volume": ChangeVolume(arg("device"), arg("set"), arg("delta")); return true;
            case "mute": SetMute(arg("device"), OnOff(arg("on"))); return true;
            case "mic-mute": SetMicMute(arg("device"), OnOff(arg("on"))); return true;
            case "hdr": SetHdr(arg("screen"), OnOff(arg("on"))); return true;
            case "brightness": await ChangeBrightnessAsync(arg("screen"), arg("set"), arg("delta")); return true;
            case "input": await SetInputAsync(arg("screen"), arg("input"), arg("back"), source); return true;
            default: return false;
        }
    }

    // ---------- sound outputs ----------

    List<OutputState> _outputs = [];
    string _outputsKey = "";
    public IReadOnlyList<OutputState> Outputs => _outputs;

    List<AppAudioState> _apps = [];
    string _appsKey = "";
    public IReadOnlyList<AppAudioState> Apps => _apps;

    static bool IsApp(string? device) => device?.StartsWith("app:", StringComparison.Ordinal) == true;

    /// <summary>Reads every output's and app's volume again and tells Stream Deck and Home Assistant if anything changed.</summary>
    void RefreshOutputs()
    {
        List<OutputState> now;
        try { now = AudioDevices.GetOutputs(); } catch (Exception ex) { Log.Warn("Sound outputs: " + ex.Message); return; }
        var key = string.Join("|", now.Select(o => $"{o.Id}:{o.Name}:{o.Volume}:{o.Muted}:{o.IsDefault}"));
        List<AppAudioState> apps;
        try { apps = AppAudioSessions.GetApps(); } catch (Exception ex) { Log.Warn("Per-app volume: " + ex.Message); apps = _apps.ToList(); }
        var appsKey = string.Join("|", apps.Select(a => $"{a.Key}:{a.Name}:{a.Volume}:{a.Muted}"));
        List<OutputState> mics;
        try { mics = AudioDevices.GetMics(); } catch (Exception ex) { Log.Warn("Microphones: " + ex.Message); mics = _mics; }
        bool micsChanged = string.Join("|", mics) != string.Join("|", _mics);
        _mics = mics;
        if (key == _outputsKey && appsKey == _appsKey)
        {
            if (micsChanged) PublishApiState();
            return;
        }
        bool listChanged = string.Join("|", now.Select(o => o.Id + o.Name)) != string.Join("|", _outputs.Select(o => o.Id + o.Name));
        _outputs = now; _outputsKey = key;
        _apps = apps; _appsKey = appsKey;
        PublishApiState();
        if (_bridge is not null) { if (listChanged) _ = _bridge.AnnounceAsync(); else _ = _bridge.PublishExtrasAsync(); }
    }

    public void ChangeVolume(string? device, string? set, string? delta)
    {
        if (IsApp(device))
        {
            if (int.TryParse(set, out var vp)) AppAudioSessions.SetVolume(device!, vp);
            else if (int.TryParse(delta, out var dp)) AppAudioSessions.ChangeVolume(device!, dp);
            else { RefreshOutputs(); return; }
            RefreshOutputs();
            return;
        }
        var id = AudioDevices.Resolve(device);
        if (id is null) { Log.Warn($"Volume: no sound output '{device}'."); return; }
        if (int.TryParse(set, out var v)) AudioDevices.SetVolume(id, v);
        else if (int.TryParse(delta, out var d)) AudioDevices.ChangeVolume(id, d);
        RefreshOutputs();
    }

    public void SetMute(string? device, bool? mute)
    {
        if (IsApp(device))
        {
            AppAudioSessions.SetMute(device!, mute);
            RefreshOutputs();
            return;
        }
        var id = AudioDevices.Resolve(device);
        if (id is null) { Log.Warn($"Mute: no sound output '{device}'."); return; }
        AudioDevices.SetMute(id, mute);
        RefreshOutputs();
    }

    // ---------- microphones ----------

    List<OutputState> _mics = [];
    public IReadOnlyList<OutputState> Mics => _mics;

    public void SetMicMute(string? device, bool? mute)
    {
        var id = AudioDevices.ResolveMic(device);
        if (id is null) { Log.Warn($"Mic mute: no microphone '{device}'."); return; }
        var now = AudioDevices.SetMute(id, mute);
        Log.Info($"Microphone {(now == true ? "muted" : now == false ? "on" : "couldn't be changed")}.");
        RefreshOutputs();
    }

    // ---------- screens: HDR and brightness ----------

    /// <summary>A screen that is on, for Stream Deck HDR keys and brightness dials. Key is the hardware ID.</summary>
    public sealed record ScreenState(string Key, string DevicePath, string Name, string? GdiName, bool HdrSupported, bool Hdr, bool Virtual);

    List<ScreenState> _screens = [];
    string _screensKey = "";
    /// <summary>Brightness by device path, read over DDC/CI in the background (it takes ~50 ms a screen); null: the screen doesn't answer.</summary>
    readonly Dictionary<string, int?> _brightness = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _ddc = new(1, 1);
    DateTime _brightnessReadAt;
    /// <summary>The input each screen shows, by device path; null: it doesn't say.</summary>
    readonly Dictionary<string, int?> _inputs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The inputs each monitor lists in its DDC/CI capabilities, by hardware ID; empty: it doesn't list them.</summary>
    readonly Dictionary<string, List<int>> _inputCaps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The inputs to offer for a screen: those it lists, or the common ones if it doesn't. None for screens that don't answer over DDC/CI.</summary>
    IReadOnlyList<int> InputsOf(ScreenState s)
    {
        if (s.Virtual || _brightness.GetValueOrDefault(s.DevicePath) is null && _inputs.GetValueOrDefault(s.DevicePath) is null) return [];
        var list = _inputCaps.GetValueOrDefault(s.Key) is { Count: > 0 } l ? l.ToList() : Ddc.Inputs.Select(i => i.Code).ToList();
        if (_inputs.GetValueOrDefault(s.DevicePath) is { } cur && !list.Contains(cur)) list.Add(cur);
        return list;
    }

    /// <summary>
    /// Switches a screen to another input over DDC/CI. With <paramref name="back"/>, a screen already on <paramref name="input"/>
    /// goes to <paramref name="back"/> instead, so one key flips between two inputs.
    /// </summary>
    public async Task SetInputAsync(string? screen, string? input, string? back, string source)
    {
        var pick = PickScreens(screen, s => !s.Virtual && s.GdiName is not null).ToList();
        if (pick.Count == 0) { Log.Warn($"Input: no screen that is on matches '{screen ?? "all"}'."); return; }
        if (Ddc.ParseInput(input) is not { } code) { Log.Warn($"Input: '{input}' isn't an input."); return; }
        int? backCode = Ddc.ParseInput(back);
        await _ddc.WaitAsync();
        try
        {
            var results = await Task.Run(() => pick.Select(s =>
            {
                int? cur = Ddc.GetInput(s.GdiName!) ?? _inputs.GetValueOrDefault(s.DevicePath);
                int target = backCode is { } b && cur == code ? b : code;
                if (cur == target) return (s, (int?)target, true);
                bool ok = Ddc.Set(s.GdiName!, Ddc.InputSource, (uint)target);
                return (s, ok ? target : cur, ok);
            }).ToList());
            foreach (var (s, now, ok) in results)
            {
                _inputs[s.DevicePath] = now;
                if (ok) Log.Info($"Input {s.Name}: {(now is { } n ? Ddc.InputName(n) : "?")}, requested by {source}.");
                else Log.Warn($"Input {s.Name}: the screen didn't answer. DDC/CI must be on in the monitor's menu.");
            }
            PublishApiState();
        }
        finally { _ddc.Release(); }
    }

    void RefreshScreens()
    {
        List<MonitorInfo> mons;
        try { mons = DisplayManager.GetMonitors(); } catch { return; }
        // Over Remote Desktop the only screen is the remote one; there's nothing to dim or switch to HDR.
        if (System.Windows.Forms.SystemInformation.TerminalServerSession) mons = [];
        var names = ScreenNames(mons);
        var now = mons.Where(m => m.Active).OrderBy(m => m.X)
            .Select(m => new ScreenState(m.HardwareId, m.DevicePath, names[m.DevicePath], m.GdiName, m.HdrSupported, m.HdrEnabled, VirtualDisplay.IsVirtual(m.HardwareId))).ToList();
        var key = string.Join("|", now);
        bool newScreen = now.Any(s => !s.Virtual && !_brightness.ContainsKey(s.DevicePath));
        if (key != _screensKey) { _screens = now; _screensKey = key; PublishApiState(); }
        // Monitors can change brightness from their own buttons; look again now and then.
        if (newScreen || DateTime.UtcNow - _brightnessReadAt > TimeSpan.FromMinutes(1)) _ = ReadBrightnessAsync();
    }

    /// <summary>Names as in your profiles where you renamed a screen, otherwise the monitor's own name.</summary>
    Dictionary<string, string> ScreenNames(List<MonitorInfo> mons)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _config.Profiles.SelectMany(p => p.Layout))
            if (DisplayManager.Resolve(e, mons) is { } m && !string.IsNullOrWhiteSpace(e.Name) && e.Name != m.FriendlyName) names.TryAdd(m.DevicePath, e.Name);
        foreach (var m in mons) names.TryAdd(m.DevicePath, string.IsNullOrWhiteSpace(m.FriendlyName) ? m.HardwareId : m.FriendlyName);
        return names;
    }

    async Task ReadBrightnessAsync()
    {
        if (!await _ddc.WaitAsync(0)) return;
        _brightnessReadAt = DateTime.UtcNow;
        try
        {
            var todo = _screens.Where(s => !s.Virtual && s.GdiName is not null).ToList();
            var needCaps = todo.Where(s => !_inputCaps.ContainsKey(s.Key)).ToList();
            var read = await Task.Run(() => todo.Select(s => (s.DevicePath, Ddc.GetBrightnessPercent(s.GdiName!), Ddc.GetInput(s.GdiName!))).ToList());
            // The inputs a monitor has: once per monitor, as asking takes about a second.
            var caps = await Task.Run(() => needCaps.Select(s => (s.Key, Ddc.ParseInputs(Ddc.GetCapabilities(s.GdiName!)))).ToList());
            bool changed = false;
            foreach (var (key, list) in caps) { _inputCaps[key] = list; changed = true; }
            foreach (var (path, b, input) in read)
            {
                if (!_brightness.TryGetValue(path, out var old) || old != b) { _brightness[path] = b; changed = true; }
                if (_inputs.GetValueOrDefault(path) != input) { _inputs[path] = input; changed = true; }
            }
            if (changed) PublishApiState();
        }
        catch (Exception ex) { Log.Warn("Brightness: " + ex.Message); }
        finally { _ddc.Release(); }
    }

    IEnumerable<ScreenState> PickScreens(string? screen, Func<ScreenState, bool> usable) =>
        string.IsNullOrEmpty(screen) || screen == "all"
            ? _screens.Where(usable)
            : _screens.Where(s => usable(s) && (string.Equals(s.Key, screen, StringComparison.OrdinalIgnoreCase) || string.Equals(s.DevicePath, screen, StringComparison.OrdinalIgnoreCase)));

    /// <summary>HDR on or off for one screen or "all" that support it; null toggles (all: on unless every one is already on).</summary>
    public void SetHdr(string? screen, bool? on)
    {
        RefreshScreens();
        var pick = PickScreens(screen, s => s.HdrSupported).ToList();
        if (pick.Count == 0) { Log.Warn($"HDR: no screen that is on and supports HDR matches '{screen ?? "all"}'."); return; }
        bool want = on ?? !pick.All(s => s.Hdr);
        try { DisplayManager.SetHdrFor(pick.ToDictionary(s => s.DevicePath, _ => want, StringComparer.OrdinalIgnoreCase)); }
        catch (Exception ex) { Log.Warn("HDR: " + ex.Message); }
        RefreshScreens();
    }

    /// <summary>Brightness of one screen or "all", over DDC/CI: set to a percentage or change by a number of percent.</summary>
    public async Task ChangeBrightnessAsync(string? screen, string? set, string? delta)
    {
        var pick = PickScreens(screen, s => !s.Virtual && s.GdiName is not null).ToList();
        if (pick.Count == 0) { Log.Warn($"Brightness: no screen that is on matches '{screen ?? "all"}'."); return; }
        int? to = int.TryParse(set, out var sv) ? sv : null;
        int by = int.TryParse(delta, out var dv) ? dv : 0;
        if (to is null && by == 0) return;
        await _ddc.WaitAsync();
        try
        {
            var known = pick.ToDictionary(s => s.DevicePath, s => _brightness.GetValueOrDefault(s.DevicePath));
            var results = await Task.Run(() => pick.Select(s =>
            {
                int? cur = known[s.DevicePath] ?? Ddc.GetBrightnessPercent(s.GdiName!);
                if (cur is null) return (s.DevicePath, (int?)null);
                int target = Math.Clamp(to ?? cur.Value + by, 0, 100);
                return (s.DevicePath, Ddc.SetBrightnessPercent(s.GdiName!, target) ? target : cur);
            }).ToList());
            foreach (var (path, b) in results) _brightness[path] = b;
            if (results.All(r => r.Item2 is null)) Log.Warn("Brightness: the screen didn't answer. DDC/CI must be on in the monitor's menu.");
            PublishApiState();
        }
        finally { _ddc.Release(); }
    }

    // ---------- TV ----------

    public bool TvConfigured => _config.Tv is { Host.Length: > 0 };

    /// <summary>The TV's inputs from the last time it was asked (empty until the TV has been on).</summary>
    public IReadOnlyList<Integrations.TvPower.TvInput> TvInputs { get; private set; } = [];

    /// <summary>Asks the TV for its inputs and keeps them; returns what's known if the TV is off.</summary>
    public Task<IReadOnlyList<Integrations.TvPower.TvInput>> RefreshTvInputsAsync()
    {
        // Every profile on the Profiles page asks at once: they share one request to the TV.
        if (_config.Tv is not { } tv0 || string.IsNullOrEmpty(tv0.ClientKey)) return Task.FromResult(TvInputs);
        lock (_tvInputsLock)
        {
            var t = _tvInputsTask ??= Fetch();
            if (t.IsCompleted) _tvInputsTask = null;   // finished at once: don't keep it for later calls
            return t;
        }

        async Task<IReadOnlyList<Integrations.TvPower.TvInput>> Fetch()
        {
            try
            {
                if (_config.Tv is not { } tv || string.IsNullOrEmpty(tv.ClientKey)) return TvInputs;
                var list = await Integrations.TvPower.GetLgInputsAsync(tv);
                if (list.Count > 0) TvInputs = list;
                return TvInputs;
            }
            finally { lock (_tvInputsLock) _tvInputsTask = null; }
        }
    }
    readonly object _tvInputsLock = new();
    Task<IReadOnlyList<Integrations.TvPower.TvInput>>? _tvInputsTask;
    /// <summary>Whether the TV answered on the network at the last look; null if unknown.</summary>
    public bool? TvIsOn { get; private set; }
    bool _tvChecking;
    int _tvTick;

    async Task CheckTvAsync()
    {
        if (!TvConfigured || _tvChecking) { if (!TvConfigured) TvIsOn = null; return; }
        _tvChecking = true;
        try { SetTvState(await IsTvOnAsync(_config.Tv!)); }
        finally { _tvChecking = false; }
    }

    void SetTvState(bool? on)
    {
        if (on == TvIsOn) return;
        TvIsOn = on;
        PublishApiState();
        _ = _bridge?.PublishExtrasAsync();
        Changed?.Invoke();
    }

    string? _tvPowerState;

    /// <summary>
    /// Whether the TV shows a picture. A paired LG TV is asked for its power state, since with Quick Start+ it keeps
    /// answering on the network in standby; otherwise answering on the network counts as on.
    /// </summary>
    async Task<bool> IsTvOnAsync(TvSettings tv, int timeoutMs = 1500)
    {
        if (!await Integrations.TvPower.IsReachableAsync(tv.Host, timeoutMs)) { NoteTvPowerState("unreachable"); return false; }
        if (string.IsNullOrEmpty(tv.ClientKey)) return true;
        var state = await Integrations.TvPower.GetLgPowerStateAsync(tv);
        NoteTvPowerState(state ?? "no answer");
        return Integrations.TvPower.IsOnState(state);   // in Quick Start standby the TV takes the connection but doesn't answer
    }

    void NoteTvPowerState(string state)
    {
        if (state == _tvPowerState) return;
        _tvPowerState = state;
        Log.Info($"TV power state: {state}.");
    }

    /// <summary>Turns the TV on (true), off (false) or the other way round (null).</summary>
    public async Task SetTvAsync(bool? on, string source)
    {
        if (!TvConfigured) { Notify("No TV set up", "Set up your TV on the TV page in Settings first.", Forms.ToolTipIcon.Warning); return; }
        if (on is null) { await CheckTvAsync(); on = TvIsOn != true; }
        if (on == true) await TvOnAsync(source, waitForScreen: false);
        else await TvOffAsync(source);
    }

    /// <summary>Wakes the TV. With waitForScreen, waits until its screen is there to switch to (up to about 25 s).</summary>
    public async Task<bool> TvOnAsync(string source, bool waitForScreen)
    {
        var tv = _config.Tv!;
        Log.Info($"TV on requested by {source}.");
        try
        {
            bool wasOn = await IsTvOnAsync(tv, 800);
            if (!wasOn) await WakeTvAsync(tv);
            if (!waitForScreen) { _ = ConfirmTvAsync(true); return true; }
            bool up = wasOn;
            for (int i = 0; i < 20 && !up; i++)
            {
                up = await IsTvOnAsync(tv, 1000);
                if (!up) { await Task.Delay(1000); if (i % 3 == 2) await WakeTvAsync(tv); }
            }
            if (!up) { Notify("TV didn't turn on", $"{tv.Name} didn't answer. Check that \"Turn on via Wi-Fi/LAN\" is on in the TV's settings.", Forms.ToolTipIcon.Warning); return false; }
            SetTvState(true);
            if (!wasOn && !string.IsNullOrEmpty(tv.HardwareId))
            {
                // The TV's screen shows up a few seconds after its network does.
                for (int i = 0; i < 16; i++)
                {
                    if (DisplayManager.GetMonitors().Any(m => string.Equals(m.HardwareId, tv.HardwareId, StringComparison.OrdinalIgnoreCase))) break;
                    await Task.Delay(500);
                }
                await Task.Delay(1500);
            }
            return true;
        }
        catch (Exception ex) { Log.Warn("TV on: " + ex.Message); Notify("Couldn't turn the TV on", ex.Message, Forms.ToolTipIcon.Warning); return false; }
    }

    /// <summary>Wake-on-LAN, plus turning the screen back on if the TV is on with its screen off.</summary>
    static async Task WakeTvAsync(TvSettings tv)
    {
        await Integrations.TvPower.WakeAsync(tv);
        if (!string.IsNullOrEmpty(tv.ClientKey))
            try { await Integrations.TvPower.WakeLgScreenAsync(tv); } catch (Exception ex) { Log.Warn("TV screen on: " + ex.Message); }
    }

    /// <summary>Switches the TV to the profile's input, if the TV is on (a profile set to turn it on has done that already).</summary>
    async Task TvInputAsync(Profile p)
    {
        var tv = _config.Tv!;
        if (string.IsNullOrEmpty(tv.ClientKey)) return;
        var name = p.TvInputName ?? p.TvInput;
        try
        {
            if (p.TvPower != "on" && !await IsTvOnAsync(tv, 800)) { Log.Info($"TV is off; not switching it to {name}."); return; }
            await Integrations.TvPower.SwitchLgInputAsync(tv, p.TvInput!);
            Log.Info($"TV input: {name}.");
        }
        catch (Exception ex)
        {
            Log.Warn($"TV input {name}: {ex.Message}");
            Notify("TV input not changed", $"{tv.Name} didn't switch to {name}: {ex.Message}", Forms.ToolTipIcon.Warning);
        }
    }

    public async Task TvOffAsync(string source)
    {
        var tv = _config.Tv!;
        Log.Info($"TV off requested by {source}.");
        try
        {
            if (string.IsNullOrEmpty(tv.ClientKey)) { Notify("TV not paired", "Pair with your TV on the TV page in Settings so the app can turn it off.", Forms.ToolTipIcon.Warning); return; }
            if (await Integrations.TvPower.TurnOffLgAsync(tv)) Log.Info($"Turned {tv.Name} off.");
            else Log.Info($"{tv.Name} didn't answer, so it's probably off already.");
            _ = ConfirmTvAsync(false);
        }
        catch (Exception ex) { Log.Warn("TV off: " + ex.Message); Notify("Couldn't turn the TV off", ex.Message, Forms.ToolTipIcon.Warning); }
    }

    /// <summary>After a power command, look until the TV's state matches (or give up after ~20 s).</summary>
    async Task ConfirmTvAsync(bool wantOn)
    {
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(2000);
            if (!TvConfigured) return;
            var on = await IsTvOnAsync(_config.Tv!);
            SetTvState(on);
            if (on == wantOn) return;
        }
    }

    // ---------- workspaces ----------

    public async Task OpenWorkspaceAsync(string id, string source)
    {
        var w = _config.FindWorkspace(id);
        if (w is null) { Notify("Unknown workspace", id, Forms.ToolTipIcon.Warning); return; }
        Log.Info($"Workspace '{w.Name}' requested by {source}.");
        int placed = await Workspaces.OpenAsync(w);
        if (placed < w.Apps.Count) Notify($"Workspace {w.Name}", $"Placed {placed} of {w.Apps.Count} programs. See the log for details.", Forms.ToolTipIcon.Warning);
    }

    void ApplyConfig()
    {
        try { _sound.Configure(_config); } catch (Exception ex) { Log.Warn("Sound follows the window: " + ex.Message); }
        _hotkeys.UnregisterAll();
        var errors = new List<string>();
        // The rescue shortcut goes first, so it works even if a profile uses the same keys.
        if (!string.IsNullOrWhiteSpace(_config.RescueHotkey))
        {
            var err = _hotkeys.Register(_config.RescueHotkey, () => _ = RescueAsync("rescue shortcut"));
            if (err is not null) { errors.Add($"Rescue shortcut: {err}"); Log.Warn("Rescue hotkey " + err); }
        }
        foreach (var p in _config.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Hotkey)))
        {
            var id = p.Id;
            var err = _hotkeys.Register(p.Hotkey!, () => _ = SwitchAsync(id, "hotkey"));
            if (err is not null) { errors.Add($"{p.Name}: {err}"); Log.Warn("Hotkey " + err); }
        }
        foreach (var w in _config.Workspaces.Where(w => !string.IsNullOrWhiteSpace(w.Hotkey)))
        {
            var id = w.Id;
            var err = _hotkeys.Register(w.Hotkey!, () => _ = OpenWorkspaceAsync(id, "hotkey"));
            if (err is not null) { errors.Add($"Workspace {w.Name}: {err}"); Log.Warn("Hotkey " + err); }
        }
        HotkeyErrors = errors;
        if (errors.Count > 0) Notify("Some hotkeys couldn't be registered", string.Join("\n", errors), Forms.ToolTipIcon.Warning);

        _poll.Interval = TimeSpan.FromSeconds(Math.Max(2, _config.PollSeconds));
        _ = RestartBridgeIfNeededAsync();
        RefreshCurrent(force: true);
        Changed?.Invoke();
    }

    /// <summary>Saves a modified copy of the config and applies it (hotkeys, MQTT, menus). Pages call this after every change.</summary>
    /// <summary>Turns Sound follows the window on, off, or the other way round (null).</summary>
    public void SetSoundFollows(bool? on, string source)
    {
        bool value = on ?? !_config.SoundFollowsWindow;
        if (value == _config.SoundFollowsWindow) { PublishApiState(); return; }
        Log.Info($"Sound follows the window turned {(value ? "on" : "off")} by {source}.");
        Update(c => c.SoundFollowsWindow = value);
        Changed?.Invoke();
    }

    public void Update(Action<AppConfig> change)
    {
        var cfg = CloneConfig();
        change(cfg);
        _config = cfg;
        _config.Save();
        ApplyConfig();
        _ = _bridge?.AnnounceAsync();
        PublishApiState();
    }

    public AppConfig CloneConfig() => JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(_config))!;

    public string BridgeStatus => _config.Mqtt.Enabled ? _bridge?.Status ?? "Starting…" : "Off";
    public bool BridgeConnected => _bridge?.Status.StartsWith("Connected", StringComparison.Ordinal) == true;

    /// <summary>Removes the Home Assistant entities of every device that isn't connected now; returns how many devices, or null if not connected.</summary>
    public async Task<int?> RemoveGoneDevicesAsync() =>
        _bridge is { } b && BridgeConnected ? await b.RemoveGoneAsync(all: true) : null;

    /// <summary>Turns the sound entities in Home Assistant on or off; when off, the ones already there are removed.</summary>
    public void SetSoundEntities(bool on)
    {
        Update(c => c.Mqtt.SoundEntities = on);   // announces again, with or without them
        if (!on && _bridge is { } b && BridgeConnected) _ = b.RemoveGoneAsync(all: false);   // and ones from earlier runs
    }

    async Task RestartBridgeIfNeededAsync()
    {
        var m = _config.Mqtt;
        var key = m.Enabled ? $"{m.Host}|{m.Port}|{m.Username}|{m.ProtectedPassword}|{m.DiscoveryPrefix}|{m.EffectiveNodeId}" : null;
        if (key == _bridgeKey) return;
        _bridgeKey = key;
        if (_bridge is not null) { var old = _bridge; _bridge = null; await old.DisposeAsync(); }
        if (key is null || string.IsNullOrWhiteSpace(m.Host)) { BridgeStatusChanged?.Invoke(); return; }

        _bridge = new HomeAssistantBridge(m, () => _config.Profiles, () => new HomeAssistantBridge.Extras(
            _config.SoundFollowsWindow, _config.Workspaces, TvConfigured ? _config.Tv!.Name : null, TvIsOn, _outputs, _apps, _mics,
            _screens.Where(s => !s.Virtual).Select(s => new HomeAssistantBridge.ScreenExtra(s.Key, s.Name, s.HdrSupported, s.Hdr, _brightness.GetValueOrDefault(s.DevicePath),
                _inputs.GetValueOrDefault(s.DevicePath), InputsOf(s))).ToList()),
            () => _config.Mqtt.RemoveAfterDays, () => _config.Mqtt.SoundEntities);
        var ui = Application.Current.Dispatcher;
        // Saved without Update(), which would announce everything to Home Assistant again.
        _bridge.LastSeenChanged += seen => ui.BeginInvoke(() => { _config.Mqtt.LastSeen = seen; _config.Save(); });
        _bridge.ProfileRequested += id => ui.BeginInvoke(() => _ = SwitchAsync(id, "Home Assistant"));
        _bridge.CommandRequested += (cmd, args) => ui.BeginInvoke(() => _ = RunCommandAsync(cmd, k => args.GetValueOrDefault(k), "Home Assistant"));
        _bridge.StatusChanged += _ => ui.BeginInvoke(() => BridgeStatusChanged?.Invoke());
        await _bridge.PublishStateAsync(_config.Profiles.FirstOrDefault(p => p.Id == CurrentProfileId));
        _bridge.Start();
        BridgeStatusChanged?.Invoke();
    }

    // ---------- switching ----------

    /// <summary>Sources that mean someone is at the PC, so a "keep this layout?" prompt can be answered.</summary>
    static readonly HashSet<string> LocalSources = new(StringComparer.OrdinalIgnoreCase) { "hotkey", "tray", "settings" };

    bool ShouldConfirm(Profile target, Profile? previous, string source) =>
        !source.StartsWith("rescue", StringComparison.Ordinal) && !source.StartsWith(SteamSource, StringComparison.Ordinal) && target.ConfirmLayout && previous?.Id != target.Id && _config.ConfirmMode switch
        {
            "Always" => true,
            "Local" => LocalSources.Contains(source),
            _ => false,
        };

    public async Task SwitchAsync(string id, string source)
    {
        var p = _config.Find(id);
        if (p is null) { Notify("Unknown profile", id, Forms.ToolTipIcon.Warning); return; }
        if (_switching) { Log.Info($"Ignored switch to '{p.Name}' from {source}: another switch is running."); return; }
        Log.Info($"Switch to '{p.Name}' requested by {source}.");

        var previous = _config.Profiles.FirstOrDefault(x => x.Id == CurrentProfileId);
        bool ask = ShouldConfirm(p, previous, source);
        List<LayoutEntry>? beforeLayout = null; string? beforeAudio = null, beforeMic = null; int? beforeVolume = null;
        if (ask)
        {
            try
            {
                beforeLayout = DisplayManager.CaptureCurrent();
                beforeAudio = AudioDevices.GetDefault()?.Id;
                beforeVolume = beforeAudio is null ? null : AudioDevices.GetVolume(beforeAudio);
                beforeMic = AudioDevices.GetRecordingDevices().FirstOrDefault(d => d.IsDefault)?.Id;
            }
            catch (Exception ex) { Log.Warn("Couldn't capture the layout to revert to: " + ex.Message); ask = false; }
            if (ask) Log.Info($"If not confirmed, reverting to {beforeLayout?.Count} screen(s) and sound output {AudioDevices.GetPlaybackDevices().FirstOrDefault(d => d.Id == beforeAudio)?.Name ?? "unchanged"}.");
        }

        _ = _bridge?.PublishEventAsync("switching", p, previous, source);
        bool ok = await RunSwitchAsync(p, previous);
        RefreshCurrent(force: true);
        _ = _bridge?.PublishEventAsync(ok ? "switched" : "failed", p, previous, source, ok ? null : _lastError);

        if (ok && ask && beforeLayout is { Count: > 0 } && !await KeepLayoutWindow.AskAsync(p.Name, _config.ConfirmSeconds))
        {
            Log.Info($"Layout '{p.Name}' not confirmed; reverting.");
            var back = previous ?? new Profile { Id = "", Name = "previous layout" };
            await RunSwitchAsync(new Profile
            {
                Id = back.Id, Name = back.Name, Layout = beforeLayout,
                AudioDeviceId = beforeAudio ?? back.AudioDeviceId, AudioDeviceName = beforeAudio is null ? back.AudioDeviceName : null,
                Volume = p.Volume is null ? null : beforeVolume,
                MicDeviceId = string.IsNullOrEmpty(p.MicDeviceId) ? null : beforeMic,
                StartCommand = back.StartCommand,
            }, p);
            RefreshCurrent(force: true);
            _ = _bridge?.PublishEventAsync("reverted", back, p, "not confirmed");
        }
    }

    /// <summary>Leave the old profile's programs, apply displays and HDR, set the sound output, start the new profile's programs.</summary>
    string? _lastError;

    /// <param name="screensOnly">Change only screens (and the profile's sound, if any): leave programs, windows and workspaces alone.</param>
    async Task<bool> RunSwitchAsync(Profile p, Profile? previous, bool screensOnly = false)
    {
        _switching = true;
        SwitchingToId = string.IsNullOrEmpty(p.Id) ? null : p.Id;
        Changed?.Invoke();
        bool changing = previous?.Id != p.Id && !screensOnly;
        try
        {
            if (changing && previous is not null)
            {
                if (_config.RestoreWindows && !string.IsNullOrEmpty(previous.Id)) WindowLayouts.Save(previous.Id);
                ProgramRunner.OnLeave(previous);
            }
            if (p.TvPower == "on" && TvConfigured) await TvOnAsync($"profile '{p.Name}'", waitForScreen: true);
            if (!string.IsNullOrEmpty(p.TvInput) && p.TvPower != "off" && TvConfigured) await TvInputAsync(p);
            await DisplayManager.ApplyAsync(p);
            if (p.TvPower == "off" && TvConfigured) _ = TvOffAsync($"profile '{p.Name}'");
            if (!string.IsNullOrEmpty(p.AudioDeviceId))
            {
                var dev = await AudioDevices.SetDefaultWhenAvailableAsync(p.AudioDeviceId, p.AudioDeviceName, TimeSpan.FromSeconds(8));
                if (dev is null) Notify("Sound output not found", $"{p.AudioDeviceName ?? "The selected device"} isn't connected, so the sound output wasn't changed.", Forms.ToolTipIcon.Warning);
                else Log.Info($"Sound output: {dev.Name}");
            }
            if (p.Volume is { } vol)
            {
                var target = AudioDevices.GetDefault();
                if (target is not null && AudioDevices.SetVolume(target.Id, vol)) Log.Info($"Volume of {target.Name}: {vol}%");
            }
            if (!string.IsNullOrEmpty(p.MicDeviceId))
            {
                var mic = await AudioDevices.SetDefaultWhenAvailableAsync(p.MicDeviceId, p.MicDeviceName, TimeSpan.FromSeconds(4), recording: true);
                if (mic is null) Notify("Microphone not found", $"{p.MicDeviceName ?? "The selected microphone"} isn't connected, so the microphone wasn't changed.", Forms.ToolTipIcon.Warning);
                else Log.Info($"Microphone: {mic.Name}");
            }
            if (changing)
            {
                try { ProgramRunner.OnEnter(p); }
                catch (Exception ex) { Notify($"Couldn't start the program for {p.Name}", ex.Message, Forms.ToolTipIcon.Warning); }
            }
            if (!screensOnly) _lastSwitchedId = string.IsNullOrEmpty(p.Id) ? null : p.Id;
            var workspace = changing && !string.IsNullOrEmpty(p.WorkspaceId) ? _config.FindWorkspace(p.WorkspaceId) : null;
            bool restore = changing && _config.RestoreWindows && !string.IsNullOrEmpty(p.Id) && WindowLayouts.Has(p.Id);
            if (restore || workspace is not null) _ = RestoreWindowsAsync(restore ? p.Id : null, workspace);
            _ = RecheckSoundAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Switch to '{p.Name}' failed: {ex.Message}");
            _lastError = ex.Message;
            Notify($"Couldn't switch to {p.Name}", ex.Message, Forms.ToolTipIcon.Error);
            return false;
        }
        finally { _switching = false; SwitchingToId = null; }
    }

    /// <summary>
    /// Gets the screens back no matter what: the rescue profile without a keep-or-revert prompt, and if that
    /// doesn't work (say a monitor is unplugged), every connected screen on.
    /// </summary>
    public async Task RescueAsync(string source)
    {
        Log.Info($"Rescue requested by {source}.");
        KeepLayoutWindow.Answer(true);   // a pending keep-or-revert prompt would otherwise switch back
        for (int i = 0; i < 60 && _switching; i++) await Task.Delay(500);
        var p = _config.RescueProfile;
        if (p is not null && !_switching)
        {
            await SwitchAsync(p.Id, source.StartsWith("rescue") ? source : "rescue " + source);
            if (CurrentProfileId == p.Id) return;
        }
        await Task.Run(DisplayManager.ExtendAll);
        RefreshCurrent(force: true);
        Notify("Rescue", p is null ? "Turned on every screen." : $"Couldn't switch to {p.Name}, so every screen was turned on instead.", Forms.ToolTipIcon.Warning);
    }

    /// <summary>After a switch the TV's sound device may appear a few seconds after its screen; look at the windows again then.</summary>
    async Task RecheckSoundAsync()
    {
        foreach (var delay in new[] { 2000, 6000 }) { await Task.Delay(delay); _sound.CheckAllWindows(); }
    }

    /// <summary>
    /// Windows moves windows around for a few seconds after screens change; put them back after it settles, twice.
    /// Then open the profile's workspace, so its placements win over the remembered ones.
    /// </summary>
    static async Task RestoreWindowsAsync(string? profileId, Workspace? workspace)
    {
        await Task.Delay(1500);
        if (profileId is not null) WindowLayouts.Restore(profileId);
        await Task.Delay(workspace is null ? 3000 : 1000);
        if (workspace is not null) { Log.Info($"Opening workspace '{workspace.Name}' for the profile."); await Workspaces.OpenAsync(workspace); }
        else if (profileId is not null) WindowLayouts.Restore(profileId);
    }

    // ---------- Steam Remote Play ----------

    const string SteamSource = "Steam streaming";
    readonly SteamStreamWatcher _steamWatch = new();
    SteamStreamStart? _steamPendingStart;
    bool _steamPendingEnd;
    /// <summary>Where to go back to when the stream ends: a profile ("profile" mode) or the screens as they were.</summary>
    (string? ProfileId, List<LayoutEntry> Layout)? _steamReturn;

    void CheckSteamStream()
    {
        try
        {
            var (start, ended) = _steamWatch.Poll();
            if (_steamWatch.Active && start is null && !ended)
            {
                var steam = Process.GetProcessesByName("steam");
                if (steam.Length == 0) ended = _steamWatch.ForceEnd();
                foreach (var pr in steam) pr.Dispose();
            }
            if (start is not null) { Log.Info($"Steam is streaming to {start.Client}" + (start.Width > 0 ? $" ({start.Width}x{start.Height}, {start.Fps:0.#} FPS)." : ".")); _steamPendingStart = start; _steamPendingEnd = false; RememberSteamDevice(start.Client); }
            if (ended) { Log.Info("Steam stream ended."); if (_steamPendingStart is not null) _steamPendingStart = null; else _steamPendingEnd = true; }
        }
        catch (Exception ex) { Log.Warn("Steam streaming: " + ex.Message); }

        var s = _config.SteamStream;
        if (s is null || !s.AnyEnabled) { _steamPendingStart = null; _steamPendingEnd = false; _steamReturn = null; return; }
        if (_switching) return;   // act once the running switch is done
        if (_steamPendingStart is { } st) { _steamPendingStart = null; _ = SteamStartAsync(s, st); }
        else if (_steamPendingEnd) { _steamPendingEnd = false; _ = SteamEndAsync(s); }
    }

    async Task SteamStartAsync(StreamSettings settings, SteamStreamStart st)
    {
        var s = settings.For(st.Client);
        if (!s.Enabled) { Log.Info($"Steam streaming: nothing set for {st.Client}."); return; }
        List<LayoutEntry> before;
        try { before = DisplayManager.CaptureCurrent(); }
        catch (Exception ex) { Log.Warn("Steam streaming: couldn't read the screens: " + ex.Message); return; }
        _steamReturn = (s.Mode == "profile" ? CurrentProfileId : null, before);

        if (s.Mode == "profile")
        {
            if (s.ProfileId is null || _config.Find(s.ProfileId) is not { } p) { Notify("Steam streaming", "The profile chosen for Steam streaming no longer exists.", Forms.ToolTipIcon.Warning); return; }
            if (CurrentProfileId != p.Id) await SwitchAsync(p.Id, SteamSource);
            return;
        }

        var monitors = DisplayManager.GetMonitors();
        LayoutEntry entry;
        if (s.Mode == "virtual")
        {
            var v = monitors.FirstOrDefault(m => VirtualDisplay.IsVirtual(m.HardwareId));
            if (v is null) { Notify("Steam streaming", "There's no virtual screen to stream from. Install one in Settings › Virtual display.", Forms.ToolTipIcon.Warning); return; }
            entry = Entry(v);
            if (settings.MatchResolution && st.Width > 0 && st.Height > 0)
            {
                entry.Width = st.Width; entry.Height = st.Height;
                entry.RefreshHz = SnapRefresh(st.Fps);
            }
        }
        else
        {
            var m = monitors.FirstOrDefault(x => string.Equals(x.HardwareId, s.Screen, StringComparison.OrdinalIgnoreCase));
            if (m is null) { Notify("Steam streaming", $"{s.ScreenName ?? s.Screen ?? "The chosen screen"} isn't connected, so the screens weren't changed.", Forms.ToolTipIcon.Warning); return; }
            entry = Entry(m);
            if (!m.Active) { entry.Width = 0; entry.Height = 0; entry.RefreshHz = 0; }   // let Windows pick its usual mode
        }
        var layout = new Profile { Id = "", Name = "Steam streaming", Layout = [entry], ConfirmLayout = false };
        var current = monitors.Where(m => m.Active).ToList();
        if (current.Count == 1 && current[0].DevicePath == entry.DevicePath && (entry.Width == 0 || (current[0].Width == entry.Width && current[0].Height == entry.Height)))
            return;   // already just that screen
        Log.Info($"Switch to {entry.Label} only, requested by {SteamSource}.");
        await RunSwitchAsync(layout, null, screensOnly: true);
        RefreshCurrent(force: true);

        static LayoutEntry Entry(MonitorInfo m) => new()
        {
            HardwareId = m.HardwareId, DevicePath = m.DevicePath, Name = m.FriendlyName, Primary = true,
            Width = m.Active ? m.Width : 0, Height = m.Active ? m.Height : 0, RefreshHz = m.Active ? (int)Math.Round(m.RefreshHz) : 0,
        };
    }

    /// <summary>Lists a device the first time it streams, so it can get its own target in Settings.</summary>
    void RememberSteamDevice(string client)
    {
        if (string.IsNullOrWhiteSpace(client) || _config.SteamStream?.SeenDevices.Contains(client, StringComparer.OrdinalIgnoreCase) == true) return;
        Update(c =>
        {
            c.SteamStream ??= new StreamSettings { Mode = "off" };
            if (!c.SteamStream.SeenDevices.Contains(client, StringComparer.OrdinalIgnoreCase)) c.SteamStream.SeenDevices.Add(client);
        });
    }

    /// <summary>Steam reports 119.88 or 59.94 FPS; virtual screens want a whole refresh rate.</summary>
    static int SnapRefresh(double fps)
    {
        if (fps <= 0) return 0;
        foreach (var hz in new[] { 30, 60, 75, 90, 100, 120, 144, 165, 240 })
            if (Math.Abs(fps - hz) <= 2) return hz;
        return (int)Math.Round(fps);
    }

    async Task SteamEndAsync(StreamSettings s)
    {
        if (_steamReturn is not { } back) return;
        _steamReturn = null;
        if (!s.SwitchBack) return;
        if (back.ProfileId is not null && _config.Find(back.ProfileId) is { } p)
        {
            await SwitchAsync(p.Id, SteamSource + " ended");
            return;
        }
        if (back.Layout.Count == 0) return;
        Log.Info($"Putting {back.Layout.Count} screen(s) back after {SteamSource}.");
        await RunSwitchAsync(new Profile { Id = "", Name = "screens before streaming", Layout = back.Layout, ConfirmLayout = false }, null, screensOnly: true);
        RefreshCurrent(force: true);
    }

    // ---------- automatic switching ----------

    void WatchTick()
    {
        CheckSteamStream();
        try { _sound.Tick(); } catch (Exception ex) { Log.Warn("Sound follows the window: " + ex.Message); }
        if (!_switching) { RefreshOutputs(); RefreshScreens(); }
        if (TvConfigured && ++_tvTick % 2 == 0) _ = CheckTvAsync();   // every ~6 s
        if (_config.FallbackProfileId is not null)
        {
            try { CheckFallback(DisplayManager.GetMonitors()); } catch (Exception ex) { Log.Warn("Fallback check: " + ex.Message); }
        }
        else { _noScreenSince = null; _fallbackTried = false; }
        if (_bridge is not null && BridgeConnected) PublishStatus();
        if (_switching) return;   // look again next time, so a program that starts mid-switch isn't missed

        var watched = _config.Profiles.Where(p => p.AutoSwitchPrograms is { Count: > 0 }).ToList();
        if (watched.Count == 0) { _triggered = null; return; }
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pr in Process.GetProcesses()) { try { running.Add(pr.ProcessName); } catch { } finally { pr.Dispose(); } }
        var now = watched.Where(p => p.AutoSwitchPrograms!.Any(running.Contains)).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = _triggered;
        _triggered = now;
        if (before is null) return;   // first look: programs that were already running don't count as starting

        foreach (var p in watched)
        {
            bool on = now.Contains(p.Id), wasOn = before.Contains(p.Id);
            if (on && !wasOn)
            {
                if (CurrentProfileId == p.Id) continue;
                var prog = p.AutoSwitchPrograms!.First(running.Contains);
                _autoReturnTo[p.Id] = CurrentProfileId;
                _ = SwitchAsync(p.Id, $"{prog} starting");
                return;   // one switch at a time
            }
            if (!on && wasOn && _autoReturnTo.Remove(p.Id, out var back) && p.AutoSwitchBack && back is not null && CurrentProfileId == p.Id)
            {
                _ = SwitchAsync(back, $"programs for '{p.Name}' closing");
                return;
            }
        }
    }

    /// <summary>Screens that are on (named as in your profiles where you renamed them) and the sound output, for Home Assistant.</summary>
    void PublishStatus()
    {
        try
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var mons = DisplayManager.GetMonitors();
            foreach (var e in _config.Profiles.SelectMany(p => p.Layout))
                if (DisplayManager.Resolve(e, mons) is { } m && !string.IsNullOrWhiteSpace(e.Name) && e.Name != m.FriendlyName) names.TryAdd(m.DevicePath, e.Name);
            var screens = mons.Where(m => m.Active).OrderBy(m => m.X)
                .Select(m => names.TryGetValue(m.DevicePath, out var n) ? n : string.IsNullOrWhiteSpace(m.FriendlyName) ? m.HardwareId : m.FriendlyName).ToList();
            _ = _bridge?.PublishStatusAsync(screens, AudioDevices.GetDefault()?.Name);
            Log.Recovered("Status for Home Assistant");
        }
        catch (Exception ex) { Log.WarnRepeating("Status for Home Assistant", ex.Message); }
    }

    void CheckFallback(List<MonitorInfo> monitors)
    {
        var fb = _config.Find(_config.FallbackProfileId!);
        if (fb is null || _switching || monitors.Any(m => m.Active)) { _noScreenSince = null; _fallbackTried = false; return; }
        _noScreenSince ??= DateTime.UtcNow;
        if (_fallbackTried || DateTime.UtcNow - _noScreenSince < TimeSpan.FromSeconds(10)) return;
        _fallbackTried = true;   // once per time without screens, so a failing fallback doesn't loop
        Log.Info($"No screen has been on for 10 seconds; switching to '{fb.Name}'.");
        _ = SwitchAsync(fb.Id, "no screen on");
    }

    void RefreshCurrent(bool force = false)
    {
        if (_switching && !force) return;
        string? id;
        try { id = DisplayManager.MatchCurrent(_config.Profiles.OrderBy(x => x.Id == _lastSwitchedId ? 0 : 1))?.Id; }
        catch (Exception ex) { Log.WarnRepeating("Poll", ex.Message); return; }
        Log.Recovered("Poll");
        if (!force && id == CurrentProfileId) return;
        CurrentProfileId = id;
        var p = _config.Profiles.FirstOrDefault(x => x.Id == id);
        _icon.Text = Truncate("Display: " + (p?.Name ?? "custom layout"), 63);
        _ = _bridge?.PublishStateAsync(p);
        Changed?.Invoke();
    }

    // ---------- updates ----------

    public async Task CheckForUpdatesAsync(bool manual)
    {
        if (CheckingForUpdates) return;
        CheckingForUpdates = true;
        UpdateStatus = "Checking for updates…";
        UpdateStatusChanged?.Invoke();
        try
        {
            var latest = await Updater.GetLatestAsync(_config.PreReleases);
            if (latest is not null && Updater.IsNewer(latest) && (manual || latest.Tag != _config.SkippedVersion))
            {
                AvailableUpdate = latest;
                var label = latest.Tag.TrimStart('v', 'V');
                UpdateStatus = latest.IsPreRelease ? $"Test version {label} is available." : $"Version {label} is available.";
                if (!manual && _notifiedVersion != latest.Tag)
                {
                    _notifiedVersion = latest.Tag;
                    Notify(latest.IsPreRelease ? "Test version available" : "Update available", $"DisplayDeck {label} is ready. Click to see what's new and install it.");
                }
            }
            else
            {
                AvailableUpdate = null;
                UpdateStatus = latest is null ? "No releases are published yet." : $"You're up to date. Checked {DateTime.Now:t}.";
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Update check failed: " + ex.Message);
            UpdateStatus = "Couldn't check for updates: " + ex.Message;
        }
        finally { CheckingForUpdates = false; UpdateStatusChanged?.Invoke(); }
    }

    public void SkipUpdate()
    {
        if (AvailableUpdate is null) return;
        var tag = AvailableUpdate.Tag;
        AvailableUpdate = null;
        UpdateStatus = $"Skipped version {tag.TrimStart('v')}.";
        Update(c => c.SkippedVersion = tag);
        UpdateStatusChanged?.Invoke();
    }

    public async Task InstallUpdateAsync()
    {
        if (AvailableUpdate is null) return;
        try
        {
            await Updater.InstallAsync(AvailableUpdate, new Progress<string>(s => { UpdateStatus = s; UpdateStatusChanged?.Invoke(); }));
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Update failed: " + ex);
            UpdateStatus = "The update couldn't be installed: " + ex.Message;
            UpdateStatusChanged?.Invoke();
            Notify("Update failed", ex.Message + " You can download it from GitHub instead.", Forms.ToolTipIcon.Error);
        }
    }

    // ---------- windows ----------

    public void OpenSettings(Type? page = null, bool promptNewProfile = false)
    {
        CloseFlyout();
        if (_settings is null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        if (page is not null) _settings.Navigate(page);
        if (promptNewProfile) _settings.PromptNewProfile();
    }

    void ToggleFlyout()
    {
        // A click on the tray icon deactivates an open flyout first; don't immediately reopen it.
        if (_flyout is not null) { CloseFlyout(); return; }
        if ((DateTime.UtcNow - _flyoutClosedAt).TotalMilliseconds < 300) return;
        _flyout = new TrayFlyout();
        _flyout.Closed += (_, _) => { _flyout = null; _flyoutClosedAt = DateTime.UtcNow; };
        _flyout.ShowNearTray();
    }

    void CloseFlyout() => _flyout?.Close();

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

    void ShowContextMenu()
    {
        CloseFlyout();
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        foreach (var p in _config.Profiles)
        {
            var id = p.Id;
            var item = new MenuItem { Header = p.Name, InputGestureText = p.Hotkey ?? "", IsChecked = p.Id == CurrentProfileId };
            item.Click += (_, _) => _ = SwitchAsync(id, "tray");
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Save current layout as new profile…", () => OpenSettings(typeof(Pages.ProfilesPage), promptNewProfile: true)));
        menu.Items.Add(Item("Settings", () => OpenSettings()));
        var startup = new MenuItem { Header = "Start with Windows", IsCheckable = true, IsChecked = Startup.IsEnabled };
        startup.Click += (_, _) => { Startup.Set(startup.IsChecked); Changed?.Invoke(); };
        menu.Items.Add(startup);
        var rescue = _config.RescueProfile;
        menu.Items.Add(Item(rescue is null ? "Rescue: turn every screen on" : $"Rescue: back to {rescue.Name}", () => _ = RescueAsync("tray")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Exit", () => Application.Current.Shutdown()));
        menu.Opened += (_, _) =>
        {
            // Give the menu focus so clicking elsewhere closes it.
            if (PresentationSource.FromVisual(menu) is HwndSource src) SetForegroundWindow(src.Handle);
        };
        menu.IsOpen = true;

        static MenuItem Item(string header, Action a) { var m = new MenuItem { Header = header }; m.Click += (_, _) => a(); return m; }
    }

    public void Notify(string title, string text, Forms.ToolTipIcon icon = Forms.ToolTipIcon.Info)
    {
        if (!_config.ShowNotifications && icon != Forms.ToolTipIcon.Error) return;
        _icon.ShowBalloonTip(4000, title, string.IsNullOrWhiteSpace(text) ? " " : text, icon);
    }

    public void NotifyChanged() => Changed?.Invoke();

    // ---------- CLI pipe ----------

    async Task PipeServerAsync(CancellationToken ct)
    {
        var ui = Application.Current.Dispatcher;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var r = new StreamReader(server);
                var line = (await r.ReadLineAsync(ct))?.Trim() ?? "";
                if (line == "show") _ = ui.BeginInvoke(() => OpenSettings());
                else if (line.StartsWith("apply ")) { var id = line[6..].Trim(); _ = ui.BeginInvoke(() => _ = SwitchAsync(id, "command line")); }
                else if (line.StartsWith("page ") && Type.GetType($"DisplayDeck.UI.Pages.{line[5..].Trim()}Page") is { } pt)
                    _ = ui.BeginInvoke(() => OpenSettings(pt));
                else if (line.StartsWith("expand ")) { var id = line[7..].Trim(); _ = ui.BeginInvoke(() => { OpenSettings(typeof(Pages.ProfilesPage)); Pages.ProfilesPage.Current?.Expand(id); }); }
                else if (line == "flyout") _ = ui.BeginInvoke(ToggleFlyout);
                else if (line is "keep-layout" or "revert-layout") { var keep = line == "keep-layout"; _ = ui.BeginInvoke(() => KeepLayoutWindow.Answer(keep)); }
                else if (line == "rescue") _ = ui.BeginInvoke(() => _ = RescueAsync("command line"));
                else if (line == "exit") _ = ui.BeginInvoke(() => Application.Current.Shutdown());
                else if (line.StartsWith("workspace ")) { var id = line[10..].Trim(); _ = ui.BeginInvoke(() => _ = OpenWorkspaceAsync(id, "command line")); }
                else if (line.StartsWith("tv ")) { var v = line[3..].Trim(); _ = ui.BeginInvoke(() => _ = SetTvAsync(OnOff(v), "command line")); }
                else if (line == "install-streamdeck") _ = ui.BeginInvoke(() => Integrations.StreamDeckPlugin.Install(_config));
                else if (line.StartsWith("preview-keep-layout ")) { var name = line[20..].Trim(); _ = ui.BeginInvoke(() => _ = KeepLayoutWindow.AskAsync(name, _config.ConfirmSeconds)); }
                else if (line.StartsWith("apply-local ")) { var id = line[12..].Trim(); _ = ui.BeginInvoke(() => _ = SwitchAsync(id, "tray")); }
                else if (line.StartsWith("export ")) { var path = line[7..].Trim(); _ = ui.BeginInvoke(() => ProfileTransfer.Export(path, _config.Profiles)); }
                else if (line.StartsWith("import-copies ")) { var path = line[14..].Trim(); _ = ui.BeginInvoke(() => { var r = default(ProfileTransfer.Result); Update(c => r = ProfileTransfer.Merge(c, ProfileTransfer.Read(path), replace: false)); Log.Info($"Imported: {r!.Added} added, {r.Replaced} replaced, {r.HotkeysDropped} hotkeys dropped."); }); }
                else if (line == "new-profile") _ = ui.BeginInvoke(() => OpenSettings(typeof(Pages.ProfilesPage), promptNewProfile: true));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Warn("Pipe: " + ex.Message); await Task.Delay(1000, CancellationToken.None); }
        }
    }

    // ---------- lifetime ----------

    public void Shutdown()
    {
        _cts.Cancel();
        _poll.Stop();
        _watch.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _hotkeys.Dispose();
        try { _sound.Dispose(); } catch { }
        _api?.Dispose();
        if (_bridge is not null) { try { _bridge.DisposeAsync().AsTask().Wait(3000); } catch { } }
        _icon.Visible = false;
        _icon.Dispose();
        Log.Info("Exited.");
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
