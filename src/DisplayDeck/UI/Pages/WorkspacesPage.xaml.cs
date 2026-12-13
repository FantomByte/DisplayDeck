using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DisplayDeck.Config;
using DisplayDeck.Display;
using DisplayDeck.Switching;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using MenuItem = System.Windows.Controls.MenuItem;

namespace DisplayDeck.UI.Pages;

public partial class WorkspacesPage : Page
{
    static AppController App => AppController.Instance!;
    readonly HashSet<string> _expanded = new();
    List<MonitorInfo> _monitors = [];

    public WorkspacesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { App.Changed += Rebuild; Rebuild(); };
        Unloaded += (_, _) => App.Changed -= Rebuild;
    }

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && IsAncestorOf(tb))
        {
            tb.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(Rebuild);
            return;
        }
        try { _monitors = DisplayManager.GetMonitors(); } catch { _monitors = []; }
        List.Children.Clear();
        EmptyText.Visibility = App.Config.Workspaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var w in App.Config.Workspaces) List.Children.Add(BuildCard(w));
    }

    FrameworkElement BuildCard(Workspace w)
    {
        var used = App.Config.Profiles.Where(p => p.WorkspaceId == w.Id).Select(p => p.Name).ToList();
        var desc = $"{w.Apps.Count} program(s)" + (used.Count > 0 ? " · opens with " + string.Join(", ", used) : "");
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) };
        if (!string.IsNullOrWhiteSpace(w.Hotkey))
        {
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (var k in w.Hotkey.Split('+')) keys.Children.Add(Dialogs.KeyCap(k, 11));
            right.Children.Add(keys);
        }
        var open = new Button { Content = "Open", Icon = Ui.Icon(SymbolRegular.Open24), MinWidth = 96, IsEnabled = w.Apps.Count > 0 };
        open.Click += async (_, _) => { open.IsEnabled = false; try { await App.OpenWorkspaceAsync(w.Id, "settings"); } finally { open.IsEnabled = true; } };
        right.Children.Add(open);
        var more = new Button { Icon = Ui.Icon(SymbolRegular.MoreHorizontal24), Appearance = ControlAppearance.Transparent, Margin = new Thickness(4, 0, 0, 0), ToolTip = "More options" };
        more.Click += (_, _) => ShowMenu(more, w);
        right.Children.Add(more);

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Ui.TitleAndDescription(w.Name, desc));
        Grid.SetColumn(right, 1);
        header.Children.Add(right);

        var card = new CardExpander { Icon = Ui.Icon(SymbolRegular.Apps24), Header = header, Content = BuildDetails(w), Margin = new Thickness(0, 0, 0, 4), IsExpanded = _expanded.Contains(w.Id) };
        card.Expanded += (_, _) => _expanded.Add(w.Id);
        card.Collapsed += (_, _) => _expanded.Remove(w.Id);
        return card;
    }

    FrameworkElement BuildDetails(Workspace w)
    {
        var root = new StackPanel { Margin = new Thickness(40, 0, 0, 0) };
        var screenNames = new List<string> { "Screen it's on" };
        var screenIds = new List<string?> { null };
        foreach (var m in _monitors.DistinctBy(m => m.HardwareId)) { screenNames.Add(m.DisplayName + (m.Active ? "" : " (off)")); screenIds.Add(m.HardwareId); }

        for (int i = 0; i < w.Apps.Count; i++)
        {
            int index = i;
            var a = w.Apps[i];
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cmd = new Wpf.Ui.Controls.TextBox { Text = a.Command, PlaceholderText = "Program, shortcut or URL", ToolTip = a.Command };
            cmd.Loaded += (_, _) => cmd.ScrollToHorizontalOffset(double.MaxValue);   // show the program name at the end of the path
            void Commit() { var v = cmd.Text.Trim(); if (v != a.Command) Edit(w, index, x => { x.Command = v; x.ProcessName = null; }); }
            cmd.LostKeyboardFocus += (_, _) => Commit();
            cmd.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
            grid.Children.Add(cmd);

            var sIds = screenIds.ToList(); var sNames = screenNames.ToList();
            if (a.Screen is not null && !sIds.Contains(a.Screen)) { sIds.Add(a.Screen); sNames.Add($"{a.ScreenName ?? a.Screen} (not connected)"); }
            var screen = Combo(sNames, Math.Max(0, sIds.IndexOf(a.Screen)), j => Edit(w, index, x =>
            {
                x.Screen = sIds[j];
                x.ScreenName = _monitors.FirstOrDefault(m => m.HardwareId == sIds[j]) is { } m ? (string.IsNullOrWhiteSpace(m.FriendlyName) ? m.HardwareId : m.FriendlyName) : null;
            }));
            screen.Width = 220; screen.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(screen, 1); grid.Children.Add(screen);

            var places = Workspaces.Placements.Where(p => p.Key != "Custom" || a.Placement == "Custom").ToList();
            var place = Combo(places.Select(p => p.Name), Math.Max(0, places.FindIndex(p => p.Key == a.Placement)), j => Edit(w, index, x => x.Placement = places[j].Key));
            place.Width = 150; place.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(place, 2); grid.Children.Add(place);

            var remove = new Button { Icon = Ui.Icon(SymbolRegular.Delete24), Appearance = ControlAppearance.Transparent, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Remove from the workspace" };
            remove.Click += (_, _) => App.Update(c => c.FindWorkspace(w.Id)?.Apps.RemoveAt(index));
            Grid.SetColumn(remove, 3); grid.Children.Add(remove);
            root.Children.Add(grid);

            if (!string.IsNullOrEmpty(a.TitleContains))
                root.Children.Add(Ui.Text($"Only windows whose title contains \"{a.TitleContains}\"", "CardDescription"));
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var add = new Button { Content = "Add program", Icon = Ui.Icon(SymbolRegular.Add24), Margin = new Thickness(0, 0, 8, 0) };
        add.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs and shortcuts|*.exe;*.lnk;*.url|All files|*.*", Title = "Choose a program" };
            if (dlg.ShowDialog() != true) return;
            var file = dlg.FileName.Contains(' ') ? $"\"{dlg.FileName}\"" : dlg.FileName;
            App.Update(c => c.FindWorkspace(w.Id)?.Apps.Add(new WorkspaceApp { Command = file }));
        };
        buttons.Children.Add(add);
        var capture = new Button { Content = "Add open windows", Icon = Ui.Icon(SymbolRegular.Camera24) };
        capture.Click += (_, _) =>
        {
            var apps = Workspaces.Capture();
            App.Update(c =>
            {
                var x = c.FindWorkspace(w.Id);
                if (x is null) return;
                foreach (var a in apps)
                {
                    var i = x.Apps.FindIndex(e => string.Equals(e.EffectiveProcessName, a.EffectiveProcessName, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0) x.Apps[i] = a; else x.Apps.Add(a);
                }
            });
        };
        buttons.Children.Add(capture);
        root.Children.Add(buttons);
        root.Children.Add(Ui.Text("Programs that need to run as administrator can't be moved unless DisplayDeck runs as administrator too.", "CardDescription"));
        ((FrameworkElement)root.Children[^1]).Margin = new Thickness(0, 8, 0, 0);
        return root;
    }

    static void Edit(Workspace w, int index, Action<WorkspaceApp> change) =>
        App.Update(c => { var x = c.FindWorkspace(w.Id); if (x is not null && index < x.Apps.Count) change(x.Apps[index]); });

    static ComboBox Combo(IEnumerable<string> items, int selected, Action<int> changed)
    {
        var cb = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, VerticalAlignment = VerticalAlignment.Center };
        cb.SelectionChanged += (_, _) => { var i = cb.SelectedIndex; if (i >= 0 && i != selected) cb.Dispatcher.BeginInvoke(() => changed(i)); };
        return cb;
    }

    void ShowMenu(FrameworkElement anchor, Workspace w)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        void Item(string text, SymbolRegular icon, Func<Task> action)
        {
            var m = new MenuItem { Header = text, Icon = Ui.Icon(icon) };
            m.Click += async (_, _) => await action();
            menu.Items.Add(m);
        }
        Item("Rename", SymbolRegular.Rename24, async () =>
        {
            var name = await Dialogs.AskTextAsync("Rename workspace", "Name", w.Name, "Rename");
            if (name is not null && name != w.Name) App.Update(c => c.FindWorkspace(w.Id)!.Name = name);
        });
        Item(string.IsNullOrEmpty(w.Hotkey) ? "Add hotkey" : "Change hotkey", SymbolRegular.Keyboard24, async () =>
        {
            var (ok, hotkey) = await Dialogs.CaptureHotkeyAsync(w.Name, w.Hotkey);
            if (!ok) return;
            var cfg = App.Config;
            bool clash = hotkey is not null && (cfg.Profiles.Any(p => string.Equals(p.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase))
                || cfg.Workspaces.Any(x => x.Id != w.Id && string.Equals(x.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase))
                || string.Equals(cfg.RescueHotkey, hotkey, StringComparison.OrdinalIgnoreCase));
            if (clash) { await Dialogs.AlertAsync("Hotkey already in use", $"{hotkey} is already used by a profile, workspace or the rescue shortcut."); return; }
            App.Update(c => c.FindWorkspace(w.Id)!.Hotkey = hotkey);
        });
        menu.Items.Add(new Separator());
        Item("Delete", SymbolRegular.Delete24, async () =>
        {
            if (!await Dialogs.ConfirmAsync("Delete workspace?", $"\"{w.Name}\" is removed from profiles that open it, and its button in Home Assistant is removed too.", "Delete", destructive: true)) return;
            App.Update(c => { c.Workspaces.RemoveAll(x => x.Id == w.Id); foreach (var p in c.Profiles.Where(p => p.WorkspaceId == w.Id)) p.WorkspaceId = null; });
        });
        menu.IsOpen = true;
    }

    async void NewEmpty_Click(object sender, RoutedEventArgs e) => await CreateAsync(capture: false);
    async void Capture_Click(object sender, RoutedEventArgs e) => await CreateAsync(capture: true);

    async Task CreateAsync(bool capture)
    {
        var apps = capture ? Workspaces.Capture() : [];
        var name = await Dialogs.AskTextAsync("New workspace", "Workspace name", "", "Create");
        if (name is null) return;
        string? id = null;
        App.Update(c => c.Workspaces.Add(new Workspace { Id = id = c.UniqueWorkspaceId(name), Name = name, Apps = apps }));
        if (id is not null) { _expanded.Add(id); Rebuild(); }
    }
}
