using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>Settings window. Edits a copy of the config; Save hands it back to the tray app.</summary>
public sealed class SettingsForm : Form
{
    readonly TrayApp _app;
    AppConfig _cfg;

    readonly ListView _profiles = new() { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill };
    readonly TextBox _details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 9) };
    readonly CheckBox _mqttEnabled = new() { Text = "Connect to Home Assistant over MQTT", AutoSize = true };
    readonly TextBox _host = new(), _user = new(), _pass = new() { UseSystemPasswordChar = true }, _node = new(), _prefix = new();
    readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535 };
    readonly Label _mqttStatus = new() { AutoSize = true };
    readonly CheckBox _startup = new() { Text = "Start with Windows", AutoSize = true };
    readonly CheckBox _notify = new() { Text = "Show notifications", AutoSize = true };
    readonly NumericUpDown _poll = new() { Minimum = 2, Maximum = 300, Width = 60 };
    readonly ListView _monitors = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    bool _passwordTouched;

    public SettingsForm(TrayApp app)
    {
        _app = app;
        _cfg = app.CloneConfig();
        Text = "Smart Display Profile Switcher";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 520);
        MinimumSize = new Size(640, 440);
        Font = SystemFonts.MessageBoxFont;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildProfilesTab());
        tabs.TabPages.Add(BuildMqttTab());
        tabs.TabPages.Add(BuildGeneralTab());

        var save = new Button { Text = "Save", Width = 90 };
        var close = new Button { Text = "Close", Width = 90, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => Save();
        close.Click += (_, _) => Close();
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(8) };
        bottom.Controls.AddRange([close, save]);
        CancelButton = close;

        Controls.Add(tabs);
        Controls.Add(bottom);
        _app.BridgeStatusChanged += OnBridgeStatus;
        FormClosed += (_, _) => _app.BridgeStatusChanged -= OnBridgeStatus;
        LoadValues();
    }

    void OnBridgeStatus() { if (!IsDisposed) BeginInvoke(() => _mqttStatus.Text = "Status: " + _app.BridgeStatus); }

    public void ReloadFromApp() { _cfg = _app.CloneConfig(); LoadValues(); }

    // ---------- tabs ----------

    TabPage BuildProfilesTab()
    {
        var page = new TabPage("Profiles") { Padding = new Padding(8) };
        _profiles.Columns.Add("Name", 220);
        _profiles.Columns.Add("Hotkey", 140);
        _profiles.Columns.Add("Monitors", -2);
        _profiles.SelectedIndexChanged += (_, _) => ShowDetails();
        _profiles.DoubleClick += (_, _) => Rename();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, Width = 190, WrapContents = false };
        Button B(string text, Action a) { var b = new Button { Text = text, Width = 180, Height = 30 }; b.Click += (_, _) => a(); buttons.Controls.Add(b); return b; }
        B("Save current layout as new…", NewFromCurrent);
        B("Update from current layout", UpdateFromCurrent);
        B("Rename…", Rename);
        B("Set hotkey…", SetHotkey);
        B("Move up", () => MoveSelected(-1));
        B("Move down", () => MoveSelected(1));
        B("Delete", Delete);
        B("Switch to it now", () => { if (Selected is { } p) _ = _app.SwitchAsync(p.Id, "settings"); });
        buttons.Controls.Add(new Label
        {
            Width = 180, Height = 120, ForeColor = SystemColors.GrayText,
            Text = "Tip: arrange your screens in Windows Settings › Display first, then save that layout as a profile. Profile changes take effect when you click Save.",
        });

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 230 };
        split.Panel1.Controls.Add(_profiles);
        split.Panel2.Controls.Add(_details);
        page.Controls.Add(split);
        page.Controls.Add(buttons);
        return page;
    }

    TabPage BuildMqttTab()
    {
        var page = new TabPage("Home Assistant") { Padding = new Padding(12) };
        var t = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Row(string label, Control c) { c.Width = 320; t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }); t.Controls.Add(c); }
        t.Controls.Add(_mqttEnabled); t.SetColumnSpan(_mqttEnabled, 2);
        Row("Broker host", _host);
        Row("Port", _port);
        Row("Username", _user);
        Row("Password", _pass);
        Row("Node ID", _node);
        Row("Discovery prefix", _prefix);
        t.Controls.Add(_mqttStatus); t.SetColumnSpan(_mqttStatus, 2);
        _pass.TextChanged += (_, _) => _passwordTouched = true;

        var help = new Label
        {
            Dock = DockStyle.Bottom, Height = 110, ForeColor = SystemColors.GrayText,
            Text = "Uses MQTT discovery, so the PC shows up in Home Assistant as \"<PC name> Displays\" with a Display profile dropdown " +
                   "and one button per profile. With the Mosquitto broker app, a Home Assistant user works as the MQTT login.\n\n" +
                   "The password is encrypted for your Windows account; on another PC or account you'll need to enter it again. " +
                   "Node ID defaults to the computer name.",
        };
        page.Controls.Add(help);
        page.Controls.Add(t);
        return page;
    }

    TabPage BuildGeneralTab()
    {
        var page = new TabPage("General") { Padding = new Padding(12) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        top.Controls.Add(_startup);
        top.Controls.Add(_notify);
        var pollRow = new FlowLayoutPanel { AutoSize = true };
        pollRow.Controls.Add(new Label { Text = "Check the current layout every", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
        pollRow.Controls.Add(_poll);
        pollRow.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
        top.Controls.Add(pollRow);
        top.Controls.Add(new Label { Text = $"Config file: {AppConfig.FilePath}", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 0, 4) });
        top.Controls.Add(new Label { Text = "Connected monitors:", AutoSize = true, Margin = new Padding(0, 8, 0, 4) });

        _monitors.Columns.Add("Monitor", 200);
        _monitors.Columns.Add("ID", 90);
        _monitors.Columns.Add("State", 340);
        var refresh = new Button { Text = "Refresh", Dock = DockStyle.Bottom, Height = 30 };
        refresh.Click += (_, _) => LoadMonitors();
        page.Controls.Add(_monitors);
        page.Controls.Add(refresh);
        page.Controls.Add(top);
        return page;
    }

    // ---------- values ----------

    void LoadValues()
    {
        LoadProfiles();
        var m = _cfg.Mqtt;
        _mqttEnabled.Checked = m.Enabled;
        _host.Text = m.Host; _port.Value = m.Port; _user.Text = m.Username;
        _pass.Text = ""; _pass.PlaceholderText = string.IsNullOrEmpty(m.ProtectedPassword) ? "" : "(saved — type to change)";
        _passwordTouched = false;
        _node.Text = m.NodeId; _node.PlaceholderText = Environment.MachineName.ToLowerInvariant();
        _prefix.Text = m.DiscoveryPrefix;
        _mqttStatus.Text = "Status: " + _app.BridgeStatus;
        _startup.Checked = Startup.IsEnabled;
        _notify.Checked = _cfg.ShowNotifications;
        _poll.Value = Math.Clamp(_cfg.PollSeconds, 2, 300);
        LoadMonitors();
    }

    void LoadProfiles(string? selectId = null)
    {
        selectId ??= Selected?.Id;
        _profiles.BeginUpdate();
        _profiles.Items.Clear();
        foreach (var p in _cfg.Profiles)
        {
            var item = new ListViewItem(p.Id == _app.CurrentProfileId ? p.Name + "  (current)" : p.Name) { Tag = p };
            item.SubItems.Add(p.Hotkey ?? "");
            item.SubItems.Add(string.Join(", ", p.Layout.Select(l => string.IsNullOrWhiteSpace(l.Name) ? l.HardwareId : l.Name)));
            _profiles.Items.Add(item);
            if (p.Id == selectId) item.Selected = true;
        }
        _profiles.EndUpdate();
        if (_profiles.SelectedItems.Count == 0 && _profiles.Items.Count > 0) _profiles.Items[0].Selected = true;
        ShowDetails();
    }

    void LoadMonitors()
    {
        _monitors.Items.Clear();
        try
        {
            foreach (var m in DisplayManager.GetMonitors())
            {
                var it = new ListViewItem(string.IsNullOrWhiteSpace(m.FriendlyName) ? "(unnamed)" : m.FriendlyName);
                it.SubItems.Add(m.HardwareId);
                it.SubItems.Add(m.Active ? $"On · {m.Width}×{m.Height} @ {m.RefreshHz} Hz · at {m.X},{m.Y}{(m.X == 0 && m.Y == 0 ? " · primary" : "")}" : "Off");
                _monitors.Items.Add(it);
            }
        }
        catch (Exception ex) { _monitors.Items.Add(new ListViewItem("Error: " + ex.Message)); }
    }

    Profile? Selected => _profiles.SelectedItems.Count > 0 ? (Profile)_profiles.SelectedItems[0].Tag! : null;

    void ShowDetails()
    {
        var p = Selected;
        if (p is null) { _details.Text = ""; return; }
        var lines = new List<string> { $"{p.Name}   (id: {p.Id})", "" };
        foreach (var l in p.Layout)
            lines.Add($"{(l.Primary ? "* " : "  ")}{l.Label,-28} {l.Width}x{l.Height} @ {l.RefreshHz} Hz   at {l.X},{l.Y}");
        lines.Add(""); lines.Add("* = primary");
        _details.Text = string.Join(Environment.NewLine, lines);
    }

    // ---------- profile actions ----------

    void NewFromCurrent()
    {
        var name = InputDialog.Show(this, "Save current layout", "Name for the new profile:", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        var p = new Profile { Id = _cfg.UniqueId(name), Name = name, Layout = DisplayManager.CaptureCurrent() };
        _cfg.Profiles.Add(p);
        LoadProfiles(p.Id);
    }

    void UpdateFromCurrent()
    {
        if (Selected is not { } p) return;
        if (MessageBox.Show(this, $"Replace the layout of \"{p.Name}\" with the screens as they are right now?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        p.Layout = DisplayManager.CaptureCurrent();
        LoadProfiles(p.Id);
    }

    void Rename()
    {
        if (Selected is not { } p) return;
        var name = InputDialog.Show(this, "Rename profile", "Name:", p.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        p.Name = name;   // Id stays the same so Home Assistant entity IDs don't change
        LoadProfiles(p.Id);
    }

    void SetHotkey()
    {
        if (Selected is not { } p) return;
        using var d = new HotkeyDialog(p.Hotkey);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var clash = _cfg.Profiles.FirstOrDefault(x => x != p && d.Hotkey is not null && string.Equals(x.Hotkey, d.Hotkey, StringComparison.OrdinalIgnoreCase));
        if (clash is not null) { MessageBox.Show(this, $"{d.Hotkey} is already used by \"{clash.Name}\".", Text); return; }
        p.Hotkey = d.Hotkey;
        LoadProfiles(p.Id);
    }

    void MoveSelected(int delta)
    {
        if (Selected is not { } p) return;
        int i = _cfg.Profiles.IndexOf(p), j = i + delta;
        if (j < 0 || j >= _cfg.Profiles.Count) return;
        (_cfg.Profiles[i], _cfg.Profiles[j]) = (_cfg.Profiles[j], _cfg.Profiles[i]);
        LoadProfiles(p.Id);
    }

    void Delete()
    {
        if (Selected is not { } p) return;
        if (MessageBox.Show(this, $"Delete \"{p.Name}\"?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _cfg.Profiles.Remove(p);
        LoadProfiles();
    }

    void Save()
    {
        var m = _cfg.Mqtt;
        m.Enabled = _mqttEnabled.Checked;
        m.Host = _host.Text.Trim(); m.Port = (int)_port.Value; m.Username = _user.Text.Trim();
        if (_passwordTouched) m.Password = _pass.Text;
        m.NodeId = _node.Text.Trim();
        m.DiscoveryPrefix = string.IsNullOrWhiteSpace(_prefix.Text) ? "homeassistant" : _prefix.Text.Trim();
        if (m.Enabled && string.IsNullOrWhiteSpace(m.Host)) { MessageBox.Show(this, "Enter the MQTT broker host, or untick Home Assistant.", Text); return; }
        _cfg.ShowNotifications = _notify.Checked;
        _cfg.PollSeconds = (int)_poll.Value;
        if (_startup.Checked != Startup.IsEnabled) Startup.Set(_startup.Checked);

        _app.SaveAndApply(_cfg);
        var errors = _app.HotkeyErrors;
        _cfg = _app.CloneConfig();
        LoadValues();
        if (errors.Count > 0) MessageBox.Show(this, "Saved, but some hotkeys could not be registered:\n\n" + string.Join("\n", errors), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
