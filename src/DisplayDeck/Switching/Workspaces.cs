using System.Diagnostics;
using System.Runtime.InteropServices;
using DisplayDeck.Config;
using DisplayDeck.Display;

namespace DisplayDeck.Switching;

/// <summary>
/// Opens a workspace: starts each program that isn't running yet and moves its window to the chosen screen and place.
/// Coordinates are physical pixels (the app is per-monitor DPI aware).
/// </summary>
public static class Workspaces
{
    public static readonly (string Key, string Name)[] Placements =
    [
        ("Maximized", "Maximized"), ("Left", "Left half"), ("Right", "Right half"), ("Top", "Top half"), ("Bottom", "Bottom half"),
        ("LeftThird", "Left third"), ("CenterThird", "Middle third"), ("RightThird", "Right third"),
        ("LeftTwoThirds", "Left two thirds"), ("RightTwoThirds", "Right two thirds"), ("Center", "Centered"), ("Custom", "As captured"),
    ];

    public static string PlacementName(string key) => Placements.FirstOrDefault(p => p.Key == key).Name ?? key;

    /// <summary>Opens every program of the workspace and places its window. Returns how many windows were placed.</summary>
    public static async Task<int> OpenAsync(Workspace w)
    {
        Log.Info($"Opening workspace '{w.Name}' ({w.Apps.Count} program(s)).");
        var results = await Task.WhenAll(w.Apps.Select(a => OpenAppAsync(a, w.Name)));
        int placed = results.Count(r => r);
        Log.Info($"Workspace '{w.Name}': placed {placed} of {w.Apps.Count} window(s).");
        return placed;
    }

    static async Task<bool> OpenAppAsync(WorkspaceApp app, string workspace)
    {
        var name = app.EffectiveProcessName;
        try
        {
            var hwnd = FindWindow(name, app.TitleContains);
            bool started = false;
            if (hwnd == IntPtr.Zero)
            {
                if (string.IsNullOrWhiteSpace(app.Command)) { Log.Warn($"Workspace '{workspace}': {name} isn't running and has no program to start."); return false; }
                Process.Start(ProgramRunner.Parse(app.Command))?.Dispose();
                started = true;
                if (name.Length == 0) return false;   // a URL or shortcut: nothing to find afterwards
                for (int i = 0; i < 60 && hwnd == IntPtr.Zero; i++) { await Task.Delay(500); hwnd = FindWindow(name, app.TitleContains); }
                if (hwnd == IntPtr.Zero) { Log.Warn($"Workspace '{workspace}': started {name}, but no window appeared within 30 seconds."); return false; }
                await Task.Delay(800);   // let it finish sizing itself before moving it
            }
            if (!Place(hwnd, app)) return false;
            if (started) { await Task.Delay(2000); if (IsWindow(hwnd)) Place(hwnd, app); }   // some programs move themselves once loaded
            return true;
        }
        catch (Exception ex) { Log.Warn($"Workspace '{workspace}': couldn't open {name}: {ex.Message}"); return false; }
    }

