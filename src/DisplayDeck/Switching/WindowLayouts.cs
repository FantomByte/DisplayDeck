using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DisplayDeck.Switching;

/// <summary>
/// Remembers where open windows were while a profile was active and puts them back when switching to it again.
/// Turning screens off makes Windows pile their windows onto the screens that are left; this undoes that.
/// Positions are kept in memory per window handle, so they last as long as the windows (and this app) stay open.
/// </summary>
public static class WindowLayouts
{
    sealed record Saved(IntPtr Hwnd, string Title, WINDOWPLACEMENT Placement);
    static readonly Dictionary<string, List<Saved>> ByProfile = new(StringComparer.OrdinalIgnoreCase);
    static readonly int OwnPid = Environment.ProcessId;

    public static void Save(string profileId)
    {
        try
        {
            var list = Capture();
            ByProfile[profileId] = list;
            Log.Info($"Remembered {list.Count} window position(s) for '{profileId}'.");
        }
        catch (Exception ex) { Log.Warn("Couldn't read window positions: " + ex.Message); }
    }

    public static bool Has(string profileId) => ByProfile.ContainsKey(profileId);

    /// <summary>Moves every still-open window back to where it was. Returns how many windows moved.</summary>
    public static int Restore(string profileId)
    {
        if (!ByProfile.TryGetValue(profileId, out var saved)) return 0;
        int moved = 0;
        // Saved top to bottom; restore bottom first so the window that was on top ends on top.
        for (int i = saved.Count - 1; i >= 0; i--)
        {
            var s = saved[i];
            if (!IsWindow(s.Hwnd) || !IsWindowVisible(s.Hwnd)) continue;
            var now = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (!GetWindowPlacement(s.Hwnd, ref now)) continue;
            var want = s.Placement;
            if (now.showCmd == want.showCmd && now.rcNormalPosition.Equals(want.rcNormalPosition) && WindowRectMatches(s.Hwnd, want)) continue;
            try
            {
                bool max = want.showCmd == SW_SHOWMAXIMIZED;
                bool min = want.showCmd == SW_SHOWMINIMIZED;
                // Restore to the normal rectangle first (on the right screen), without stealing focus,
                // then maximize or minimize there.
                if (now.showCmd == SW_SHOWMAXIMIZED) ShowWindow(s.Hwnd, SW_SHOWNOACTIVATE);
                var p = want;
                p.length = Marshal.SizeOf<WINDOWPLACEMENT>();
                p.showCmd = min ? SW_SHOWMINNOACTIVE : SW_SHOWNOACTIVATE;
                p.flags = 0;
                SetWindowPlacement(s.Hwnd, ref p);
                if (max) ShowWindow(s.Hwnd, SW_SHOWMAXIMIZED);
                moved++;
            }
            catch (Exception ex) { Log.Warn($"Couldn't move window '{s.Title}': {ex.Message}"); }
        }
        if (moved > 0) Log.Info($"Moved {moved} window(s) back to where they were in '{profileId}'.");
        return moved;
    }

    static bool WindowRectMatches(IntPtr h, WINDOWPLACEMENT want)
    {
        if (want.showCmd != SW_SHOWMAXIMIZED) return true;
        // A maximized window can be maximized on the wrong screen: compare the screen it's on.
        var mNow = MonitorFromWindow(h, 2);
        var r = want.rcNormalPosition;
        var mWant = MonitorFromRect(ref r, 2);
        return mNow == mWant;
    }

    static List<Saved> Capture()
    {
        var list = new List<Saved>();
        EnumWindows((h, _) =>
        {
            if (!IsCandidate(h, out var title)) return true;
            var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            if (GetWindowPlacement(h, ref p)) list.Add(new Saved(h, title, p));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
        { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow" };

    /// <summary>A normal top-level window of another program, with a title, that the user can see.</summary>
    internal static bool IsCandidate(IntPtr h, out string title)
    {
        title = "";
        if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;
        var ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0) return false;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        GetWindowThreadProcessId(h, out var pid);
        if (pid == OwnPid) return false;
        var cls = new StringBuilder(256);
        GetClassName(h, cls, cls.Capacity);
        if (ShellClasses.Contains(cls.ToString())) return false;
        int len = GetWindowTextLength(h);
        if (len == 0) return false;
        var sb = new StringBuilder(len + 1);
        GetWindowText(h, sb, sb.Capacity);
        title = sb.ToString();
        return true;
    }

    // ---------- native ----------

    const int SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
    const int GW_OWNER = 4, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    const long WS_EX_TOOLWINDOW = 0x80;

    [StructLayout(LayoutKind.Sequential)] public record struct POINT(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] public record struct RECT(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, int flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
