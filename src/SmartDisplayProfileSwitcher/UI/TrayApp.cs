using System.Drawing.Drawing2D;
using System.IO.Pipes;
using System.Text.Json;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;
using SmartDisplayProfileSwitcher.Hotkeys;
using SmartDisplayProfileSwitcher.Mqtt;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>The tray icon, hotkeys, Home Assistant bridge and pipe server all live here, on the UI thread.</summary>
public sealed class TrayApp : ApplicationContext
{
    AppConfig _config;
    readonly NotifyIcon _icon;
    readonly HotkeyManager _hotkeys = new();
    readonly System.Windows.Forms.Timer _poll = new();
    readonly SynchronizationContext _ui;
    readonly CancellationTokenSource _cts = new();
    HomeAssistantBridge? _bridge;
    string? _bridgeKey;
    string? _currentId;
    bool _switching;
    SettingsForm? _settings;
    List<string> _hotkeyErrors = new();

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _config = AppConfig.Load();
        _icon = new NotifyIcon { Icon = MakeIcon(), Text = "Smart Display Profile Switcher", Visible = true };
        _icon.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) ShowMenuAtCursor(); };
        _icon.DoubleClick += (_, _) => OpenSettings();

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
            Notify("Smart Display Profile Switcher", "Saved your current layout as a first profile. Arrange your screens and use \"Save current layout\" to add more.");
            OpenSettings();
        }
    }

    // ---------- configuration ----------

    void ApplyConfig()
    {
        _hotkeys.UnregisterAll();
        _hotkeyErrors = new();
        foreach (var p in _config.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Hotkey)))
        {
            var id = p.Id;
            var err = _hotkeys.Register(p.Hotkey!, () => _ = SwitchAsync(id, "hotkey"));
            if (err is not null) { _hotkeyErrors.Add($"{p.Name}: {err}"); Log.Warn("Hotkey " + err); }
        }
        if (_hotkeyErrors.Count > 0) Notify("Some hotkeys could not be registered", string.Join("\n", _hotkeyErrors));

        _poll.Interval = Math.Max(2, _config.PollSeconds) * 1000;
        _ = RestartBridgeIfNeededAsync();
        RefreshCurrent(force: true);
        BuildMenu();
    }

    public void SaveAndApply(AppConfig updated)
    {
        _config = updated;
        _config.Save();
        ApplyConfig();
        _ = _bridge?.AnnounceAsync();
    }

    public AppConfig CloneConfig() =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(_config))!;

    public IReadOnlyList<string> HotkeyErrors => _hotkeyErrors;
    public string BridgeStatus => _config.Mqtt.Enabled ? _bridge?.Status ?? "Starting" : "Off";
    public event Action? BridgeStatusChanged;

    async Task RestartBridgeIfNeededAsync()
    {
        var m = _config.Mqtt;
        var key = m.Enabled ? $"{m.Host}|{m.Port}|{m.Username}|{m.ProtectedPassword}|{m.DiscoveryPrefix}|{m.EffectiveNodeId}" : null;
        if (key == _bridgeKey) return;
        _bridgeKey = key;
        if (_bridge is not null) { var old = _bridge; _bridge = null; await old.DisposeAsync(); }
        if (key is null || string.IsNullOrWhiteSpace(m.Host)) { BridgeStatusChanged?.Invoke(); return; }

        _bridge = new HomeAssistantBridge(m, () => _config.Profiles);
        _bridge.ProfileRequested += id => _ui.Post(_ => _ = SwitchAsync(id, "Home Assistant"), null);
        _bridge.StatusChanged += _ => _ui.Post(_ => BridgeStatusChanged?.Invoke(), null);
        await _bridge.PublishStateAsync(_config.Profiles.FirstOrDefault(p => p.Id == _currentId));
        _bridge.Start();
    }

    // ---------- switching ----------

    public async Task SwitchAsync(string id, string source)
    {
        var p = _config.Find(id);
        if (p is null) { Notify("Unknown profile", id); return; }
        Log.Info($"Switch to '{p.Name}' requested by {source}.");
        _switching = true;
        try { await DisplayManager.ApplyAsync(p); }
        catch (Exception ex)
        {
            Log.Error($"Switch to '{p.Name}' failed: {ex.Message}");
            Notify($"Couldn't switch to {p.Name}", ex.Message, ToolTipIcon.Error);
        }
        finally { _switching = false; }
        RefreshCurrent(force: true);
    }

    void RefreshCurrent(bool force = false)
    {
        if (_switching && !force) return;
        string? id;
        try { id = DisplayManager.MatchCurrent(_config.Profiles)?.Id; }
        catch (Exception ex) { Log.Warn("Poll: " + ex.Message); return; }
        if (!force && id == _currentId) return;
        bool changed = id != _currentId;
        _currentId = id;
        if (changed) BuildMenu();
        var p = _config.Profiles.FirstOrDefault(x => x.Id == id);
        _icon.Text = Truncate("Display: " + (p?.Name ?? "custom layout"), 63);
        _ = _bridge?.PublishStateAsync(p);
    }

    public string? CurrentProfileId => _currentId;

    // ---------- tray menu ----------

    void BuildMenu()
    {
        var menu = new ContextMenuStrip();
        foreach (var p in _config.Profiles)
        {
            var id = p.Id;
            var item = new ToolStripMenuItem(p.Name) { Checked = p.Id == _currentId, ShortcutKeyDisplayString = p.Hotkey };
            item.Click += (_, _) => _ = SwitchAsync(id, "tray");
            menu.Items.Add(item);
        }
        if (_config.Profiles.Count == 0) menu.Items.Add(new ToolStripMenuItem("(no profiles)") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Save current layout as new profile…", null, (_, _) => SaveCurrentAsNew());
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        var startup = new ToolStripMenuItem("Start with Windows") { Checked = Startup.IsEnabled };
        startup.Click += (_, _) => { Startup.Set(!Startup.IsEnabled); BuildMenu(); };
        menu.Items.Add(startup);
        menu.Items.Add("Open config folder", null, (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"\"{AppConfig.Folder}\""));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        var old = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = menu;
        old?.Dispose();
    }

    void ShowMenuAtCursor()
    {
        // NotifyIcon only shows the menu on right-click; reuse its private helper for left-click too.
        var mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        mi?.Invoke(_icon, null);
    }

    public void SaveCurrentAsNew(IWin32Window? owner = null)
    {
        var name = InputDialog.Show(owner, "Save current layout", "Name for the new profile:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var cfg = CloneConfig();
        cfg.Profiles.Add(new Profile { Id = cfg.UniqueId(name), Name = name.Trim(), Layout = DisplayManager.CaptureCurrent() });
        SaveAndApply(cfg);
        _settings?.ReloadFromApp();
    }

    public void OpenSettings()
    {
        if (_settings is { IsDisposed: false }) { _settings.Activate(); return; }
        _settings = new SettingsForm(this);
        _settings.FormClosed += (_, _) => _settings = null;
        _settings.Show();
        _settings.Activate();
    }

    public void Notify(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (!_config.ShowNotifications && icon != ToolTipIcon.Error) return;
        _icon.ShowBalloonTip(4000, title, string.IsNullOrWhiteSpace(text) ? " " : text, icon);
    }

    // ---------- CLI pipe ----------

    async Task PipeServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var r = new StreamReader(server);
                var line = (await r.ReadLineAsync(ct))?.Trim() ?? "";
                if (line == "show") _ui.Post(_ => OpenSettings(), null);
                else if (line.StartsWith("apply ")) { var id = line[6..].Trim(); _ui.Post(_ => _ = SwitchAsync(id, "command line"), null); }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Warn("Pipe: " + ex.Message); await Task.Delay(1000, CancellationToken.None); }
        }
    }

    // ---------- lifetime ----------

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        _poll.Stop();
        _hotkeys.Dispose();
        if (_bridge is not null) { try { _bridge.DisposeAsync().AsTask().Wait(3000); } catch { } }
        _icon.Visible = false;
        _icon.Dispose();
        Log.Info("Exited.");
        base.ExitThreadCore();
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    /// <summary>Draws a simple three-monitor icon so the app ships as a single exe with no resources.</summary>
    static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var frame = new SolidBrush(Color.FromArgb(235, 235, 240));
            using var screen = new SolidBrush(Color.FromArgb(40, 130, 230));
            using var side = new SolidBrush(Color.FromArgb(90, 170, 245));
            g.FillRectangle(frame, 1, 9, 9, 13); g.FillRectangle(side, 2, 10, 7, 11);
            g.FillRectangle(frame, 22, 9, 9, 13); g.FillRectangle(side, 23, 10, 7, 11);
            g.FillRectangle(frame, 8, 5, 16, 19); g.FillRectangle(screen, 9, 6, 14, 17);
            g.FillRectangle(frame, 14, 24, 4, 3); g.FillRectangle(frame, 10, 27, 12, 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
