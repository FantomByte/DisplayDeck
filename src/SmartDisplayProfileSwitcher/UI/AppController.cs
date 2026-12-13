using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Microsoft.Win32;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;
using SmartDisplayProfileSwitcher.Hotkeys;
using SmartDisplayProfileSwitcher.Mqtt;
using Wpf.Ui.Appearance;
using Forms = System.Windows.Forms;

namespace SmartDisplayProfileSwitcher.UI;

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
    SettingsWindow? _settings;
    TrayFlyout? _flyout;
    DateTime _flyoutClosedAt;

    public AppConfig Config => _config;
    public string? CurrentProfileId { get; private set; }
    public string? SwitchingToId { get; private set; }
    public IReadOnlyList<string> HotkeyErrors { get; private set; } = [];
    public event Action? Changed;                 // profiles, current profile or settings changed
    public event Action? BridgeStatusChanged;

    AppController()
    {
        ApplicationThemeManager.ApplySystemTheme(true);
        _config = AppConfig.Load();
        _icon = new Forms.NotifyIcon { Icon = TrayIcon.Create(), Text = "Smart Display Profile Switcher", Visible = true };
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

        ApplyConfig();
        _poll.Tick += (_, _) => RefreshCurrent();
        _poll.Start();
        _ = Task.Run(() => PipeServerAsync(_cts.Token));
        Log.Info($"Started. Config: {AppConfig.FilePath}");

        if (firstRun)
        {
            Notify("Smart Display Profile Switcher", "Your current layout was saved as a first profile. Arrange your screens and save more layouts from Settings.");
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

    void ApplyConfig()
    {
        _hotkeys.UnregisterAll();
        var errors = new List<string>();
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
    public void Update(Action<AppConfig> change)
    {
        var cfg = CloneConfig();
        change(cfg);
        _config = cfg;
        _config.Save();
        ApplyConfig();
        _ = _bridge?.AnnounceAsync();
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

    public async Task SwitchAsync(string id, string source)
    {
        var p = _config.Find(id);
        if (p is null) { Notify("Unknown profile", id, Forms.ToolTipIcon.Warning); return; }
        Log.Info($"Switch to '{p.Name}' requested by {source}.");
        _switching = true;
        SwitchingToId = p.Id;
        Changed?.Invoke();
        try { await DisplayManager.ApplyAsync(p); }
        catch (Exception ex)
        {
            Log.Error($"Switch to '{p.Name}' failed: {ex.Message}");
            Notify($"Couldn't switch to {p.Name}", ex.Message, Forms.ToolTipIcon.Error);
        }
        finally { _switching = false; SwitchingToId = null; }
        RefreshCurrent(force: true);
    }

    void RefreshCurrent(bool force = false)
    {
        if (_switching && !force) return;
        string? id;
        try { id = DisplayManager.MatchCurrent(_config.Profiles)?.Id; }
        catch (Exception ex) { Log.Warn("Poll: " + ex.Message); return; }
        if (!force && id == CurrentProfileId) return;
        CurrentProfileId = id;
        var p = _config.Profiles.FirstOrDefault(x => x.Id == id);
        _icon.Text = Truncate("Display: " + (p?.Name ?? "custom layout"), 63);
        _ = _bridge?.PublishStateAsync(p);
        Changed?.Invoke();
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
                else if (line.StartsWith("page ") && Type.GetType($"SmartDisplayProfileSwitcher.UI.Pages.{line[5..].Trim()}Page") is { } pt)
                    _ = ui.BeginInvoke(() => OpenSettings(pt));
                else if (line == "flyout") _ = ui.BeginInvoke(ToggleFlyout);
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
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _hotkeys.Dispose();
        if (_bridge is not null) { try { _bridge.DisposeAsync().AsTask().Wait(3000); } catch { } }
        _icon.Visible = false;
        _icon.Dispose();
        Log.Info("Exited.");
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
