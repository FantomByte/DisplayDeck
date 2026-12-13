using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>
/// Monochrome tray icon drawn from the Segoe Fluent Icons font, like Windows 11's own tray icons:
/// white on a dark taskbar, black on a light one. Redrawn when the theme changes.
/// </summary>
internal static class TrayIcon
{
    const string Glyph = "";   // "TVMonitor"

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    public static Icon Create()
    {
        bool lightTaskbar = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is int v && v == 1;
        var color = lightTaskbar ? Color.FromArgb(28, 28, 28) : Color.White;
        int size = Math.Max(16, (int)Math.Round(16 * GetDpiScale())) ;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = PickFont(size * 0.78f);
            using var brush = new SolidBrush(color);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Glyph, font, brush, new RectangleF(0, 0, size, size + size * 0.06f), fmt);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }

    static Font PickFont(float px)
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
        {
            var f = new Font(name, px, GraphicsUnit.Pixel);
            if (f.Name == name) return f;
            f.Dispose();
        }
        return new Font(FontFamily.GenericSansSerif, px, GraphicsUnit.Pixel);
    }

    [DllImport("user32.dll")] static extern uint GetDpiForSystem();
    static double GetDpiScale() { try { return GetDpiForSystem() / 96.0; } catch { return 1; } }
}
