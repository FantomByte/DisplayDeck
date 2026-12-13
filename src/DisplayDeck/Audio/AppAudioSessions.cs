using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DisplayDeck.Audio;

/// <summary>One program in the volume mixer: its sound sessions grouped together.</summary>
public sealed record AppAudioState(string Key, string Name, int Volume, bool Muted);

/// <summary>
/// Per-app volume and mute, the same as Settings › System › Sound › Volume mixer: the Windows audio session API
/// (IAudioSessionManager2) on the default playback device. Sessions are grouped by the program that opened them,
/// so one dial controls every window of, say, Chrome. A program appears only while it has sound open.
/// </summary>
public static class AppAudioSessions
{
    const int eRender = 0, eMultimedia = 1, AudioSessionStateExpired = 2;

    /// <summary>The programs that currently have sound open, each with the volume of its first session.</summary>
    public static List<AppAudioState> GetApps()
    {
        var groups = new Dictionary<string, (string Name, float Volume, bool Muted)>();
        var order = new List<string>();
        ForEachSession((key, name, vol) =>
        {
            if (groups.ContainsKey(key)) return;   // first session of the program wins for the shown level
            if (vol.GetMasterVolume(out var level) != 0 || vol.GetMute(out var muted) != 0) return;
            groups[key] = (name, level, muted);
            order.Add(key);
        });
        return order.Select(k => new AppAudioState("app:" + k, groups[k].Name, (int)Math.Round(groups[k].Volume * 100), groups[k].Muted)).ToList();
    }

    /// <summary>Sets a program's volume in percent across all its sessions, unmuting it unless the volume is 0.</summary>
    public static bool SetVolume(string key, int percent) => Apply(key, v =>
    {
        var ctx = Guid.Empty;
        v.SetMasterVolume(Math.Clamp(percent, 0, 100) / 100f, ref ctx);
        if (percent > 0) v.SetMute(false, ref ctx);
    });

    /// <summary>Changes a program's volume by a number of percent. The first session sets the target; all follow it.</summary>
    public static bool ChangeVolume(string key, int delta)
    {
        int? target = null;
        return Apply(key, v =>
        {
            if (target is null) { if (v.GetMasterVolume(out var level) != 0) return; target = Math.Clamp((int)Math.Round(level * 100) + delta, 0, 100); }
            var ctx = Guid.Empty;
            v.SetMasterVolume(target.Value / 100f, ref ctx);
            if (delta > 0) v.SetMute(false, ref ctx);
        });
    }

    /// <summary>Mutes or unmutes a program; null toggles it based on its first session.</summary>
    public static bool SetMute(string key, bool? mute)
    {
        bool? want = mute;
        return Apply(key, v =>
        {
            if (want is null) { if (v.GetMute(out var now) != 0) return; want = !now; }
            var ctx = Guid.Empty;
            v.SetMute(want.Value, ref ctx);
        });
    }

    static bool Apply(string key, Action<ISimpleAudioVolume> action)
    {
        var bare = key.StartsWith("app:", StringComparison.Ordinal) ? key[4..] : key;
        bool any = false;
        ForEachSession((k, _, vol) => { if (k == bare) { action(vol); any = true; } });
        return any;
    }

    /// <summary>Walks every active session on the default output, calling back with its program key, display name and volume.</summary>
    static void ForEachSession(Action<string, string, ISimpleAudioVolume> each)
    {
        IMMDeviceEnumerator? en = null;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            if (en.GetDefaultAudioEndpoint(eRender, eMultimedia, out var dev) != 0) return;
            try
            {
                var iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) != 0) return;
                var mgr = (IAudioSessionManager2)o;
                try
                {
                    if (mgr.GetSessionEnumerator(out var sessions) != 0) return;
                    try
                    {
                        if (sessions.GetCount(out var count) != 0) return;
                        for (int i = 0; i < count; i++)
                        {
                            if (sessions.GetSession(i, out var ctrl) != 0) continue;
                            try
                            {
                                if (ctrl.GetState(out var state) == 0 && state == AudioSessionStateExpired) continue;
                                var c2 = (IAudioSessionControl2)ctrl;
                                var (key, name) = Identify(c2);
                                if (key is null) continue;
                                each(key, name, (ISimpleAudioVolume)ctrl);
                            }
                            finally { Marshal.ReleaseComObject(ctrl); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(sessions); }
                }
                finally { Marshal.ReleaseComObject(mgr); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch (Exception ex) { Log.Warn("Per-app volume: " + ex.Message); }
        finally { if (en is not null) Marshal.ReleaseComObject(en); }
    }

    /// <summary>A program's grouping key (process name) and the name to show.</summary>
    static (string? Key, string Name) Identify(IAudioSessionControl2 c2)
    {
        if (c2.IsSystemSoundsSession() == 0) return ("system", "System sounds");
        if (c2.GetProcessId(out var pid) != 0 || pid == 0) return (null, "");
        string proc;
        string? friendly = null;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            proc = p.ProcessName;
            try { friendly = p.MainModule?.FileVersionInfo.FileDescription; } catch { }
        }
        catch { return (null, ""); }
        var key = new string(proc.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch)).ToArray());
        if (key.Length == 0) return (null, "");
        var name = !string.IsNullOrWhiteSpace(friendly) ? friendly!
            : (DisplayName(c2) ?? CultureTitle(proc));
        return (key, name);
    }

    static string? DisplayName(IAudioSessionControl2 c2)
    {
        if (c2.GetDisplayName(out var s) != 0 || string.IsNullOrEmpty(s) || s.StartsWith('@')) return null;
        return s;
    }

    static string CultureTitle(string proc) =>
        System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(proc);

    // ---------- COM interop ----------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint streamFlags, out IntPtr sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint streamFlags, out IntPtr audioVolume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr newNotifications);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
        [PreserveSig] int GetProcessId(out uint retVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
