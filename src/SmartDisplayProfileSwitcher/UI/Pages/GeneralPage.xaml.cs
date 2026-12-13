using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;
using Wpf.Ui.Controls;

namespace SmartDisplayProfileSwitcher.UI.Pages;

public partial class GeneralPage : Page
{
    static AppController App => AppController.Instance!;
    bool _loading;

    public GeneralPage()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadValues();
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
        LoadMonitors();
        _loading = false;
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
