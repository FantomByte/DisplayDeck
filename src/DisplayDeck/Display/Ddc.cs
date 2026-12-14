using System.Runtime.InteropServices;

namespace DisplayDeck.Display;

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

    /// <summary>Names for every MCCS input code a monitor may list.</summary>
    static readonly Dictionary<int, string> AllNames = new()
    {
        [0x01] = "VGA 1", [0x02] = "VGA 2", [0x03] = "DVI 1", [0x04] = "DVI 2", [0x05] = "Composite 1", [0x06] = "Composite 2",
        [0x07] = "S-Video 1", [0x08] = "S-Video 2", [0x09] = "Tuner 1", [0x0A] = "Tuner 2", [0x0B] = "Tuner 3",
        [0x0C] = "Component 1", [0x0D] = "Component 2", [0x0E] = "Component 3",
        [0x0F] = "DisplayPort 1", [0x10] = "DisplayPort 2", [0x11] = "HDMI 1", [0x12] = "HDMI 2", [0x1B] = "USB-C",
    };

    public static string InputName(int code) => AllNames.GetValueOrDefault(code) ?? $"Input 0x{code:X2}";

    /// <summary>The input a screen shows now, or null if it doesn't answer. Only the low byte counts; some monitors put other bits in the rest.</summary>
    public static int? GetInput(string gdiName) => Get(gdiName, InputSource) is { } v && (v.current & 0xFF) != 0 ? (int)(v.current & 0xFF) : null;

    /// <summary>The monitor's DDC/CI capabilities string, e.g. "(prot(monitor)type(LCD)vcp(10 12 60(0F 11 12))…)". Slow: about a second.</summary>
    public static string? GetCapabilities(string gdiName)
    {
        string? caps = null;
        WithMonitor(gdiName, h =>
        {
            if (!GetCapabilitiesStringLength(h, out uint len) || len == 0 || len > 65536) return;
            var buf = new System.Text.StringBuilder((int)len);
            if (CapabilitiesRequestAndCapabilitiesReply(h, buf, len)) caps = buf.ToString();
        });
        return caps;
    }

    /// <summary>The input codes listed for VCP 60 in a capabilities string; empty if it doesn't list them.</summary>
    public static List<int> ParseInputs(string? caps)
    {
        var list = new List<int>();
        if (string.IsNullOrEmpty(caps)) return list;
        // Find "vcp(" (not "vcpname("), then "60(" at the top level of its list.
        var m = System.Text.RegularExpressions.Regex.Match(caps, @"(?<![a-z_])vcp\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return list;
        int i = m.Index + m.Length, depth = 0;
        for (; i < caps.Length; i++)
        {
            char c = caps[i];
            if (c == '(') depth++;
            else if (c == ')') { if (depth == 0) break; depth--; }
            else if (depth == 0 && (c == '6') && i + 2 < caps.Length && caps[i + 1] == '0' && caps[i + 2] == '('
                     && (i == 0 || !Uri.IsHexDigit(caps[i - 1])))
            {
                int end = caps.IndexOf(')', i + 3);
                if (end < 0) break;
                // Usually "0F 11 12"; a few monitors leave out the spaces ("0F1112").
                foreach (var tok in caps[(i + 3)..end].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    for (int k = 0; k + 1 < tok.Length + (tok.Length % 2); k += 2)
                        if (int.TryParse(tok.Length <= 2 ? tok : tok.Substring(k, Math.Min(2, tok.Length - k)), System.Globalization.NumberStyles.HexNumber, null, out var code)
                            && code is > 0 and < 0x100 && !list.Contains(code))
                            list.Add(code);
                break;
            }
        }
        return list;
    }

    /// <summary>An input code from "17", "0x11", "11h" or a name such as "HDMI 1"; null if it isn't one.</summary>
    public static int? ParseInput(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out var hx)) return hx;
        if (int.TryParse(s, out var dec)) return dec;
        foreach (var (code, name) in AllNames)
            if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase) || string.Equals(name.Replace(" ", ""), s.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) return code;
        return null;
    }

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
    [DllImport("dxva2.dll")] static extern bool GetCapabilitiesStringLength(IntPtr monitor, out uint length);
    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr monitor, System.Text.StringBuilder caps, uint length);
}
