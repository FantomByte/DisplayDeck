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
            id => ui.InvokeAsync(() => SwitchAsync(id, "Stream Deck")).Task.Unwrap(),
            () => ui.InvokeAsync(() => RescueAsync("Stream Deck")).Task.Unwrap(),
            on => ui.InvokeAsync(() => SetSoundFollows(on, "Stream Deck")).Task);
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

        if (firstRun)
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
        if (_api is null) return;
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            active = CurrentProfileId,
            switching = SwitchingToId,
            rescue = _config.RescueProfile?.Id,
            soundFollows = _config.SoundFollowsWindow,
            soundReady = _config.ScreenSounds.Any(s => !string.IsNullOrEmpty(s.DeviceId)),
            profiles = _config.Profiles.Select(p => new { id = p.Id, name = p.Name, hotkey = p.Hotkey }),
        });
        _api.Publish(json);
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

    async Task RestartBridgeIfNeededAsync()
    {
        var m = _config.Mqtt;
        var key = m.Enabled ? $"{m.Host}|{m.Port}|{m.Username}|{m.ProtectedPassword}|{m.DiscoveryPrefix}|{m.EffectiveNodeId}" : null;
        if (key == _bridgeKey) return;
        _bridgeKey = key;
        if (_bridge is not null) { var old = _bridge; _bridge = null; await old.DisposeAsync(); }
        if (key is null || string.IsNullOrWhiteSpace(m.Host)) { BridgeStatusChanged?.Invoke(); return; }

        _bridge = new HomeAssistantBridge(m, () => _config.Profiles);
        var ui = Application.Current.Dispatcher;
        _bridge.ProfileRequested += id => ui.BeginInvoke(() => _ = SwitchAsync(id, "Home Assistant"));
        _bridge.StatusChanged += _ => ui.BeginInvoke(() => BridgeStatusChanged?.Invoke());
        await _bridge.PublishStateAsync(_config.Profiles.FirstOrDefault(p => p.Id == CurrentProfileId));
        _bridge.Start();
        BridgeStatusChanged?.Invoke();
    }

    // ---------- switching ----------

    /// <summary>Sources that mean someone is at the PC, so a "keep this layout?" prompt can be answered.</summary>
    static readonly HashSet<string> LocalSources = new(StringComparer.OrdinalIgnoreCase) { "hotkey", "tray", "settings" };

    bool ShouldConfirm(Profile target, Profile? previous, string source) =>
        !source.StartsWith("rescue", StringComparison.Ordinal) && target.ConfirmLayout && previous?.Id != target.Id && _config.ConfirmMode switch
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

    async Task<bool> RunSwitchAsync(Profile p, Profile? previous)
    {
        _switching = true;
        SwitchingToId = string.IsNullOrEmpty(p.Id) ? null : p.Id;
        Changed?.Invoke();
        bool changing = previous?.Id != p.Id;
        try
        {
            if (changing && previous is not null)
            {
                if (_config.RestoreWindows && !string.IsNullOrEmpty(previous.Id)) WindowLayouts.Save(previous.Id);
                ProgramRunner.OnLeave(previous);
            }
            await DisplayManager.ApplyAsync(p);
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
            _lastSwitchedId = string.IsNullOrEmpty(p.Id) ? null : p.Id;
            if (changing && _config.RestoreWindows && !string.IsNullOrEmpty(p.Id) && WindowLayouts.Has(p.Id)) _ = RestoreWindowsAsync(p.Id);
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

    /// <summary>Windows moves windows around for a few seconds after screens change; put them back after it settles, twice.</summary>
    static async Task RestoreWindowsAsync(string profileId)
    {
        await Task.Delay(1500);
        WindowLayouts.Restore(profileId);
        await Task.Delay(3000);
        WindowLayouts.Restore(profileId);
    }

    // ---------- automatic switching ----------

    void WatchTick()
    {
        try { _sound.Tick(); } catch (Exception ex) { Log.Warn("Sound follows the window: " + ex.Message); }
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
        }
        catch (Exception ex) { Log.Warn("Status for Home Assistant: " + ex.Message); }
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
        catch (Exception ex) { Log.Warn("Poll: " + ex.Message); return; }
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
            var latest = await Updater.GetLatestAsync();
            if (latest is not null && Updater.IsNewer(latest) && (manual || latest.Tag != _config.SkippedVersion))
            {
                AvailableUpdate = latest;
                UpdateStatus = $"Version {latest.Version.ToString(3)} is available.";
                if (!manual && _notifiedVersion != latest.Tag)
                {
                    _notifiedVersion = latest.Tag;
                    Notify("Update available", $"DisplayDeck {latest.Version.ToString(3)} is ready. Click to see what's new and install it.");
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
