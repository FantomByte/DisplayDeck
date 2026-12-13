using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SmartDisplayProfileSwitcher.Config;
using SmartDisplayProfileSwitcher.Display;

namespace SmartDisplayProfileSwitcher.Audio;

/// <summary>
/// "Sound follows the window": when a window of a listed program ends up on a screen that has its own sound device
/// (for example the TV), that program's sound goes to that device; on any other screen it goes back to the default.
/// Windows keeps this choice per program, so a browser's tabs and windows all move together.
/// Runs on the UI thread (the window-event hook needs its message loop).
/// </summary>
public sealed class SoundFollower : IDisposable
{
    const uint EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_LOCATIONCHANGE = 0x800B, WINEVENT_OUTOFCONTEXT = 0;

    readonly WinEventProc _proc;                                     // kept alive while hooked
    readonly List<IntPtr> _hooks = new();
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly Dictionary<int, IntPtr> _pending = new();               // pid → window that moved
    readonly Dictionary<int, string> _names = new();                 // pid → program name cache
    readonly Dictionary<string, (int pid, string? device)> _routed = new(StringComparer.OrdinalIgnoreCase);   // what Windows has now
    readonly Dictionary<string, (string? device, string? deviceName, string? screen, bool logged)> _want = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> _programs = new(StringComparer.OrdinalIgnoreCase);
    bool _all, _announced;

