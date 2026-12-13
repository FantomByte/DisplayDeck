using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>Small builders for Windows 11 settings-style content created in code.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, string style)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, style);
        return t;
    }

    /// <summary>Title + secondary description, the standard left side of a settings card.</summary>
    public static StackPanel TitleAndDescription(string title, string? description)
    {
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Text(title, "CardTitle"));
        if (!string.IsNullOrWhiteSpace(description)) s.Children.Add(Text(description, "CardDescription"));
        return s;
    }

    public static SymbolIcon Icon(SymbolRegular symbol, bool filled = false) => new() { Symbol = symbol, Filled = filled };

    /// <summary>Accent-coloured pill, e.g. "Active".</summary>
    public static Border Pill(string text, bool accent = true)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold };
        var b = new Border { Child = tb, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        b.SetResourceReference(Border.BackgroundProperty, accent ? "AccentFillColorDefaultBrush" : "ControlFillColorSecondaryBrush");
        tb.SetResourceReference(TextBlock.ForegroundProperty, accent ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        return b;
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
}
