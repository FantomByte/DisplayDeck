using System.Runtime.InteropServices;

namespace SmartDisplayProfileSwitcher.Display;

/// <summary>
/// Monitor controls over DDC/CI (the same channel as the monitor's own buttons): brightness and input source.
/// Works only for screens that are on in Windows and have DDC/CI enabled in their on-screen menu.
/// </summary>
public static class Ddc
{
    public const byte Brightness = 0x10, InputSource = 0x60;

    /// <summary>Standard MCCS input codes. Some monitors use their own codes; those can be set in config.json.</summary>
    public static readonly (int Code, string Name)[] Inputs =
    [
        (0x0F, "DisplayPort 1"), (0x10, "DisplayPort 2"), (0x11, "HDMI 1"), (0x12, "HDMI 2"), (0x1B, "USB-C"),
    ];

    public static string InputName(int code) => Inputs.FirstOrDefault(i => i.Code == code).Name ?? $"Input 0x{code:X2}";

    /// <summary>Reads a VCP value and its maximum from the screen shown as <paramref name="gdiName"/> (\\.\DISPLAYn).</summary>
    public static (uint current, uint max)? Get(string gdiName, byte code)
    {
        (uint, uint)? result = null;
        WithMonitor(gdiName, h =>
        {
            if (GetVCPFeatureAndVCPFeatureReply(h, code, IntPtr.Zero, out var cur, out var max)) result = (cur, max);
        });
        return result;
    }

    public static bool Set(string gdiName, byte code, uint value)
    {
        bool ok = false;
        WithMonitor(gdiName, h => ok = SetVCPFeature(h, code, value));
        return ok;
    }

    /// <summary>Sets brightness in percent of the screen's own maximum.</summary>
    public static bool SetBrightnessPercent(string gdiName, int percent)
    {
        var cur = Get(gdiName, Brightness);
        uint max = cur is { max: > 0 } c ? c.max : 100;
        uint value = (uint)Math.Round(max * Math.Clamp(percent, 0, 100) / 100.0);
        if (cur?.current == value) return true;
        return Set(gdiName, Brightness, value);
    }

    public static int? GetBrightnessPercent(string gdiName) =>
        Get(gdiName, Brightness) is { max: > 0 } c ? (int)Math.Round(c.current * 100.0 / c.max) : null;

    static void WithMonitor(string gdiName, Action<IntPtr> action)
    {
        IntPtr hmon = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi) && string.Equals(mi.szDevice, gdiName, StringComparison.OrdinalIgnoreCase)) { hmon = h; return false; }
            return true;
        }, IntPtr.Zero);
        if (hmon == IntPtr.Zero) return;
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) || n == 0) return;
        var arr = new PHYSICAL_MONITOR[n];
        if (!GetPhysicalMonitorsFromHMONITOR(hmon, n, arr)) return;
        try { action(arr[0].hPhysicalMonitor); }
        finally { DestroyPhysicalMonitors(n, arr); }
    }

    // ---------- native ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR { public IntPtr hPhysicalMonitor; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string description; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public int l1, t1, r1, b1, l2, t2, r2, b2;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, IntPtr type, out uint current, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}
