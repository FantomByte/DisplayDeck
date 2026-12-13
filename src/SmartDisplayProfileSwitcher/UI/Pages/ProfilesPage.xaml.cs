using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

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

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        var errors = App.HotkeyErrors;
        HotkeyWarning.IsOpen = errors.Count > 0;
        HotkeyWarning.Message = string.Join("  ·  ", errors);

        ProfileList.Children.Clear();
        var profiles = App.Config.Profiles;
        EmptyText.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < profiles.Count; i++)
            ProfileList.Children.Add(BuildCard(profiles[i], i, profiles.Count));
    }

    FrameworkElement BuildCard(Profile p, int index, int count)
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
            Content = BuildLayoutDetails(p),
            Margin = new Thickness(0, 0, 0, 4),
            IsExpanded = _expanded.Contains(p.Id),
        };
        card.Expanded += (_, _) => _expanded.Add(p.Id);
        card.Collapsed += (_, _) => _expanded.Remove(p.Id);
        return card;
    }

    static FrameworkElement BuildLayoutDetails(Profile p)
    {
        var grid = new Grid { Margin = new Thickness(40, 0, 0, 0) };
        foreach (var w in new[] { 260.0, 160, 90, 140 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;
        void Cell(FrameworkElement el, int col) { Grid.SetRow(el, row); Grid.SetColumn(el, col); el.Margin = new Thickness(0, 4, 12, 4); el.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(el); }

        grid.RowDefinitions.Add(new RowDefinition());
        foreach (var (h, c) in new[] { ("Monitor", 0), ("Resolution", 1), ("Refresh", 2), ("Position", 3) })
            Cell(Ui.Text(h, "CardDescription"), c);
        foreach (var l in p.Layout.OrderByDescending(l => l.Primary).ThenBy(l => l.X))
        {
            row++;
            grid.RowDefinitions.Add(new RowDefinition());
            Cell(Ui.Text(l.Label, "CardTitle"), 0);
            Cell(Ui.Text(l.Width > 0 ? $"{l.Width} × {l.Height}" : "Automatic", "CardTitle"), 1);
            Cell(Ui.Text(l.RefreshHz > 0 ? $"{l.RefreshHz} Hz" : "Automatic", "CardTitle"), 2);
            Cell(Ui.Text($"{l.X}, {l.Y}", "CardTitle"), 3);
            if (l.Primary) Cell(Ui.Pill("Main display", accent: false), 4);
        }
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
