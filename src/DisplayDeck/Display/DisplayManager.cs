using DisplayDeck.Config;
using static DisplayDeck.Native.Ccd;

namespace DisplayDeck.Display;

public sealed record MonitorInfo(
    string HardwareId, string DevicePath, string FriendlyName, bool Active,
    int X, int Y, int Width, int Height, double RefreshHz, string? GdiName, bool HdrSupported = false, bool HdrEnabled = false,
    int Scale = 0, int ScaleRecommended = 0, int ScaleMax = 0)
{
    public string DisplayName => string.IsNullOrWhiteSpace(FriendlyName) ? HardwareId : $"{FriendlyName} ({HardwareId})";
}

/// <summary>Reads and changes the display topology. Monitors are identified by EDID hardware ID + device path, never by \\.\DISPLAYn.</summary>
public static class DisplayManager
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    static string? HardwareIdFromPath(string path)
    {
        var parts = path.Split('#');                   // \\?\DISPLAY#GSM780D#5&1b3e...&UID4353#{guid}
        return parts.Length > 1 ? parts[1] : null;
    }

    /// <summary>All connected monitors (active or not).</summary>
    public static List<MonitorInfo> GetMonitors()
    {
        var (paths, modes) = Query(QDC_ALL_PATHS);
        var byPath = new Dictionary<string, MonitorInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            if (p.targetInfo.targetAvailable == 0) continue;
            var tn = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (tn is null) continue;
            var hw = HardwareIdFromPath(tn.Value.devicePath);
            if (hw is null) continue;
            bool active = (p.flags & PATH_ACTIVE) != 0;
            if (byPath.TryGetValue(tn.Value.devicePath, out var existing) && (existing.Active || !active)) continue;

            int x = 0, y = 0, w = 0, h = 0; double hz = 0; string? gdi = null; bool hdrOk = false, hdrOn = false;
            int scale = 0, scaleRec = 0, scaleMax = 0;
            if (active)
            {
                if (p.sourceInfo.modeInfoIdx != INVALID)
                {
                    var s = modes[p.sourceInfo.modeInfoIdx].sourceMode;
                    x = s.x; y = s.y; w = (int)s.width; h = (int)s.height;
                }
                if (p.targetInfo.modeInfoIdx != INVALID)
                {
                    var v = modes[p.targetInfo.modeInfoIdx].targetMode.vSyncFreq;
                    if (v.Den != 0) hz = Math.Round((double)v.Num / v.Den, 2);
                }
                gdi = SourceGdiName(p.sourceInfo.adapterId, p.sourceInfo.id);
                (hdrOk, hdrOn) = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
                if (GetScale(p.sourceInfo.adapterId, p.sourceInfo.id) is { } sc) (scale, scaleRec, scaleMax) = sc;
            }
            byPath[tn.Value.devicePath] = new MonitorInfo(hw, tn.Value.devicePath, tn.Value.friendlyName ?? "", active, x, y, w, h, hz, gdi, hdrOk, hdrOn, scale, scaleRec, scaleMax);
        }
        return byPath.Values.OrderByDescending(m => m.Active).ThenBy(m => m.X).ToList();
    }

    /// <summary>Find the connected monitor a layout entry refers to: exact device path first, then a unique hardware ID.</summary>
    public static MonitorInfo? Resolve(LayoutEntry e, IReadOnlyList<MonitorInfo> monitors)
    {
        var exact = monitors.FirstOrDefault(m => string.Equals(m.DevicePath, e.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var byHw = monitors.Where(m => string.Equals(m.HardwareId, e.HardwareId, StringComparison.OrdinalIgnoreCase)).ToList();
        return byHw.Count == 1 ? byHw[0] : null;
    }

    /// <summary>The profile whose monitor set matches what is active now, or null.</summary>
    public static Profile? MatchCurrent(IEnumerable<Profile> profiles, IReadOnlyList<MonitorInfo>? monitors = null)
    {
        monitors ??= GetMonitors();
        var active = monitors.Where(m => m.Active).Select(m => m.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
        {
            var want = p.Layout.Select(e => Resolve(e, monitors)?.DevicePath).ToList();
            if (want.Count == 0 || want.Any(w => w is null)) continue;
            if (want.Count == active.Count && want.All(w => active.Contains(w!))) return p;
        }
        return null;
    }

    /// <summary>Snapshot of the active monitors, usable as a new profile layout.</summary>
    public static List<LayoutEntry> CaptureCurrent()
    {
        var mons = GetMonitors().Where(m => m.Active).ToList();
        return mons.Select(m => new LayoutEntry
        {
            HardwareId = m.HardwareId,
            DevicePath = m.DevicePath,
            Name = m.FriendlyName,
            X = m.X, Y = m.Y, Width = m.Width, Height = m.Height,
            RefreshHz = (int)Math.Round(m.RefreshHz),
            Primary = m.X == 0 && m.Y == 0,
            Hdr = m.HdrSupported ? m.HdrEnabled : null,
            Scale = m.Scale > 0 ? m.Scale : null,
        }).ToList();
    }

    public static async Task ApplyAsync(Profile profile, CancellationToken ct = default)
    {
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(30), ct)) throw new InvalidOperationException("Another display switch is still running.");
        try { await Task.Run(() => Apply(profile), ct); }
        finally { Gate.Release(); }
    }

    static void Apply(Profile profile)
    {
        if (profile.Layout.Count == 0) throw new InvalidOperationException($"Profile '{profile.Name}' has no monitors.");

        // Virtual screens only offer the resolutions in the driver's settings: add the profile's ones if needed.
        var virtualScreens = profile.Layout.Where(e => VirtualDisplay.IsVirtual(e.HardwareId)).Select(e => (e.Width, e.Height, e.RefreshHz)).ToList();
        bool reloaded = false;
        try { reloaded = VirtualDisplay.EnsureModes(virtualScreens); }
        catch (Exception ex) { Log.Warn("Virtual display: " + ex.Message); }
        if (reloaded) Thread.Sleep(2000);   // the screens drop away first, then return

        var monitors = GetMonitors();
        // After a driver restart the virtual screens take a few seconds to come back.
        for (int i = 0; reloaded && i < 20 && profile.Layout.Any(e => Resolve(e, monitors) is null); i++)
        {
            Thread.Sleep(500);
            monitors = GetMonitors();
        }
        var resolved = profile.Layout.Select(e => (entry: e, mon: Resolve(e, monitors))).ToList();
        var missing = resolved.Where(r => r.mon is null).Select(r => r.entry.Label).ToList();
        if (missing.Count > 0) throw new InvalidOperationException("Not connected: " + string.Join(", ", missing));

        // Make sure exactly one monitor sits at 0,0 (that is what makes it primary).
        var layout = Normalize(resolved.Select(r => (r.entry, r.mon!)).ToList());

        SetActive(layout.Select(l => l.mon.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase));
        Thread.Sleep(1200);
        SetPositions(layout);
        Thread.Sleep(600);
        FixRefreshRates(layout);
        ApplyHdr(layout);
        ApplyScale(layout);
        ApplyMonitorControls(layout);
        Log.Info($"Applied profile '{profile.Name}'.");
    }

    /// <summary>Last resort: turn every connected screen on, side by side, as Win+P › Extend does.</summary>
    public static bool ExtendAll()
    {
        int rc = SetDisplayConfig(0, null, 0, null, SDC_APPLY | SDC_TOPOLOGY_EXTEND);
        Log.Info($"Rescue: turned on every screen (rc {rc}).");
        return rc == 0;
    }

    static List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> Normalize(List<(LayoutEntry entry, MonitorInfo mon)> items)
    {
        var primary = items.FirstOrDefault(i => i.entry.Primary);
        if (primary.entry is null) primary = items.FirstOrDefault(i => i.entry.X == 0 && i.entry.Y == 0);
        if (primary.entry is null) primary = items[0];
        int dx = primary.entry.X, dy = primary.entry.Y;
        return items.Select(i => (i.entry, i.mon, i.entry.X - dx, i.entry.Y - dy)).ToList();
    }

    static void SetActive(HashSet<string> wantPaths)
    {
        var (paths, _) = Query(QDC_ALL_PATHS);
        var chosen = new List<PATH_INFO>();
        var usedSources = new HashSet<(int, uint, uint)>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Keep the existing paths of monitors that are already on, so their source IDs stay put; then add the rest.
        foreach (bool activePass in new[] { true, false })
        {
            foreach (var p0 in paths)
            {
                var p = p0;
                if (p.targetInfo.targetAvailable == 0) continue;
                if (((p.flags & PATH_ACTIVE) != 0) != activePass) continue;
                var tn = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
                if (tn is null || !wantPaths.Contains(tn.Value.devicePath) || done.Contains(tn.Value.devicePath)) continue;
                var sk = (p.sourceInfo.adapterId.High, p.sourceInfo.adapterId.Low, p.sourceInfo.id);
                if (usedSources.Contains(sk)) continue;
                p.flags = PATH_ACTIVE;
                p.sourceInfo.modeInfoIdx = INVALID;
                p.targetInfo.modeInfoIdx = INVALID;
                chosen.Add(p); usedSources.Add(sk); done.Add(tn.Value.devicePath);
            }
        }
        if (done.Count != wantPaths.Count) throw new InvalidOperationException("Could not find a free display path for every monitor.");
        Check(SetDisplayConfig((uint)chosen.Count, chosen.ToArray(), 0, null, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE), "SetDisplayConfig (topology)");
    }

    /// <summary>
    /// Positions (and resolutions) of the screens. Another program can change the screens in between, such as a
    /// streaming host removing its virtual screen when it sees the switch, and Windows then refuses the layout read a
    /// moment before (error 87): read it again and retry.
    /// </summary>
    static void SetPositions(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { TrySetPositions(layout); return; }
            catch (InvalidOperationException ex) when (attempt < 4)   // what Ccd.Check throws
            {
                Log.Warn($"{ex.Message}; the screens may still be changing, trying again ({attempt}/3).");
                Thread.Sleep(1500);
            }
        }
    }

    static void TrySetPositions(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        var map = layout.ToDictionary(l => l.mon.DevicePath, StringComparer.OrdinalIgnoreCase);
        var (paths, modes) = Query(QDC_ONLY_ACTIVE_PATHS);
        for (int i = 0; i < paths.Length; i++)
        {
            var tn = TargetName(paths[i].targetInfo.adapterId, paths[i].targetInfo.id);
            if (tn is null || !map.TryGetValue(tn.Value.devicePath, out var l)) continue;
            uint mi = paths[i].sourceInfo.modeInfoIdx;
            if (mi == INVALID || modes[mi].infoType != MODE_SOURCE) continue;
            bool resChange = l.entry.Width > 0 && (modes[mi].sourceMode.width != (uint)l.entry.Width || modes[mi].sourceMode.height != (uint)l.entry.Height);
            modes[mi].sourceMode.x = l.x;
            modes[mi].sourceMode.y = l.y;
            if (resChange)
            {
                modes[mi].sourceMode.width = (uint)l.entry.Width;
                modes[mi].sourceMode.height = (uint)l.entry.Height;
                paths[i].targetInfo.modeInfoIdx = INVALID; // let Windows pick a matching signal mode
            }
        }
        Check(SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, SDC_APPLY | SDC_USE_SUPPLIED | SDC_ALLOW_CHANGES | SDC_SAVE), "SetDisplayConfig (layout)");
    }

    /// <summary>Turns HDR on or off for screens that are on, by device path. Returns how many changed.</summary>
    public static int SetHdrFor(IReadOnlyDictionary<string, bool> want)
    {
        int changed = 0;
        var (paths, _) = Query(QDC_ONLY_ACTIVE_PATHS);
        foreach (var p in paths)
        {
            var tn = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (tn is null || !want.TryGetValue(tn.Value.devicePath, out var on)) continue;
            var (supported, enabled) = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
            if (!supported || enabled == on) continue;
            bool ok = SetHdr(p.targetInfo.adapterId, p.targetInfo.id, on);
            Log.Info($"HDR {HardwareIdFromPath(tn.Value.devicePath)}: {(on ? "on" : "off")}{(ok ? "" : " (failed)")}");
            if (ok) changed++;
        }
        return changed;
    }

    static void ApplyHdr(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        if (!layout.Any(l => l.entry.Hdr.HasValue)) return;
        var want = layout.Where(l => l.entry.Hdr.HasValue).ToDictionary(l => l.mon.DevicePath, l => l.entry.Hdr!.Value, StringComparer.OrdinalIgnoreCase);
        // A monitor that was just turned on can take a moment before it reports HDR support.
        for (int attempt = 0; attempt < 6 && want.Count > 0; attempt++)
        {
            if (attempt > 0) Thread.Sleep(500);
            var (paths, _) = Query(QDC_ONLY_ACTIVE_PATHS);
            foreach (var p in paths)
            {
                var tn = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
                if (tn is null || !want.TryGetValue(tn.Value.devicePath, out var on)) continue;
                var (supported, enabled) = GetHdr(p.targetInfo.adapterId, p.targetInfo.id);
                if (!supported) continue;
                if (enabled != on)
                {
                    bool ok = SetHdr(p.targetInfo.adapterId, p.targetInfo.id, on);
                    Log.Info($"HDR {HardwareIdFromPath(tn.Value.devicePath)}: {(on ? "on" : "off")}{(ok ? "" : " (failed)")}");
                }
                want.Remove(tn.Value.devicePath);
            }
        }
    }

    static void ApplyScale(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        var want = layout.Where(l => l.entry.Scale is > 0).ToDictionary(l => l.mon.DevicePath, l => l.entry.Scale!.Value, StringComparer.OrdinalIgnoreCase);
        if (want.Count == 0) return;
        var (paths, _) = Query(QDC_ONLY_ACTIVE_PATHS);
        foreach (var p in paths)
        {
            var tn = TargetName(p.targetInfo.adapterId, p.targetInfo.id);
            if (tn is null || !want.TryGetValue(tn.Value.devicePath, out var pct)) continue;
            if (GetScale(p.sourceInfo.adapterId, p.sourceInfo.id) is not { } cur || cur.current == pct) continue;
            bool ok = SetScale(p.sourceInfo.adapterId, p.sourceInfo.id, pct);
            Log.Info($"Scale {HardwareIdFromPath(tn.Value.devicePath)}: {cur.current}% -> {pct}%{(ok ? "" : " (failed)")}");
        }
    }

    /// <summary>Brightness and input over DDC/CI. A screen that was just turned on may need a moment before it answers.</summary>
    static void ApplyMonitorControls(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        var todo = layout.Where(l => l.entry.Brightness.HasValue || l.entry.Input.HasValue).ToList();
        for (int attempt = 0; attempt < 4 && todo.Count > 0; attempt++)
        {
            if (attempt > 0) Thread.Sleep(1000);
            var live = GetMonitors();
            foreach (var l in todo.ToList())
            {
                var gdi = live.FirstOrDefault(m => m.Active && string.Equals(m.DevicePath, l.mon.DevicePath, StringComparison.OrdinalIgnoreCase))?.GdiName;
                if (gdi is null) continue;
                bool ok = true;
                if (l.entry.Brightness is { } b)
                {
                    ok &= Ddc.SetBrightnessPercent(gdi, b);
                    if (ok) Log.Info($"Brightness {l.mon.HardwareId}: {b}%");
                }
                if (ok && l.entry.Input is { } input)
                {
                    ok &= Ddc.Set(gdi, Ddc.InputSource, (uint)input);
                    if (ok) Log.Info($"Input {l.mon.HardwareId}: {Ddc.InputName(input)}");
                }
                if (ok) todo.Remove(l);
            }
        }
        foreach (var l in todo) Log.Warn($"{l.mon.DisplayName} didn't answer over DDC/CI; is DDC/CI turned on in its menu?");
    }

    static void FixRefreshRates(List<(LayoutEntry entry, MonitorInfo mon, int x, int y)> layout)
    {
        var live = GetMonitors();
        bool changed = false;
        foreach (var l in layout.Where(l => l.entry.RefreshHz > 0))
        {
            var m = live.FirstOrDefault(x => x.Active && string.Equals(x.DevicePath, l.mon.DevicePath, StringComparison.OrdinalIgnoreCase));
            if (m?.GdiName is null || Math.Abs(m.RefreshHz - l.entry.RefreshHz) <= 1) continue;
            var dm = new DEVMODE { dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(m.GdiName, ENUM_CURRENT_SETTINGS, ref dm)) continue;
            dm.dmDisplayFrequency = l.entry.RefreshHz;
            dm.dmFields = DM_DISPLAYFREQUENCY | DM_PELSWIDTH | DM_PELSHEIGHT;
            int rc = ChangeDisplaySettingsEx(m.GdiName, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY | CDS_NORESET, IntPtr.Zero);
            Log.Info($"Refresh {m.HardwareId}: {m.RefreshHz} -> {l.entry.RefreshHz} Hz (rc {rc})");
            changed |= rc == 0;
        }
        if (changed) ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
    }
}
