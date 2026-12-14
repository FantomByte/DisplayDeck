using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using DisplayDeck.Display;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace DisplayDeck.UI.Pages;

public partial class VirtualDisplayPage : Page
{
    // Kept for the whole run, so opening the page again doesn't download the release again.
    static VddRelease? _latest;
    static string? _latestError;
    static bool _checking;

    bool _busy;
    VddDevice? _device;
    VddSettings? _edit;      // the screens section, as edited (saved with Apply)
    bool _dirty;

    public VirtualDisplayPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            Reload();
            if (_latest is null && !_checking) await CheckAsync(quiet: true);
        };
    }

    void Show(string title, string message, InfoBarSeverity severity)
    {
        MessageBar.Title = title;
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.IsOpen = true;
    }

    /// <summary>Read the driver state and settings from disk again, dropping unsaved edits.</summary>
    void Reload()
    {
        _device = VirtualDisplay.FindDevice();
        _edit = _device is null ? null : VirtualDisplay.ReadSettings();
        _dirty = false;
        Rebuild();
    }

    async Task CheckAsync(bool quiet)
    {
        _checking = true; Rebuild();
        try { _latest = await VirtualDisplay.GetLatestAsync(); _latestError = null; }
        catch (Exception ex)
        {
            _latestError = ex.Message;
            Log.Warn("Virtual display release check: " + ex.Message);
            if (!quiet) Show("Couldn't check for the driver", ex.Message, InfoBarSeverity.Warning);
        }
        finally { _checking = false; Rebuild(); }
    }

    bool UpdateAvailable => _device is not null && _latest is not null && (_device.DriverVersion is null || _latest.DriverVersion > _device.DriverVersion);

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && Details.IsAncestorOf(tb)) return;
        Details.Children.Clear();

        // ----- driver -----
        Details.Children.Add(Ui.Text("Driver", "SectionHeader"));
        var card = Card();
        string title, desc;
        if (_device is null)
        {
            title = "Not installed";
            desc = _latest is not null ? $"Install downloads version {_latest.Tag} (about 200 KB). Windows asks for permission, once."
                 : _checking ? "Looking up the latest version…"
                 : _latestError is not null ? "Couldn't reach GitHub: " + _latestError : "";
        }
        else
        {
            title = _device.Disabled ? "Installed, but turned off in Device Manager" : VirtualDisplay.IsRunning() ? "Installed and running" : "Installed";
            desc = $"Driver {_device.DriverVersion?.ToString() ?? "version unknown"}" + (_device.DriverDate is { } d ? $" from {d:MMMM yyyy}" : "") + ". ";
            desc += _checking ? "Checking for a newer one…"
                  : UpdateAvailable ? $"Version {_latest!.Tag} is available."
                  : _latest is not null ? "This is the latest version."
                  : _latestError is not null ? "Couldn't check for a newer one." : "";
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (_device is null)
        {
            var install = new Button { Content = "Install", Icon = Ui.Icon(SymbolRegular.ArrowDownload24), Appearance = ControlAppearance.Primary, IsEnabled = !_busy && _latest is not null };
            install.Click += async (_, _) => await InstallAsync();
            buttons.Children.Add(install);
        }
        else if (UpdateAvailable)
        {
            var update = new Button { Content = $"Update to {_latest!.Tag}", Icon = Ui.Icon(SymbolRegular.ArrowSync24), Appearance = ControlAppearance.Primary, IsEnabled = !_busy };
            update.Click += async (_, _) => await InstallAsync();
            buttons.Children.Add(update);
        }
        if (_latest is null || _device is not null)
        {
            var check = new Button { Content = "Check again", Icon = Ui.Icon(SymbolRegular.ArrowClockwise24), IsEnabled = !_busy && !_checking, Margin = new Thickness(8, 0, 0, 0) };
            check.Click += async (_, _) => { _latest = null; await CheckAsync(quiet: false); };
            buttons.Children.Add(check);
        }
        Row(card, SymbolRegular.DesktopMac24, title, desc, buttons);

        if (_device is not null)
        {
            var remove = new Button { Content = "Remove", Icon = Ui.Icon(SymbolRegular.Delete24), Appearance = ControlAppearance.Transparent, IsEnabled = !_busy };
            remove.Click += async (_, _) => await RemoveAsync();
            Row(card, SymbolRegular.Delete24, "Remove the driver", "Removes the virtual screens from Windows. Profiles that use one stop working until it's installed again.", remove);
        }
        Details.Children.Add(Wrap(card));

        // ----- screens -----
        if (_device is null) return;
        Details.Children.Add(Ui.Text("Virtual screens", "SectionHeader"));
        var screens = Card();
        if (_edit is null)
        {
            Row(screens, SymbolRegular.Warning24, "Settings file not found",
                $"The driver reads its settings from {VirtualDisplay.SettingsPath}. Installing the driver again from here creates it.", new Border());
            Details.Children.Add(Wrap(screens));
            return;
        }

        var counts = Enumerable.Range(1, 4).ToList();
        if (!counts.Contains(_edit.Count)) counts.Add(_edit.Count);
        var count = new ComboBox { ItemsSource = counts, SelectedItem = _edit.Count, MinWidth = 120 };
        count.SelectionChanged += (_, _) => { if (count.SelectedItem is int n && n != _edit.Count) { _edit.Count = n; Changed(); } };
        Row(screens, SymbolRegular.Copy24, "Number of screens", "How many virtual screens Windows sees. Most people need one.", count);

        // Resolutions: one chip each, plus a box to add one.
        var res = new WrapPanel { MaxWidth = 460 };
        foreach (var r in _edit.Resolutions.ToList())
        {
            var chip = new Button { Content = $"{r.Width} × {r.Height}", Icon = Ui.Icon(SymbolRegular.Dismiss16), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Remove", IsEnabled = _edit.Resolutions.Count > 1 };
            chip.Click += (_, _) => { _edit.Resolutions.Remove(r); Changed(); };
            res.Children.Add(chip);
        }
        var addBox = new Wpf.Ui.Controls.TextBox { PlaceholderText = "e.g. 2560 x 1600", MinWidth = 160, Margin = new Thickness(0, 0, 6, 6) };
        var add = new Button { Content = "Add", Icon = Ui.Icon(SymbolRegular.Add24), Margin = new Thickness(0, 0, 6, 6) };
        void AddResolution()
        {
            var m = Regex.Match(addBox.Text, @"^\s*(\d{3,5})\s*[x×*, ]\s*(\d{3,5})\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) { Show("Type a resolution", "Width and height, for example 2560 x 1600.", InfoBarSeverity.Warning); return; }
            int w = int.Parse(m.Groups[1].Value), h = int.Parse(m.Groups[2].Value);
            if (w < 640 || h < 480 || w > 7680 || h > 4320) { Show("That resolution is out of range", "Use 640 × 480 up to 7680 × 4320.", InfoBarSeverity.Warning); return; }
            if (!_edit.Resolutions.Any(x => x.Width == w && x.Height == h)) _edit.Resolutions.Add((w, h, _edit.RefreshRates.FirstOrDefault(60)));
            addBox.Text = "";
            Changed();
        }
        add.Click += (_, _) => AddResolution();
        addBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; AddResolution(); } };
        res.Children.Add(addBox);
        res.Children.Add(add);
        Row(screens, SymbolRegular.ResizeLarge24, "Resolutions", "The sizes Windows offers for the virtual screens. Match the device you stream to, for example a phone, tablet or TV.", res, stacked: true);

        var rates = new Wpf.Ui.Controls.TextBox { Text = string.Join(", ", _edit.RefreshRates), PlaceholderText = "60, 120", MinWidth = 220 };
        void CommitRates()
        {
            var list = Regex.Matches(rates.Text, @"\d{2,3}").Select(m => int.Parse(m.Value)).Where(v => v is >= 24 and <= 500).Distinct().Order().ToList();
            if (list.Count == 0) { Show("Add at least one refresh rate", "For example 60, 120.", InfoBarSeverity.Warning); return; }
            if (list.SequenceEqual(_edit.RefreshRates)) return;
            _edit.RefreshRates.Clear(); _edit.RefreshRates.AddRange(list);
            Changed();
        }
        rates.LostKeyboardFocus += (_, _) => CommitRates();
        rates.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) CommitRates(); };
        Row(screens, SymbolRegular.TopSpeed24, "Refresh rates", "Offered at every resolution, in Hz, separated by commas.", rates);

        var apply = new Button { Content = "Apply", Icon = Ui.Icon(SymbolRegular.Checkmark24), Appearance = ControlAppearance.Primary, IsEnabled = _dirty && !_busy };
        apply.Click += (_, _) => Apply();
        var undo = new Button { Content = "Undo changes", Appearance = ControlAppearance.Transparent, IsEnabled = _dirty && !_busy, Margin = new Thickness(8, 0, 0, 0) };
        undo.Click += (_, _) => Reload();
        var applyRow = new StackPanel { Orientation = Orientation.Horizontal };
        applyRow.Children.Add(apply); applyRow.Children.Add(undo);
        Row(screens, SymbolRegular.Save24, _dirty ? "You have unsaved changes" : "Saved",
            "Apply restarts the virtual display, so its screens flicker off for a moment. A profile adds the resolution it needs by itself when you switch to it.", applyRow);
        Details.Children.Add(Wrap(screens));
    }

    void Changed() { _dirty = true; Rebuild(); }

    void Apply()
    {
        if (_edit is null) return;
        try
        {
            if (VirtualDisplay.WriteSettings(_edit) && VirtualDisplay.IsRunning()) VirtualDisplay.Reload();
            Show("Saved", "The virtual display picked up the new settings.", InfoBarSeverity.Success);
            Reload();
        }
        catch (Exception ex) { Show("Couldn't save", ex.Message, InfoBarSeverity.Error); }
    }

    async Task InstallAsync()
    {
        if (_latest is null) return;
        bool update = _device is not null;
        _busy = true; Rebuild();
        Show(update ? "Updating…" : "Installing…", "Windows asks for permission to install a driver. Your screens may flicker.", InfoBarSeverity.Informational);
        try
        {
            await VirtualDisplay.InstallAsync(_latest);
            await Task.Delay(1500);
            Show(update ? "Updated" : "Installed",
                update ? $"The virtual display driver is now version {_latest.Tag}."
                       : "Windows now has a virtual screen. Turn it on in Windows display settings or in a profile, then save the profile from the current layout.",
                InfoBarSeverity.Success);
        }
        catch (Exception ex) { Show(update ? "Couldn't update" : "Couldn't install", ex.Message, InfoBarSeverity.Error); }
        finally { _busy = false; Reload(); }
    }

    async Task RemoveAsync()
    {
        if (!await Dialogs.ConfirmAsync("Remove the virtual display driver?",
            "Its screens disappear from Windows, and profiles that use one stop working until it's installed again. Windows asks for permission.", "Remove", destructive: true)) return;
        _busy = true; Rebuild();
        try
        {
            await VirtualDisplay.RemoveAsync();
            Show("Removed", $"The driver is gone. Its settings stay in {VirtualDisplay.SettingsFolder}, in case you install it again.", InfoBarSeverity.Success);
        }
        catch (Exception ex) { Show("Couldn't remove it", ex.Message, InfoBarSeverity.Error); }
        finally { _busy = false; Reload(); }
    }

    static StackPanel Card() => new();

    static void Row(StackPanel card, SymbolRegular icon, string title, string desc, FrameworkElement control, bool stacked = false)
    {
        var r = ProfilesPage.SettingRow(icon, title, desc, control, stacked);
        r.Margin = new Thickness(0, 6, 0, 6);
        card.Children.Add(r);
    }

    static Border Wrap(StackPanel card)
    {
        var b = new Border { Child = card, Padding = new Thickness(16, 12, 8, 12), Margin = new Thickness(0, 4, 0, 0), CornerRadius = new CornerRadius(8) };
        b.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        return b;
    }

    void Project_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(VirtualDisplay.ProjectUrl) { UseShellExecute = true });
}