    /// <summary>Windows' own processes, never moved when every program is selected.</summary>
    static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost",
        "LockApp", "SystemSettings", "ShellHost", "Widgets", "WidgetBoard", "csrss", "winlogon", "sihost", "taskhostw",
    };
    Dictionary<string, ScreenSound> _screens = new(StringComparer.OrdinalIgnoreCase);
    readonly int _ownPid = Environment.ProcessId;

    public SoundFollower()
    {
        _proc = OnWinEvent;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Process(); };
    }

    public bool Running => _hooks.Count > 0;

    /// <summary>Start, stop or refresh from the current settings.</summary>
    public void Configure(AppConfig cfg)
    {
        var programs = new HashSet<string>(cfg.SoundFollowsPrograms ?? [], StringComparer.OrdinalIgnoreCase);
        bool all = programs.Count == 0;   // an empty list means every program
        bool on = cfg.SoundFollowsWindow && cfg.ScreenSounds.Any(s => !string.IsNullOrEmpty(s.DeviceId)) && AppAudioRouting.Available;

        // Programs that are no longer listed go back to the default device.
        foreach (var name in _routed.Keys.Concat(_want.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !on || (!all && !programs.Contains(n))).ToList()) Reset(name);

        bool changed = all != _all || !programs.SetEquals(_programs);
        _programs = programs;
        _all = all;
        _screens = cfg.ScreenSounds.Where(s => !string.IsNullOrEmpty(s.DeviceId))
            .GroupBy(s => s.HardwareId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (on && !Running)
        {
            foreach (var ev in new[] { EVENT_OBJECT_SHOW, EVENT_OBJECT_LOCATIONCHANGE })
            {
                var h = SetWinEventHook(ev, ev, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
                if (h != IntPtr.Zero) _hooks.Add(h);
            }
        }
        if (on && (changed || _hooks.Count > 0 && !_announced))
        {
            _announced = true;
            Log.Info(_all ? "Sound follows the window: on for every program." : $"Sound follows the window: on for {string.Join(", ", _programs.Select(p => p + ".exe"))}.");
        }
        else if (!on && Running) Unhook();

        if (on) CheckAllWindows();
    }

    /// <summary>Looks at every open window of the listed programs, e.g. after a profile switch or at start.</summary>
    public void CheckAllWindows()
    {
        if (!Running) return;
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindowTextLength(hwnd) > 0)
            {
                GetWindowThreadProcessId(hwnd, out var pid);
                if (Listed((int)pid) && !_pending.ContainsKey((int)pid)) _pending[(int)pid] = hwnd;
            }
            return true;
        }, IntPtr.Zero);
        // Prefer the foreground window for a program with several windows.
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero) { GetWindowThreadProcessId(fg, out var fpid); if (_pending.ContainsKey((int)fpid)) _pending[(int)fpid] = fg; }
        _debounce.Stop(); _debounce.Start();
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd || !IsWindowVisible(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (!Listed((int)pid)) return;
        _pending[(int)pid] = hwnd;
        _debounce.Stop(); _debounce.Start();
    }

    bool Listed(int pid)
    {
        if (pid == 0 || pid == _ownPid) return false;
        if (!_names.TryGetValue(pid, out var name))
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); name = p.ProcessName; } catch { name = ""; }
            if (_names.Count > 500) _names.Clear();
            _names[pid] = name;
        }
        return name.Length > 0 && (_all ? !Shell.Contains(name) : _programs.Contains(name));
    }

    void Process()
    {
        if (_pending.Count == 0) return;
        List<MonitorInfo> monitors;
        HashSet<string> present;
        try
        {
            monitors = DisplayManager.GetMonitors().Where(m => m.Active).ToList();
            present = AudioDevices.GetPlaybackDevices().Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) { Log.Warn("Sound follows the window: " + ex.Message); _pending.Clear(); return; }

        foreach (var (pid, hwnd) in _pending.ToList())
        {
            if (!IsWindow(hwnd) || !_names.TryGetValue(pid, out var name)) continue;
            var gdi = GdiNameOf(MonitorFromWindow(hwnd, 2 /* NEAREST */));
            var mon = monitors.FirstOrDefault(m => string.Equals(m.GdiName, gdi, StringComparison.OrdinalIgnoreCase));
            ScreenSound? target = mon is not null && _screens.TryGetValue(mon.HardwareId, out var s) && present.Contains(s.DeviceId!) ? s : null;
            Route(name, target, mon?.FriendlyName);
        }
        _pending.Clear();
    }

    void Route(string name, ScreenSound? target, string? screen)
    {
        var want = target?.DeviceId;
        if (_want.TryGetValue(name, out var w) && string.Equals(w.device, want, StringComparison.OrdinalIgnoreCase)) return;
        if (want is null && !_routed.ContainsKey(name))
        {
            // Never moved by this app (or not yet applied): nothing to undo.
            _want.Remove(name);
            return;
        }
        _want[name] = (want, target?.DeviceName, screen, false);
        TryApply(name);
    }

    /// <summary>Retries programs whose sound couldn't be moved yet because they weren't playing anything.</summary>
    public void Tick()
    {
        if (!Running) return;
        foreach (var name in _want.Keys.ToList())
            if (!_routed.TryGetValue(name, out var r) || !string.Equals(r.device, _want[name].device, StringComparison.OrdinalIgnoreCase)) TryApply(name);
    }

    /// <summary>
    /// Windows only takes the setting from a process that has sound open, and a browser plays sound from a helper
    /// process rather than the one that owns the window, so try every process of the program.
    /// </summary>
    void TryApply(string name)
    {
        var (want, deviceName, screen, logged) = _want[name];
        var procs = System.Diagnostics.Process.GetProcessesByName(name);
        try
        {
            foreach (var p in procs)
            {
                // Already where we want it (e.g. set before this app restarted)?
                if (!_routed.ContainsKey(name) && AppAudioRouting.GetOutput(p.Id) is var cur && string.Equals(cur, want, StringComparison.OrdinalIgnoreCase)
                    && (want is not null || HasSession(p.Id)))
                {
                    _routed[name] = (p.Id, want);
                    return;
                }
                if (!AppAudioRouting.SetOutput(p.Id, want)) continue;
                _routed[name] = (p.Id, want);
                Log.Info(want is null
                    ? $"Sound of {name}.exe: default output (window on {screen ?? "another screen"})."
                    : $"Sound of {name}.exe: {deviceName ?? want} (window on {screen}).");
                return;
            }
            if (!logged)
            {
                _want[name] = (want, deviceName, screen, true);
                if (want is not null) Log.Info($"Sound of {name}.exe goes to {deviceName ?? want} once it plays something.");
            }
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    /// <summary>True if Windows accepts a per-app setting for this process (it has sound open).</summary>
    static bool HasSession(int pid) => AppAudioRouting.GetOutputResult(pid) == 0;

    void Reset(string name)
    {
        _want.Remove(name);
        if (!_routed.TryGetValue(name, out var cur)) return;
        _routed.Remove(name);
        if (cur.device is null) return;
        var procs = System.Diagnostics.Process.GetProcessesByName(name);
        try
        {
            if (procs.Any(p => AppAudioRouting.SetOutput(p.Id, null))) Log.Info($"Sound of {name}.exe: back to the default output.");
            else Log.Warn($"Couldn't put the sound of {name}.exe back on the default output; it will be fixed the next time it plays while this is on.");
        }
        finally { foreach (var p in procs) p.Dispose(); }
    }

    void Unhook()
    {
        foreach (var h in _hooks) UnhookWinEvent(h);
        _hooks.Clear();
        _pending.Clear();
        _debounce.Stop();
        _announced = false;
        Log.Info("Sound follows the window: off.");
    }

    /// <summary>Puts every program this app moved back on the default output.</summary>
    public void Dispose()
    {
        foreach (var name in _routed.Keys.Concat(_want.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList()) Reset(name);
        if (Running) Unhook();
    }

    static string? GdiNameOf(IntPtr hmon)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return hmon != IntPtr.Zero && GetMonitorInfo(hmon, ref mi) ? mi.szDevice : null;
    }

    // ---------- native ----------

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public int l1, t1, r1, b1, l2, t2, r2, b2;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
}
