using System.Windows;
using System.Windows.Controls;
using DisplayDeck.Config;
using DisplayDeck.Display;
using DisplayDeck.Integrations;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace DisplayDeck.UI.Pages;

public partial class TvPage : Page
{
    static AppController App => AppController.Instance!;
    bool _busy;
    List<(string Host, string Name)>? _choices;   // TVs found by the last search, when more than one answered

    public TvPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { App.Changed += Rebuild; Rebuild(); };
        Unloaded += (_, _) => App.Changed -= Rebuild;
    }

    void Show(string title, string message, InfoBarSeverity severity)
    {
        MessageBar.Title = title;
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.IsOpen = true;
    }

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && Details.IsAncestorOf(tb)) return;
        Details.Children.Clear();
        if (_choices is not null) ShowChoices(_choices);
        var tv = App.Config.Tv;
        if (tv is null)
        {
            var add = new Button { Content = "Set up a TV by address", Icon = Ui.Icon(SymbolRegular.Add24), Margin = new Thickness(0, 8, 0, 0) };
            add.Click += (_, _) => App.Update(c => c.Tv = new TvSettings());
            Details.Children.Add(add);
            return;
        }

        var card = new StackPanel();
        void Row(SymbolRegular icon, string title, string desc, FrameworkElement control, bool stacked = false)
        {
            var r = ProfilesPage.SettingRow(icon, title, desc, control, stacked);
            r.Margin = new Thickness(0, 6, 0, 6);
            card.Children.Add(r);
        }

        Row(SymbolRegular.Rename24, "Name", "Shown in Home Assistant and on Stream Deck.",
            TextField(tv.Name, "TV", v => App.Update(c => c.Tv!.Name = string.IsNullOrWhiteSpace(v) ? "TV" : v)));
        Row(SymbolRegular.Globe24, "Address", "The TV's IP address on your network, for example 192.168.1.50.",
            TextField(tv.Host, "IP address", v => App.Update(c => { c.Tv!.Host = v ?? ""; c.Tv.Mac ??= TvPower.LookupMac(v ?? ""); })));
        Row(SymbolRegular.PlugConnected24, "Network (MAC) address", "Needed to turn the TV on. Filled in automatically when the TV is on and the address is set.",
            TextField(tv.Mac, "aa:bb:cc:dd:ee:ff", v => App.Update(c => c.Tv!.Mac = v)));

        // The TV's screen, so a switch waits until it's there.
        List<MonitorInfo> monitors;
        try { monitors = DisplayManager.GetMonitors(); } catch { monitors = []; }
        var names = new List<string> { "Don't wait for a screen" };
        var ids = new List<string?> { null };
        foreach (var m in monitors) { names.Add(m.DisplayName); ids.Add(m.HardwareId); }
        if (tv.HardwareId is not null && !ids.Contains(tv.HardwareId)) { names.Add($"{tv.HardwareId} (not connected)"); ids.Add(tv.HardwareId); }
        var screen = new ComboBox { ItemsSource = names, SelectedIndex = Math.Max(0, ids.IndexOf(tv.HardwareId)), MinWidth = 300 };
        screen.SelectionChanged += (_, _) => { var i = screen.SelectedIndex; if (i >= 0) Dispatcher.BeginInvoke(() => App.Update(c => c.Tv!.HardwareId = ids[i])); };
        Row(SymbolRegular.Tv24, "The TV's screen", "After turning the TV on, switching waits until this screen appears.", screen);

        // Pairing (LG): needed to turn it off.
        var pairPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var pair = new Button { Content = string.IsNullOrEmpty(tv.ClientKey) ? "Pair" : "Pair again", Icon = Ui.Icon(SymbolRegular.Link24), IsEnabled = !_busy && tv.Host.Length > 0 };
        pair.Click += async (_, _) => await PairAsync();
        pairPanel.Children.Add(pair);
        Row(SymbolRegular.Link24, string.IsNullOrEmpty(tv.ClientKey) ? "Pair with the TV (LG)" : "Paired",
            string.IsNullOrEmpty(tv.ClientKey) ? "Lets the app turn an LG TV off. Click Pair, then accept the prompt on the TV with its remote." : "The app can turn this TV off. Pair again if it stops working.",
            pairPanel);

        // What "off" means.
        var offMode = new ComboBox { ItemsSource = new[] { "Standby (like the remote)", "Screen off only" }, SelectedIndex = tv.ScreenOffOnly ? 1 : 0, MinWidth = 300 };
        offMode.SelectionChanged += (_, _) =>
        {
            var screenOnly = offMode.SelectedIndex == 1;
            Dispatcher.BeginInvoke(() => App.Update(c => c.Tv!.OffMode = screenOnly ? "screen" : null));
        };
        Row(SymbolRegular.WeatherMoon24, "Turning off",
            "Screen off only keeps the TV on with a dark screen: it comes back instantly and sound keeps playing. Standby turns the whole TV off.",
            offMode);

        // Test.
        var test = new StackPanel { Orientation = Orientation.Horizontal };
        var on = new Button { Content = "Turn on", Icon = Ui.Icon(SymbolRegular.Power24), IsEnabled = App.TvConfigured && !_busy, Margin = new Thickness(0, 0, 8, 0) };
        on.Click += async (_, _) => await RunAsync(() => App.SetTvAsync(true, "settings"), "Sent the turn-on signal.");
        var off = new Button { Content = "Turn off", Icon = Ui.Icon(SymbolRegular.WeatherMoon24), IsEnabled = App.TvConfigured && !_busy && !string.IsNullOrEmpty(tv.ClientKey) };
        off.Click += async (_, _) => await RunAsync(() => App.SetTvAsync(false, "settings"), "Asked the TV to turn off.");
        test.Children.Add(on);
        test.Children.Add(off);
        Row(SymbolRegular.Play24, "Try it", App.TvIsOn switch { true => "The TV is on.", false => "The TV is off.", _ => "" }, test);

        var remove = new Button { Content = "Remove TV", Icon = Ui.Icon(SymbolRegular.Delete24), Appearance = ControlAppearance.Transparent };
        remove.Click += async (_, _) =>
        {
            if (await Dialogs.ConfirmAsync("Remove TV?", "Profiles stop turning it on and off. Its switch in Home Assistant is removed too.", "Remove", destructive: true))
                App.Update(c => { c.Tv = null; foreach (var p in c.Profiles) p.TvPower = null; });
        };
        Row(SymbolRegular.Delete24, "Remove", "Forget this TV and its pairing.", remove);

        Details.Children.Add(new Border { Child = card, Padding = new Thickness(16, 12, 8, 12), Margin = new Thickness(0, 12, 0, 0), CornerRadius = new CornerRadius(8) });
        ((Border)Details.Children[^1]).SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
    }

    static FrameworkElement TextField(string? value, string placeholder, Action<string?> save)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = value ?? "", PlaceholderText = placeholder, MinWidth = 300 };
        void Commit()
        {
            var v = string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
            if (v != (string.IsNullOrWhiteSpace(value) ? null : value!.Trim())) save(v);
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        return box;
    }

    async Task RunAsync(Func<Task> action, string done)
    {
        _busy = true; Rebuild();
        try { await action(); Show("", done, InfoBarSeverity.Success); }
        catch (Exception ex) { Show("Didn't work", ex.Message, InfoBarSeverity.Error); }
        finally { _busy = false; Rebuild(); }
    }

    async void Find_Click(object sender, RoutedEventArgs e)
    {
        FindButton.IsEnabled = false;
        Show("Looking for TVs…", "This takes a few seconds.", InfoBarSeverity.Informational);
        try
        {
            var found = await TvPower.FindLgTvsAsync(TimeSpan.FromSeconds(4));
            if (found.Count == 0) { Show("No LG TV found", "Make sure the TV is on and on the same network, or type its address.", InfoBarSeverity.Warning); return; }
            if (found.Count == 1) { await UseAsync(found[0].Host, found[0].Name); return; }
            MessageBar.IsOpen = false;
            _choices = found;
            Rebuild();
        }
        catch (Exception ex) { Show("Couldn't search", ex.Message, InfoBarSeverity.Error); }
        finally { FindButton.IsEnabled = true; }
    }

    /// <summary>Several TVs answered: one button each, above the details.</summary>
    void ShowChoices(List<(string Host, string Name)> found)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(Ui.Text("Which TV is connected to this PC?", "CardTitle"));
        foreach (var (host, name) in found.OrderBy(f => f.Name))
        {
            var b = new Button { Content = $"{name}   ({host})", Icon = Ui.Icon(SymbolRegular.Tv24), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += async (_, _) => { _choices = null; await UseAsync(host, name); };
            panel.Children.Add(b);
        }
        Details.Children.Add(panel);
    }

    async Task UseAsync(string host, string name)
    {
        var mac = await Task.Run(() => TvPower.LookupMac(host));
        App.Update(c =>
        {
            c.Tv ??= new TvSettings();
            if (c.Tv.Host != host) c.Tv.ProtectedClientKey = null;
            c.Tv.Host = host;
            c.Tv.Mac = mac ?? c.Tv.Mac;
            c.Tv.Name = name;
            c.Tv.HardwareId ??= GuessTvScreen();
        });
        Show($"Using {name}", $"At {host}. Now click Pair and accept the prompt on the TV.", InfoBarSeverity.Success);
    }

    /// <summary>An LG screen (hardware ID GSM…) that's at least 4K is almost certainly the TV.</summary>
    static string? GuessTvScreen()
    {
        try
        {
            var mons = DisplayManager.GetMonitors();
            return mons.FirstOrDefault(m => m.HardwareId.StartsWith("GSM", StringComparison.OrdinalIgnoreCase) && m.FriendlyName.Contains("TV", StringComparison.OrdinalIgnoreCase))?.HardwareId;
        }
        catch { return null; }
    }

    async Task PairAsync()
    {
        var host = App.Config.Tv?.Host;
        if (string.IsNullOrEmpty(host)) return;
        _busy = true; Rebuild();
        Show("Accept the prompt on your TV", "Use the TV remote to accept the connection request. Waiting up to a minute…", InfoBarSeverity.Informational);
        try
        {
            var key = await TvPower.PairLgAsync(host);
            App.Update(c => { c.Tv!.ClientKey = key; c.Tv.Mac ??= TvPower.LookupMac(host); });
            Show("Paired", "The app can now turn the TV off.", InfoBarSeverity.Success);
            Log.Info($"Paired with the TV at {host}.");
        }
        catch (Exception ex) { Show("Pairing didn't work", ex.Message, InfoBarSeverity.Error); Log.Warn("TV pairing: " + ex.Message); }
        finally { _busy = false; Rebuild(); }
    }
}
