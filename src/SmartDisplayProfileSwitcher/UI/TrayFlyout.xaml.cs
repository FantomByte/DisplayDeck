using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SmartDisplayProfileSwitcher.Config;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>Quick-switch panel that opens above the notification area, like Windows 11's own tray flyouts.</summary>
public partial class TrayFlyout : FluentWindow
{
    static AppController App => AppController.Instance!;
    bool _closing;

    public TrayFlyout()
    {
        InitializeComponent();
        SystemThemeWatcher.Watch(this, WindowBackdropType.Acrylic, true);
        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) SafeClose(); };
        App.Changed += Rebuild;
        Closed += (_, _) => App.Changed -= Rebuild;
        Rebuild();
    }

    void SafeClose() { if (_closing) return; _closing = true; Close(); }

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        var current = App.Config.Profiles.FirstOrDefault(p => p.Id == App.CurrentProfileId);
        CurrentText.Text = App.SwitchingToId is { } s ? $"Switching to {App.Config.Find(s)?.Name}…"
            : current is null ? "Current layout doesn't match a profile" : $"Active: {current.Name}";
        ProfileList.Children.Clear();
        foreach (var p in App.Config.Profiles) ProfileList.Children.Add(Row(p));
    }

    FrameworkElement Row(Profile p)
    {
        bool active = p.Id == App.CurrentProfileId;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = Ui.Icon(active ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Desktop24, filled: active);
        icon.FontSize = 20;
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        if (active) icon.SetResourceReference(ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(icon);

        var name = new TextBlock { Text = p.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        if (!string.IsNullOrWhiteSpace(p.Hotkey))
        {
            var hk = new TextBlock { Text = p.Hotkey, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            hk.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            Grid.SetColumn(hk, 2);
            grid.Children.Add(hk);
        }

        var btn = new Button
        {
            Content = grid,
            Appearance = ControlAppearance.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 1, 0, 1),
            BorderThickness = new Thickness(0),
        };
        if (active) btn.SetResourceReference(BackgroundProperty, "SubtleFillColorSecondaryBrush");
        btn.Click += (_, _) => { _ = App.SwitchAsync(p.Id, "tray"); SafeClose(); };
        return btn;
    }

    void SaveLayout_Click(object sender, RoutedEventArgs e) { SafeClose(); App.OpenSettings(typeof(Pages.ProfilesPage), promptNewProfile: true); }
    void Settings_Click(object sender, RoutedEventArgs e) { SafeClose(); App.OpenSettings(); }

    // ---------- placement ----------

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    /// <summary>Shows the flyout in the corner next to the taskbar on the monitor where the tray icon was clicked.</summary>
    public void ShowNearTray()
    {
        Opacity = 0;
        Show();
        UpdateLayout();
        var hwnd = new WindowInteropHelper(this).Handle;
        GetCursorPos(out var cursor);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromPoint(cursor, 2), ref mi);
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        int gap = (int)(12 * dpi.DpiScaleX);
        var work = mi.rcWork; var mon = mi.rcMonitor;

        int x = work.R - w - gap, y = work.B - h - gap;                       // taskbar at the bottom (default)
        if (work.T > mon.T) y = work.T + gap;                                // taskbar at the top
        if (work.L > mon.L) x = work.L + gap;                                // taskbar on the left
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004);        // SWP_NOSIZE | SWP_NOZORDER
        Opacity = 1;
        Activate();
        SetForegroundWindow(hwnd);
    }
}
