using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SmartDisplayProfileSwitcher.Hotkeys;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>Fluent content dialogs hosted in the Settings window.</summary>
internal static class Dialogs
{
    static ContentDialog New(string title, object content, string primary, string close = "Cancel") => new(SettingsWindow.Current!.Dialogs)
    {
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = close,
        DefaultButton = ContentDialogButton.Primary,
        DialogMaxWidth = 520,
    };

    public static async Task<string?> AskTextAsync(string title, string label, string initial, string primary)
    {
        var box = new TextBox { Text = initial, PlaceholderText = label, MinWidth = 380 };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        panel.Children.Add(box);
        var d = New(title, panel, primary);
        d.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) d.Hide(ContentDialogResult.Primary); };
        var r = await d.ShowAsync();
        return r == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    public static async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive = false)
    {
        var d = New(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, primary);
        if (destructive) d.PrimaryButtonAppearance = ControlAppearance.Danger;
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Two choices plus Cancel: returns 1 for primary, 2 for secondary, 0 for Cancel.</summary>
    public static async Task<int> ChooseAsync(string title, string message, string primary, string secondary)
    {
        var d = New(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, primary);
        d.SecondaryButtonText = secondary;
        d.IsSecondaryButtonEnabled = true;
        return await d.ShowAsync() switch { ContentDialogResult.Primary => 1, ContentDialogResult.Secondary => 2, _ => 0 };
    }

    public static Task AlertAsync(string title, string message)
    {
        var d = New(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, "OK", "");
        d.CloseButtonText = "";
        return d.ShowAsync();
    }

    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    static bool WinDown => (GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0;

    /// <summary>Returns (true, combo) on Save, (true, null) on Remove, (false, _) on Cancel.</summary>
    public static async Task<(bool ok, string? hotkey)> CaptureHotkeyAsync(string profileName, string? current)
    {
        string? value = current;
        var keys = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 16), MinHeight = 44 };
        void Render()
        {
            keys.Children.Clear();
            if (string.IsNullOrEmpty(value))
            {
                keys.Children.Add(new TextBlock { Text = "Press a key combination", FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"] });
                return;
            }
            foreach (var part in value.Split('+'))
                keys.Children.Add(KeyCap(part));
        }
        Render();

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = $"Press the keys you want to use to switch to \"{profileName}\". Use at least one of Ctrl, Alt, Shift or Win, plus another key.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        panel.Children.Add(new Border
        {
            Child = keys,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["ControlFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 16, 0, 0),
        });

        var d = New("Set hotkey", panel, "Save");
        d.SecondaryButtonText = "Remove hotkey";
        d.PreviewKeyDown += (s, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) return;      // let Esc cancel
            if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) return;       // let Enter save
            e.Handled = true;
            var text = HotkeyManager.Format(key, Keyboard.Modifiers, WinDown);
            if (text is not null && HotkeyManager.TryParse(text, out _, out _, out _)) { value = text; Render(); }
        };
        var r = await d.ShowAsync();
        return r switch
        {
            ContentDialogResult.Primary => (true, value),
            ContentDialogResult.Secondary => (true, null),
            _ => (false, null),
        };
    }

    /// <summary>A small keyboard-key chip, as used in Windows for shortcuts.</summary>
    public static Border KeyCap(string text, double fontSize = 14) => new()
    {
        Child = new TextBlock { Text = text, FontSize = fontSize, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] },
        Padding = new Thickness(fontSize * 0.7, fontSize * 0.3, fontSize * 0.7, fontSize * 0.3),
        Margin = new Thickness(3),
        CornerRadius = new CornerRadius(4),
        Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
        BorderBrush = (Brush)Application.Current.Resources["ControlStrongStrokeColorDefaultBrush"],
        BorderThickness = new Thickness(1, 1, 1, 2),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