    /// <summary>The first normal window of a process, optionally with a title containing some text.</summary>
    static IntPtr FindWindow(string processName, string? titleContains)
    {
        if (processName.Length == 0) return IntPtr.Zero;
        var pids = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName(processName)) { pids.Add(p.Id); p.Dispose(); }
        if (pids.Count == 0) return IntPtr.Zero;
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid) || !WindowLayouts.IsCandidate(h, out var title)) return true;
            if (!string.IsNullOrWhiteSpace(titleContains) && !title.Contains(titleContains, StringComparison.OrdinalIgnoreCase)) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Moves a window to its screen and place. False if the screen isn't on.</summary>
    static bool Place(IntPtr h, WorkspaceApp app)
    {
        var work = WorkArea(app.Screen, h);
        if (work is null) { Log.Warn($"Workspace: screen {app.ScreenName ?? app.Screen} isn't on, so {app.EffectiveProcessName} stays where it is."); return false; }
        var r = work.Value;
        int W = r.Right - r.Left, H = r.Bottom - r.Top;
        (int x, int y, int w, int h) target = app.Placement switch
        {
            "Left" => (0, 0, W / 2, H),
            "Right" => (W - W / 2, 0, W / 2, H),
            "Top" => (0, 0, W, H / 2),
            "Bottom" => (0, H - H / 2, W, H / 2),
            "LeftThird" => (0, 0, W / 3, H),
            "CenterThird" => (W / 3, 0, W / 3, H),
            "RightThird" => (W - W / 3, 0, W / 3, H),
            "LeftTwoThirds" => (0, 0, W * 2 / 3, H),
            "RightTwoThirds" => (W - W * 2 / 3, 0, W * 2 / 3, H),
            "Center" => (W / 6, H / 8, W * 2 / 3, H * 3 / 4),
            "Custom" => ((int)(W * app.X / 100), (int)(H * app.Y / 100), (int)(W * app.Width / 100), (int)(H * app.Height / 100)),
            _ => (W / 8, H / 8, W * 3 / 4, H * 3 / 4),   // maximized: a normal size on that screen first
        };
        target.x += r.Left; target.y += r.Top;

        if (IsZoomed(h) || IsIconic(h)) ShowWindow(h, SW_RESTORE);
        // Windows 10/11 windows have an invisible resize border; widen the rectangle so the visible edges line up.
        int bl = 0, bt = 0, br = 0, bb = 0;
        if (GetWindowRect(h, out var wr) && DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var fr, Marshal.SizeOf<RECT>()) == 0)
        { bl = fr.Left - wr.Left; bt = fr.Top - wr.Top; br = wr.Right - fr.Right; bb = wr.Bottom - fr.Bottom; }
        SetWindowPos(h, IntPtr.Zero, target.x - bl, target.y - bt, target.w + bl + br, target.h + bt + bb, SWP_NOZORDER | SWP_NOACTIVATE);
        if (app.Placement == "Maximized") ShowWindow(h, SW_MAXIMIZE);
        return true;
    }

    /// <summary>Work area (screen minus taskbar) of a monitor by hardware ID; the window's current screen if none is set.</summary>
    static RECT? WorkArea(string? hardwareId, IntPtr hwnd)
    {
        IntPtr mon;
        if (string.IsNullOrEmpty(hardwareId)) mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        else
        {
            var gdi = DisplayManager.GetMonitors().FirstOrDefault(m => m.Active && string.Equals(m.HardwareId, hardwareId, StringComparison.OrdinalIgnoreCase))?.GdiName;
            if (gdi is null) return null;
            mon = MonitorByDevice(gdi);
            if (mon == IntPtr.Zero) return null;
        }
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(mon, ref mi) ? mi.rcWork : null;
    }

    static IntPtr MonitorByDevice(string gdiName)
    {
        IntPtr found = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(m, ref mi) && string.Equals(mi.szDevice, gdiName, StringComparison.OrdinalIgnoreCase)) { found = m; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The open windows as workspace entries: program, screen and position, one per program.</summary>
    public static List<WorkspaceApp> Capture()
    {
        var monitors = DisplayManager.GetMonitors().Where(m => m.Active && m.GdiName is not null).ToList();
        var list = new List<WorkspaceApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownPid = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!WindowLayouts.IsCandidate(h, out var title) || IsIconic(h)) return true;   // minimized windows have no place to remember
            GetWindowThreadProcessId(h, out var pid);
            if (pid == ownPid) return true;
            if (GetWindowRect(h, out var size) && (size.Right - size.Left < 200 || size.Bottom - size.Top < 120)) return true;   // tool and helper windows
            string? path = null, name;
            try
            {
                using var p = Process.GetProcessById(pid);
                name = p.ProcessName;
                try { path = p.MainModule?.FileName; } catch { /* elevated or protected */ }
            }
            catch { return true; }
            if (name is "ApplicationFrameHost" or "explorer" or "TextInputHost" or "SystemSettings" || !seen.Add(name)) return true;

            var mon = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(mon, ref mi)) return true;
            var screen = monitors.FirstOrDefault(m => string.Equals(m.GdiName, mi.szDevice, StringComparison.OrdinalIgnoreCase));
            var app = new WorkspaceApp
            {
                Command = path is null ? name : path.Contains(' ') ? $"\"{path}\"" : path,
                ProcessName = name,
                Screen = screen?.HardwareId,
                ScreenName = screen is null ? null : string.IsNullOrWhiteSpace(screen.FriendlyName) ? screen.HardwareId : screen.FriendlyName,
            };
            if (IsZoomed(h)) app.Placement = "Maximized";
            else if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var fr, Marshal.SizeOf<RECT>()) == 0 || GetWindowRect(h, out fr))
            {
                var w = mi.rcWork; double W = w.Right - w.Left, H = w.Bottom - w.Top;
                app.Placement = "Custom";
                app.X = Math.Round((fr.Left - w.Left) * 100 / W, 1);
                app.Y = Math.Round((fr.Top - w.Top) * 100 / H, 1);
                app.Width = Math.Round((fr.Right - fr.Left) * 100 / W, 1);
                app.Height = Math.Round((fr.Bottom - fr.Top) * 100 / H, 1);
                app.Placement = Snap(app);
            }
            list.Add(app);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>A named placement if the captured rectangle is (nearly) one, else Custom.</summary>
    static string Snap(WorkspaceApp a)
    {
        (string Key, double X, double Y, double W, double H)[] presets =
        [
            ("Left", 0, 0, 50, 100), ("Right", 50, 0, 50, 100), ("Top", 0, 0, 100, 50), ("Bottom", 0, 50, 100, 50),
            ("LeftThird", 0, 0, 33.3, 100), ("CenterThird", 33.3, 0, 33.3, 100), ("RightThird", 66.7, 0, 33.3, 100),
            ("LeftTwoThirds", 0, 0, 66.7, 100), ("RightTwoThirds", 33.3, 0, 66.7, 100),
        ];
        foreach (var p in presets)
            if (Math.Abs(a.X - p.X) < 1.5 && Math.Abs(a.Y - p.Y) < 1.5 && Math.Abs(a.Width - p.W) < 1.5 && Math.Abs(a.Height - p.H) < 1.5) return p.Key;
        return "Custom";
    }

    // ---------- native ----------

    const int SW_RESTORE = 9, SW_MAXIMIZE = 3, MONITOR_DEFAULTTONEAREST = 2, DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    delegate bool MonitorEnumProc(IntPtr m, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc f, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX mi);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
}
