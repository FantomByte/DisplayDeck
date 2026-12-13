using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SmartDisplayProfileSwitcher.Audio;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;
using SmartDisplayProfileSwitcher.Switching;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace SmartDisplayProfileSwitcher.UI.Pages;

public partial class ProfilesPage : Page
{
    public static ProfilesPage? Current { get; private set; }
    static AppController App => AppController.Instance!;
    readonly HashSet<string> _expanded = new();

    public ProfilesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { Current = this; App.Changed += Rebuild; Rebuild(); };
        Unloaded += (_, _) => { App.Changed -= Rebuild; if (Current == this) Current = null; };
    }

    bool _pendingRebuild;

    /// <summary>Expands a profile's card (used by the test pipe command).</summary>
    public void Expand(string id) { _expanded.Add(id); Rebuild(); }

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        // Don't throw away what the user is typing; rebuild when the text box loses focus.
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && IsAncestorOf(tb))
        {
            if (!_pendingRebuild) { _pendingRebuild = true; tb.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(Rebuild); }
            return;
        }
        _pendingRebuild = false;
        List<AudioDevice> audio;
        try { audio = AudioDevices.GetPlaybackDevices(); } catch (Exception ex) { Log.Warn("Audio devices: " + ex.Message); audio = []; }
        var errors = App.HotkeyErrors;
        HotkeyWarning.IsOpen = errors.Count > 0;
        HotkeyWarning.Message = string.Join("  ·  ", errors);

        ProfileList.Children.Clear();
        var profiles = App.Config.Profiles;
        EmptyText.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < profiles.Count; i++)
            ProfileList.Children.Add(BuildCard(profiles[i], i, profiles.Count, audio));
    }

    FrameworkElement BuildCard(Profile p, int index, int count, List<AudioDevice> audio)
    {
        bool active = p.Id == App.CurrentProfileId;
        bool switching = p.Id == App.SwitchingToId;

        // Left: name + monitors
        var monitors = string.Join(", ", p.Layout.Select(l => string.IsNullOrWhiteSpace(l.Name) ? l.HardwareId : l.Name));
        var left = Ui.TitleAndDescription(p.Name, monitors);

        // Right: state, hotkey, switch, more
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (switching) right.Children.Add(Ui.Pill("Switching…", accent: false));
        else if (active) right.Children.Add(Ui.Pill("Active"));
        if (!string.IsNullOrWhiteSpace(p.Hotkey))
        {
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (var k in p.Hotkey.Split('+')) keys.Children.Add(Dialogs.KeyCap(k, 11));
            right.Children.Add(keys);
        }
        var switchBtn = new Button { Content = "Switch", Icon = Ui.Icon(SymbolRegular.Play24), IsEnabled = !active && !switching, MinWidth = 96 };
        switchBtn.Click += (_, _) => _ = App.SwitchAsync(p.Id, "settings");
        right.Children.Add(switchBtn);
        var more = new Button { Icon = Ui.Icon(SymbolRegular.MoreHorizontal24), Appearance = ControlAppearance.Transparent, Margin = new Thickness(4, 0, 0, 0), ToolTip = "More options" };
        more.Click += (_, _) => ShowMoreMenu(more, p, index, count);
        right.Children.Add(more);

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(left);
        Grid.SetColumn(right, 1);
        right.Margin = new Thickness(16, 0, 8, 0);
        header.Children.Add(right);

        var card = new CardExpander
        {
            Icon = Ui.Icon(p.Layout.Count == 1 && p.Layout[0].Width >= 3840 ? SymbolRegular.Tv24 : SymbolRegular.Desktop24, filled: active),
            Header = header,
            Content = BuildDetails(p, audio),
            Margin = new Thickness(0, 0, 0, 4),
            IsExpanded = _expanded.Contains(p.Id),
        };
        card.Expanded += (_, _) => _expanded.Add(p.Id);
        card.Collapsed += (_, _) => _expanded.Remove(p.Id);
        return card;
    }

    FrameworkElement BuildDetails(Profile p, List<AudioDevice> audio)
    {
        var root = new StackPanel { Margin = new Thickness(40, 0, 0, 0) };

        // ----- screens -----
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int row = 0;
        void Cell(FrameworkElement el, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); el.Margin = new Thickness(0, 4, 12, 4); el.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(el); }

        grid.RowDefinitions.Add(new RowDefinition());
        foreach (var (h, c) in new[] { ("Monitor", 0), ("Resolution", 1), ("Refresh", 2), ("Position", 3), ("HDR", 4) })
            Cell(Ui.Text(h, "CardDescription"), c);
        foreach (var l in p.Layout.OrderByDescending(l => l.Primary).ThenBy(l => l.X))
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition());
            var nameCell = new DockPanel { LastChildFill = true };
            if (l.Primary) { var pill = Ui.Pill("Main", accent: false); pill.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(pill, Dock.Right); nameCell.Children.Add(pill); }
            var nameText = Ui.Text(l.Label, "CardTitle");
            nameText.TextTrimming = TextTrimming.CharacterEllipsis;
            nameText.VerticalAlignment = VerticalAlignment.Center;
            nameText.ToolTip = l.Label;
            nameCell.Children.Add(nameText);
            Cell(nameCell, 0);
            Cell(Ui.Text(l.Width > 0 ? $"{l.Width} × {l.Height}" : "Automatic", "CardTitle"), 1);
            Cell(Ui.Text(l.RefreshHz > 0 ? $"{l.RefreshHz} Hz" : "Automatic", "CardTitle"), 2);
            Cell(Ui.Text($"{l.X}, {l.Y}", "CardTitle"), 3);
            var hdr = Combo(new[] { "Leave as is", "On", "Off" }, l.Hdr switch { true => 1, false => 2, _ => 0 }, i =>
                App.Update(c => { var e = Entry(c, p.Id, l); if (e is not null) e.Hdr = i switch { 1 => true, 2 => false, _ => null }; }));
            hdr.MinWidth = 128;
            Cell(hdr, 4);
        }
        root.Children.Add(grid);

        // ----- sound -----
        root.Children.Add(Divider());
        var names = new List<string> { "Don't change" };
        var ids = new List<string?> { null };
        foreach (var d in audio) { names.Add(d.Name); ids.Add(d.Id); }
        int sel = 0;
        if (!string.IsNullOrEmpty(p.AudioDeviceId))
        {
            var match = AudioDevices.Find(p.AudioDeviceId, p.AudioDeviceName, audio);
            if (match is not null) sel = ids.IndexOf(match.Id);
            else { names.Add($"{p.AudioDeviceName ?? "Saved device"} (not connected)"); ids.Add(p.AudioDeviceId); sel = ids.Count - 1; }
        }
        var audioBox = Combo(names, sel, i => App.Update(c =>
        {
            var x = c.Find(p.Id)!;
            x.AudioDeviceId = ids[i];
            x.AudioDeviceName = ids[i] is null ? null : i < audio.Count + 1 ? audio[i - 1].Name : p.AudioDeviceName;
        }));
        audioBox.MinWidth = 300;
        root.Children.Add(SettingRow(SymbolRegular.Speaker224, "Sound output",
            "Where sound plays after switching. A TV's sound appears here once the TV has been turned on at least once.", audioBox));

        // ----- programs -----
        root.Children.Add(Divider());
        var start = CommandBox(p.StartCommand, "Program, shortcut or URL", v => App.Update(c => c.Find(p.Id)!.StartCommand = v));
        var stop = CommandBox(p.StopCommand, "Program, shortcut or URL", v => App.Update(c => c.Find(p.Id)!.StopCommand = v));
        var steam = new Button { Content = "Use Steam Big Picture", Icon = Ui.Icon(SymbolRegular.Games24), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        steam.Click += (_, _) => App.Update(c =>
        {
            var x = c.Find(p.Id)!;
            x.StartCommand = ProgramRunner.SteamBigPictureStart;
            x.StopCommand = ProgramRunner.SteamBigPictureStop;
        });
        var startPanel = new StackPanel { MinWidth = 380 };
        startPanel.Children.Add(start);
        startPanel.Children.Add(steam);
        root.Children.Add(SettingRow(SymbolRegular.Play24, "When switching to this profile, run",
            "For example a game launcher. Leave empty to run nothing.", startPanel, stacked: true));

        var stopPanel = new StackPanel { MinWidth = 380 };
        stopPanel.Children.Add(stop);
        var closeBox = new CheckBox
        {
            Content = "If empty, close the program started above",
            IsChecked = p.CloseOnLeave,
            Margin = new Thickness(0, 6, 0, 0),
            IsEnabled = string.IsNullOrWhiteSpace(p.StopCommand) && !string.IsNullOrWhiteSpace(p.StartCommand),
        };
        closeBox.Click += (_, _) => App.Update(c => c.Find(p.Id)!.CloseOnLeave = closeBox.IsChecked == true);
        stopPanel.Children.Add(closeBox);
        root.Children.Add(SettingRow(SymbolRegular.Stop24, "When switching to another profile, run",
            "Undo what the profile started, e.g. steam://close/bigpicture.", stopPanel, stacked: true));

        // ----- automatic switching -----
        root.Children.Add(Divider());
        var autoPanel = new StackPanel { MinWidth = 380 };
        autoPanel.Children.Add(ProgramListBox(p.AutoSwitchPrograms, list => App.Update(c => c.Find(p.Id)!.AutoSwitchPrograms = list)));
        var backBox = new CheckBox
        {
            Content = "Switch back to the previous profile when they close",
            IsChecked = p.AutoSwitchBack,
            Margin = new Thickness(0, 6, 0, 0),
            IsEnabled = p.AutoSwitchPrograms is { Count: > 0 },
        };
        backBox.Click += (_, _) => App.Update(c => c.Find(p.Id)!.AutoSwitchBack = backBox.IsChecked == true);
        autoPanel.Children.Add(backBox);
        root.Children.Add(SettingRow(SymbolRegular.Flash24, "Switch to this profile when a program starts",
            "For example a game or a streaming app. Separate several programs with commas. You can still switch away while it runs.", autoPanel, stacked: true));

        // ----- confirmation -----
        root.Children.Add(Divider());
        var confirm = new ToggleSwitch { IsChecked = p.ConfirmLayout };
        confirm.Click += (_, _) => App.Update(c => c.Find(p.Id)!.ConfirmLayout = confirm.IsChecked == true);
        root.Children.Add(SettingRow(SymbolRegular.ArrowUndo24, "Ask to keep this layout",
            App.Config.ConfirmMode == "Off"
                ? "Turned off for all profiles in General."
                : "Goes back to the previous layout unless you confirm. Turn off for layouts you can't see from the desk, such as the virtual display.",
            confirm));
        return root;
    }

    static LayoutEntry? Entry(AppConfig c, string profileId, LayoutEntry l) =>
        c.Find(profileId)?.Layout.FirstOrDefault(e => e.DevicePath == l.DevicePath && e.HardwareId == l.HardwareId);

    static Separator Divider() => new() { Margin = new Thickness(-40, 12, 0, 12), Opacity = 0.6 };

    static Grid SettingRow(SymbolRegular icon, string title, string description, FrameworkElement control, bool stacked = false)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = Ui.Icon(icon);
        ic.FontSize = 18; ic.Margin = new Thickness(0, 2, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(ic);
        var text = Ui.TitleAndDescription(title, description);
        text.VerticalAlignment = VerticalAlignment.Top;
        foreach (var t in text.Children.OfType<TextBlock>()) t.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Top;
        if (stacked)
        {
            control.Margin = new Thickness(0, 8, 8, 0);
            control.MaxWidth = 620;
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (control is StackPanel sp) sp.MinWidth = 0;
            Grid.SetRow(control, 1);
            Grid.SetColumn(control, 1);
            Grid.SetColumnSpan(control, 2);
        }
        else
        {
            control.Margin = new Thickness(24, 0, 8, 0);
            Grid.SetColumn(control, 2);
        }
        g.Children.Add(control);
        g.Margin = new Thickness(0, 2, 0, 2);
        return g;
    }

    static ComboBox Combo(IEnumerable<string> items, int selected, Action<int> changed)
    {
        var cb = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, VerticalAlignment = VerticalAlignment.Center };
        cb.SelectionChanged += (_, _) => { var i = cb.SelectedIndex; if (i >= 0 && i != selected) cb.Dispatcher.BeginInvoke(() => changed(i)); };
        return cb;
    }

    FrameworkElement CommandBox(string? value, string placeholder, Action<string?> save)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new Wpf.Ui.Controls.TextBox { Text = value ?? "", PlaceholderText = placeholder, ClearButtonEnabled = true };
        void Commit()
        {
            var v = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
            if (v != (string.IsNullOrWhiteSpace(value) ? null : value!.Trim())) save(v);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        grid.Children.Add(box);
        var browse = new Button { Icon = Ui.Icon(SymbolRegular.FolderOpen24), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Browse for a program" };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd;*.url|All files|*.*", Title = "Choose a program" };
            if (dlg.ShowDialog() == true) save(dlg.FileName.Contains(' ') ? $"\"{dlg.FileName}\"" : dlg.FileName);
        };
        Grid.SetColumn(browse, 1);
        grid.Children.Add(browse);
        return grid;
    }

    FrameworkElement ProgramListBox(List<string>? value, Action<List<string>?> save)
    {
        static string Show(IEnumerable<string>? names) => names is null ? "" : string.Join(", ", names.Select(n => n + ".exe"));
        static List<string>? Parse(string text)
        {
            var list = text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(Profile.ProgramName).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return list.Count == 0 ? null : list;
        }
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new Wpf.Ui.Controls.TextBox { Text = Show(value), PlaceholderText = "e.g. moonlight.exe, eldenring.exe", ClearButtonEnabled = true };
        void Commit()
        {
            var v = Parse(box.Text);
            if (Show(v) != Show(value)) save(v);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        grid.Children.Add(box);
        var browse = new Button { Icon = Ui.Icon(SymbolRegular.Add24), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Add a program" };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe", Title = "Choose a program" };
            if (dlg.ShowDialog() != true) return;
            var list = value?.ToList() ?? [];
            var name = Profile.ProgramName(dlg.FileName);
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
            save(list);
        };
        Grid.SetColumn(browse, 1);
        grid.Children.Add(browse);
        return grid;
    }

    void ShowMoreMenu(FrameworkElement anchor, Profile p, int index, int count)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        MenuItem Item(string text, SymbolRegular icon, Func<Task> action, bool enabled = true)
        {
            var m = new MenuItem { Header = text, Icon = Ui.Icon(icon), IsEnabled = enabled };
            m.Click += async (_, _) => await action();
            menu.Items.Add(m);
            return m;
        }
        Item("Rename", SymbolRegular.Rename24, () => RenameAsync(p));
        Item("Duplicate", SymbolRegular.Copy24, () => DuplicateAsync(p));
        Item(string.IsNullOrEmpty(p.Hotkey) ? "Add hotkey" : "Change hotkey", SymbolRegular.Keyboard24, () => HotkeyAsync(p));
        Item("Update from current layout", SymbolRegular.ArrowSync24, () => UpdateFromCurrentAsync(p));
        menu.Items.Add(new Separator());
        Item("Move up", SymbolRegular.ArrowUp24, () => MoveAsync(p, -1), index > 0);
        Item("Move down", SymbolRegular.ArrowDown24, () => MoveAsync(p, 1), index < count - 1);
        menu.Items.Add(new Separator());
        Item("Delete", SymbolRegular.Delete24, () => DeleteAsync(p));
        menu.IsOpen = true;
    }

    // ---------- actions ----------

    void DisplaySettings_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true });

    async void SaveLayout_Click(object sender, RoutedEventArgs e) => await NewFromCurrentAsync();

    public async Task NewFromCurrentAsync()
    {
        var name = await Dialogs.AskTextAsync("Save current layout", "Profile name", "", "Save");
        if (name is null) return;
        var layout = DisplayManager.CaptureCurrent();
        App.Update(c => c.Profiles.Add(new Profile { Id = c.UniqueId(name), Name = name, Layout = layout }));
    }

    async Task RenameAsync(Profile p)
    {
        var name = await Dialogs.AskTextAsync("Rename profile", "Profile name", p.Name, "Rename");
        if (name is null || name == p.Name) return;
        App.Update(c => c.Find(p.Id)!.Name = name);   // id stays, so Home Assistant entity IDs don't change
    }

    async Task DuplicateAsync(Profile p)
    {
        var name = await Dialogs.AskTextAsync("Duplicate profile", "Name for the copy", p.Name + " (copy)", "Duplicate");
        if (name is null) return;
        string? newId = null;
        App.Update(c =>
        {
            var i = c.Profiles.FindIndex(x => x.Id == p.Id);
            if (i < 0) return;
            // Deep copy through JSON so the layout entries aren't shared with the original.
            var copy = System.Text.Json.JsonSerializer.Deserialize<Profile>(System.Text.Json.JsonSerializer.Serialize(c.Profiles[i]))!;
            copy.Id = newId = c.UniqueId(name);
            copy.Name = name;
            copy.Hotkey = null;   // hotkeys must stay unique; add one from the menu
            c.Profiles.Insert(i + 1, copy);
        });
        if (newId is not null) Expand(newId);
    }

    async Task HotkeyAsync(Profile p)
    {
        var (ok, hotkey) = await Dialogs.CaptureHotkeyAsync(p.Name, p.Hotkey);
        if (!ok) return;
        var clash = App.Config.Profiles.FirstOrDefault(x => x.Id != p.Id && hotkey is not null && string.Equals(x.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase));
        if (clash is not null) { await Dialogs.AlertAsync("Hotkey already in use", $"{hotkey} is already used by \"{clash.Name}\"."); return; }
        App.Update(c => c.Find(p.Id)!.Hotkey = hotkey);
    }

    async Task UpdateFromCurrentAsync(Profile p)
    {
        if (!await Dialogs.ConfirmAsync("Update profile", $"Replace the layout of \"{p.Name}\" with your screens as they are right now?", "Update")) return;
        var layout = DisplayManager.CaptureCurrent();
        App.Update(c => c.Find(p.Id)!.Layout = layout);
    }

    Task MoveAsync(Profile p, int delta)
    {
        App.Update(c =>
        {
            var i = c.Profiles.FindIndex(x => x.Id == p.Id); var j = i + delta;
            if (i < 0 || j < 0 || j >= c.Profiles.Count) return;
            (c.Profiles[i], c.Profiles[j]) = (c.Profiles[j], c.Profiles[i]);
        });
        return Task.CompletedTask;
    }

    async Task DeleteAsync(Profile p)
    {
        if (!await Dialogs.ConfirmAsync("Delete profile?", $"\"{p.Name}\" and its hotkey will be removed. Its button in Home Assistant is removed too.", "Delete", destructive: true)) return;
        App.Update(c => c.Profiles.RemoveAll(x => x.Id == p.Id));
    }
}
