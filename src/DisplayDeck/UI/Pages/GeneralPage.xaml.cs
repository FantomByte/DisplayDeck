using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DisplayDeck.Config;
using DisplayDeck.Display;
using Wpf.Ui.Controls;

namespace DisplayDeck.UI.Pages;

public partial class GeneralPage : Page
{
    static AppController App => AppController.Instance!;
    bool _loading;

    public GeneralPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { LoadValues(); App.Changed += OnChanged; };
        Unloaded += (_, _) => App.Changed -= OnChanged;
    }

    // Sound follows the window can also be switched from Stream Deck; keep the switch in step.
    void OnChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnChanged); return; }
        if (SoundFollowSwitch.IsChecked == App.Config.SoundFollowsWindow) return;
        _loading = true;
        SoundFollowSwitch.IsChecked = App.Config.SoundFollowsWindow;
        _loading = false;
    }

    void LoadValues()
    {
        _loading = true;
        StartupSwitch.IsChecked = Startup.IsEnabled;
        NotifySwitch.IsChecked = App.Config.ShowNotifications;
        PollBox.Value = App.Config.PollSeconds;
        ConfirmSecondsBox.Value = App.Config.ConfirmSeconds;
        foreach (System.Windows.Controls.ComboBoxItem item in ConfirmBox.Items)
            if ((string)item.Tag == App.Config.ConfirmMode) ConfirmBox.SelectedItem = item;
        if (ConfirmBox.SelectedItem is null) ConfirmBox.SelectedIndex = 1;
        ConfigPath.Text = AppConfig.Folder;
        RestoreWindowsSwitch.IsChecked = App.Config.RestoreWindows;
        FallbackBox.Items.Clear();
        FallbackBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = "Do nothing", Tag = "" });
        foreach (var p in App.Config.Profiles)
            FallbackBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = p.Name, Tag = p.Id });
        FallbackBox.SelectedIndex = Math.Max(0, App.Config.Profiles.FindIndex(p => p.Id == App.Config.FallbackProfileId) + 1);
        RescueText.Text = $"Press {App.Config.RescueHotkey} at any time to go back to this profile, without asking to keep it. If that doesn't work, every connected screen is turned on. Also in the tray menu.";
        RescueBox.Items.Clear();
        foreach (var p in App.Config.Profiles)
            RescueBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = p.Name, Tag = p.Id });
        RescueBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = "Every screen on", Tag = "*all" });
        var rp = App.Config.RescueProfileId == "*all" ? null : App.Config.RescueProfile;
        RescueBox.SelectedIndex = rp is null ? RescueBox.Items.Count - 1 : App.Config.Profiles.IndexOf(rp);
        LoadMonitors();
        SoundFollowSwitch.IsChecked = App.Config.SoundFollowsWindow;
        LoadSoundFollow();
        LoadSteam();
        _loading = false;
    }

    // ---------- Steam streaming ----------

    static readonly (string Mode, string Label)[] SteamModes =
        [("off", "Do nothing"), ("virtual", "Use only the virtual screen"), ("screen", "Use only one screen"), ("profile", "Switch to a profile")];

    void LoadSteam()
    {
        SteamPanel.Children.Clear();
        var s = App.Config.SteamStream;
        List<MonitorInfo> monitors;
        try { monitors = DisplayManager.GetMonitors(); } catch { monitors = []; }

        // The default, used by every device without its own choice.
        AddTarget(s, null, monitors,
            s?.Devices.Count > 0 || s?.SeenDevices.Count > 0 ? "Other devices" : "When a stream starts",
            "Steam Remote Play to a Steam Deck, Steam Link or another PC. Streams with Apollo or Sunshine aren't affected.");

        // Each device that has streamed from this PC can have its own choice.
        foreach (var device in s?.SeenDevices ?? [])
        {
            var own = s!.Devices.FirstOrDefault(d => string.Equals(d.Key, device, StringComparison.OrdinalIgnoreCase)).Value;
            AddTarget(own, device, monitors, device, $"When {device} starts streaming.");
        }
        if (s is null || s.SeenDevices.Count == 0)
            SteamPanel.Children.Add(Row("Different screens for each device", "Devices show up here after they've streamed from this PC once, so you can give each its own choice.", new Border()));

        if (s is null || !s.AnyEnabled) return;
        var targets = new List<StreamTarget> { s }; targets.AddRange(s.Devices.Values);

        if (targets.Any(t => t.Enabled && t.Mode == "virtual"))
        {
            if (!monitors.Any(m => VirtualDisplay.IsVirtual(m.HardwareId)))
                SteamPanel.Children.Add(Row("No virtual screen yet", "Install the virtual display in Settings › Virtual display first.", new Border()));
            var match = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = s.MatchResolution };
            match.Click += (_, _) => App.Update(c => c.SteamStream!.MatchResolution = match.IsChecked == true);
            SteamPanel.Children.Add(Row("Match the device's resolution", "Size the virtual screen to the screen of the device you stream to, for example 1280 × 800 on a Steam Deck.", match));
        }

        var back = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = s.SwitchBack };
        back.Click += (_, _) => App.Update(c => c.SteamStream!.SwitchBack = back.IsChecked == true);
        SteamPanel.Children.Add(Row("Switch back when the stream ends", "Go back to the profile you were using, or turn your screens back on as they were.", back));
    }

    /// <summary>Rows for one target: what to do, and the screen or profile it needs. <paramref name="device"/> null is the default.</summary>
    void AddTarget(StreamTarget? t, string? device, List<MonitorInfo> monitors, string title, string description)
    {
        // A device without its own choice follows the default ("same").
        var modes = device is null ? SteamModes : [("same", "Same as other devices"), .. SteamModes];
        string mode = t is null ? (device is null ? "off" : "same") : t.Enabled ? t.Mode : "off";

        void Change(Action<StreamTarget> change) => App.Update(c =>
        {
            c.SteamStream ??= new StreamSettings { Mode = "off" };
            StreamTarget target = c.SteamStream;
            if (device is not null)
            {
                var key = c.SteamStream.Devices.Keys.FirstOrDefault(k => string.Equals(k, device, StringComparison.OrdinalIgnoreCase)) ?? device;
                if (!c.SteamStream.Devices.TryGetValue(key, out var own)) c.SteamStream.Devices[key] = own = new StreamTarget();
                target = own;
            }
            change(target);
        });

        var modeBox = new System.Windows.Controls.ComboBox { MinWidth = 300 };
        foreach (var (_, label) in modes) modeBox.Items.Add(label);
        modeBox.SelectedIndex = Array.FindIndex(modes, m => m.Mode == mode);
        modeBox.SelectionChanged += (_, _) =>
        {
            var m = modes[Math.Max(0, modeBox.SelectedIndex)].Mode;
            Dispatcher.BeginInvoke(() =>
            {
                if (m == "same") App.Update(c =>
                {
                    var key = c.SteamStream?.Devices.Keys.FirstOrDefault(k => string.Equals(k, device, StringComparison.OrdinalIgnoreCase));
                    if (key is not null) c.SteamStream!.Devices.Remove(key);
                });
                else Change(x => x.Mode = m);
                LoadSteam();
            });
        };
        SteamPanel.Children.Add(Row(title, description, modeBox));
        if (t is null || !t.Enabled) return;

        if (t.Mode == "screen")
        {
            var names = new List<string>(); var ids = new List<string>();
            foreach (var m in monitors.GroupBy(m => m.HardwareId).Select(g => g.First()))
            {
                var custom = App.Config.Profiles.SelectMany(p => p.Layout)
                    .FirstOrDefault(l => string.Equals(l.HardwareId, m.HardwareId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(l.Name) && l.Name != m.FriendlyName)?.Name;
                names.Add(custom ?? m.DisplayName); ids.Add(m.HardwareId);
            }
            if (t.Screen is not null && !ids.Contains(t.Screen, StringComparer.OrdinalIgnoreCase)) { names.Add($"{t.ScreenName ?? t.Screen} (not connected)"); ids.Add(t.Screen); }
            var box = new System.Windows.Controls.ComboBox { MinWidth = 300, ItemsSource = names, SelectedIndex = ids.FindIndex(i => string.Equals(i, t.Screen, StringComparison.OrdinalIgnoreCase)) };
            box.SelectionChanged += (_, _) =>
            {
                int i = box.SelectedIndex;
                if (i >= 0) Dispatcher.BeginInvoke(() => Change(x => { x.Screen = ids[i]; x.ScreenName = names[i]; }));
            };
            SteamPanel.Children.Add(Row(device is null ? "Screen" : $"Screen for {device}", "The only screen left on while streaming. It becomes the main display.", box));
        }
        else if (t.Mode == "profile")
        {
            var profiles = App.Config.Profiles;
            var box = new System.Windows.Controls.ComboBox { MinWidth = 300, ItemsSource = profiles.Select(p => p.Name).ToList(), SelectedIndex = profiles.FindIndex(p => p.Id == t.ProfileId) };
            box.SelectionChanged += (_, _) =>
            {
                int i = box.SelectedIndex;
                if (i >= 0) { var id = profiles[i].Id; Dispatcher.BeginInvoke(() => Change(x => x.ProfileId = id)); }
            };
            SteamPanel.Children.Add(Row(device is null ? "Profile" : $"Profile for {device}", "Switched to when a stream starts, with its sound output and programs, without the keep-this-layout question.", box));
        }
    }

    // ---------- sound follows the window ----------

    void SoundFollow_Click(object sender, RoutedEventArgs e) => App.Update(c => c.SoundFollowsWindow = SoundFollowSwitch.IsChecked == true);

    void LoadSoundFollow()
    {
        SoundFollowPanel.Children.Clear();
        if (!Audio.AppAudioRouting.Available)
        {
            SoundFollowPanel.Children.Add(Ui.Text("This version of Windows doesn't let apps choose another program's sound output.", "CardDescription"));
            return;
        }

        SoundFollowPanel.Children.Add(Row("Programs", "Leave empty for every program, or list the ones whose sound should follow their window. Windows switches sound per program, so all of a browser's tabs and windows move together; use a second browser just for videos to move only those.",
            ProfilesPage.ProgramListBox(App.Config.SoundFollowsPrograms, list => { App.Update(c => c.SoundFollowsPrograms = list); LoadSoundFollow(); }), stacked: true));

        List<Audio.AudioDevice> devices;
        List<MonitorInfo> monitors;
        try { devices = Audio.AudioDevices.GetPlaybackDevices(); monitors = DisplayManager.GetMonitors(); }
        catch (Exception ex) { SoundFollowPanel.Children.Add(Ui.Text("Couldn't read devices: " + ex.Message, "CardDescription")); return; }

        SoundFollowPanel.Children.Add(new System.Windows.Controls.TextBlock { Text = "Sound device for each screen", Style = (Style)FindResource("CardTitle"), Margin = new Thickness(0, 14, 0, 2) });
        foreach (var m in monitors.GroupBy(m => m.HardwareId).Select(g => g.First()))
        {
            var saved = App.Config.ScreenSounds.FirstOrDefault(s => string.Equals(s.HardwareId, m.HardwareId, StringComparison.OrdinalIgnoreCase));
            var names = new List<string> { "Default output" };
            var ids = new List<string?> { null };
            foreach (var d in devices) { names.Add(d.Name); ids.Add(d.Id); }
            int sel = 0;
            if (saved?.DeviceId is { } sid)
            {
                sel = ids.FindIndex(i => string.Equals(i, sid, StringComparison.OrdinalIgnoreCase));
                if (sel < 0) { names.Add($"{saved.DeviceName ?? "Saved device"} (not connected)"); ids.Add(sid); sel = ids.Count - 1; }
            }
            var box = new System.Windows.Controls.ComboBox { MinWidth = 300 };
            foreach (var n in names) box.Items.Add(n);
            box.SelectedIndex = sel;
            var hw = m.HardwareId;
            box.SelectionChanged += (_, _) =>
            {
                int i = box.SelectedIndex;
                if (i < 0) return;
                var id = ids[i];
                var name = id is null ? null : i <= devices.Count ? names[i] : saved?.DeviceName;
                App.Update(c =>
                {
                    c.ScreenSounds.RemoveAll(s => string.Equals(s.HardwareId, hw, StringComparison.OrdinalIgnoreCase));
                    if (id is not null) c.ScreenSounds.Add(new ScreenSound { HardwareId = hw, DeviceId = id, DeviceName = name });
                });
            };
            var model = string.IsNullOrWhiteSpace(m.FriendlyName) ? m.HardwareId : m.FriendlyName;
            // Use the name given in the profiles (e.g. "1440p left") when there is one; identical monitors look alike otherwise.
            var custom = App.Config.Profiles.SelectMany(p => p.Layout)
                .FirstOrDefault(l => string.Equals(l.HardwareId, m.HardwareId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(l.Name) && l.Name != m.FriendlyName)?.Name;
            var detail = $"{(custom is null ? "" : model + " · ")}{m.HardwareId} · {(m.Active ? "on" : "off")}";
            SoundFollowPanel.Children.Add(Row(custom ?? model, detail, box));
        }
    }

    FrameworkElement Row(string title, string description, FrameworkElement control, bool stacked = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Ui.Text(title, "CardTitle"));
        var d = Ui.Text(description, "CardDescription");
        d.TextWrapping = TextWrapping.Wrap;
        text.Children.Add(d);
        grid.Children.Add(text);
        if (stacked)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition());
            control.Margin = new Thickness(0, 6, 8, 0);
            Grid.SetRow(control, 1);
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            control.Margin = new Thickness(16, 0, 8, 0);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
        }
        grid.Children.Add(control);
        return grid;
    }

    void Rescue_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RescueBox.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string id }) return;
        if (id != App.Config.RescueProfileId) App.Update(c => c.RescueProfileId = id);
    }

    void RestoreWindows_Click(object sender, RoutedEventArgs e) => App.Update(c => c.RestoreWindows = RestoreWindowsSwitch.IsChecked == true);

    void Fallback_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FallbackBox.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string id }) return;
        var v = id.Length == 0 ? null : id;
        if (v != App.Config.FallbackProfileId) App.Update(c => c.FallbackProfileId = v);
    }

    // ---------- export / import ----------

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export profiles", FileName = "display-profiles.json", Filter = "Profiles|*.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var n = ProfileTransfer.Export(dlg.FileName, App.Config.Profiles);
            _ = Dialogs.AlertAsync("Profiles exported", $"Saved {n} profiles to {Path.GetFileName(dlg.FileName)}.");
        }
        catch (Exception ex) { _ = Dialogs.AlertAsync("Couldn't export", ex.Message); }
    }

    async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import profiles", Filter = "Profiles or config.json|*.json" };
        if (dlg.ShowDialog() != true) return;
        List<Profile> incoming;
        try { incoming = ProfileTransfer.Read(dlg.FileName); }
        catch (Exception ex) { await Dialogs.AlertAsync("Couldn't import", "That file isn't a profiles file: " + ex.Message); return; }
        if (incoming.Count == 0) { await Dialogs.AlertAsync("Nothing to import", "That file has no profiles."); return; }

        var clashes = ProfileTransfer.CountExisting(App.Config, incoming);
        bool replace = false;
        if (clashes > 0)
        {
            var choice = await Dialogs.ChooseAsync("Import profiles",
                $"{clashes} of the {incoming.Count} profiles already exist here. Replace them, or keep both and add the imported ones as copies?",
                "Replace", "Keep both");
            if (choice == 0) return;
            replace = choice == 1;
        }
        ProfileTransfer.Result? r = null;
        App.Update(c => r = ProfileTransfer.Merge(c, incoming, replace));
        Log.Info($"Imported profiles from {dlg.FileName}: {r!.Added} added, {r.Replaced} replaced.");
        LoadValues();
        var msg = $"{r.Added} added, {r.Replaced} replaced.";
        if (r.HotkeysDropped > 0) msg += $" {r.HotkeysDropped} hotkey(s) were left out because another profile already uses them.";
        msg += " Screens are matched by monitor model, so profiles from another PC work when the monitors are the same.";
        await Dialogs.AlertAsync("Profiles imported", msg);
    }

    void LoadMonitors()
    {
        MonitorGrid.Children.Clear();
        MonitorGrid.RowDefinitions.Clear();
        MonitorGrid.ColumnDefinitions.Clear();
        foreach (var w in new[] { 220.0, 100, 1 }) MonitorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 1 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        int row = 0;
        void Cell(FrameworkElement el, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); el.Margin = new Thickness(0, 4, 12, 4); el.VerticalAlignment = VerticalAlignment.Center; MonitorGrid.Children.Add(el); }
        try
        {
            MonitorGrid.RowDefinitions.Add(new RowDefinition());
            Cell(Ui.Text("Monitor", "CardDescription"), 0); Cell(Ui.Text("ID", "CardDescription"), 1); Cell(Ui.Text("State", "CardDescription"), 2);
            foreach (var m in DisplayManager.GetMonitors())
            {
                row++;
                MonitorGrid.RowDefinitions.Add(new RowDefinition());
                Cell(Ui.Text(string.IsNullOrWhiteSpace(m.FriendlyName) ? "Unnamed display" : m.FriendlyName, "CardTitle"), 0);
                Cell(Ui.Text(m.HardwareId, "CardDescription"), 1);
                var state = new StackPanel { Orientation = Orientation.Horizontal };
                if (m.Active && m.X == 0 && m.Y == 0) state.Children.Add(Ui.Pill("Main display", accent: false));
                state.Children.Add(Ui.Text(m.Active ? $"{m.Width} × {m.Height} · {Math.Round(m.RefreshHz)} Hz · at {m.X}, {m.Y}" : "Off", m.Active ? "CardTitle" : "CardDescription"));
                Cell(state, 2);
            }
        }
        catch (Exception ex) { Cell(Ui.Text("Couldn't read displays: " + ex.Message, "CardDescription"), 0); }
    }

    void Startup_Click(object sender, RoutedEventArgs e) { Startup.Set(StartupSwitch.IsChecked == true); App.NotifyChanged(); }

    void Notify_Click(object sender, RoutedEventArgs e) => App.Update(c => c.ShowNotifications = NotifySwitch.IsChecked == true);

    void Poll_ValueChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || PollBox.Value is not double v) return;
        var s = (int)Math.Clamp(v, 2, 300);
        if (s != App.Config.PollSeconds) App.Update(c => c.PollSeconds = s);
    }

    void Refresh_Click(object sender, RoutedEventArgs e) => LoadMonitors();

    void Confirm_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ConfirmBox.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string mode }) return;
        if (mode != App.Config.ConfirmMode) App.Update(c => c.ConfirmMode = mode);
    }

    void ConfirmSeconds_ValueChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || ConfirmSecondsBox.Value is not double v) return;
        var s = (int)Math.Clamp(v, 5, 120);
        if (s != App.Config.ConfirmSeconds) App.Update(c => c.ConfirmSeconds = s);
    }

    void DisplaySettings_Click(object sender, RoutedEventArgs e) => Shell("ms-settings:display");
    void OpenFolder_Click(object sender, RoutedEventArgs e) => Shell(AppConfig.Folder);
    void OpenLog_Click(object sender, RoutedEventArgs e) { if (File.Exists(Log.FilePath)) Shell(Log.FilePath); }

    static void Shell(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}
