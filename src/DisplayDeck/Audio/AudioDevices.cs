using System.Runtime.InteropServices;

namespace DisplayDeck.Audio;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);
public sealed record OutputState(string Key, string Id, string Name, int Volume, bool Muted, bool IsDefault);

/// <summary>Lists playback devices and changes the Windows default output (Core Audio + the IPolicyConfig interface Windows' own sound settings use).</summary>
public static class AudioDevices
{
    const int eRender = 0, eCapture = 1, eConsole = 0, eMultimedia = 1, eCommunications = 2, DEVICE_STATE_ACTIVE = 1, STGM_READ = 0;
    static PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    /// <summary>Playback devices that are currently connected and enabled.</summary>
    public static List<AudioDevice> GetPlaybackDevices() => GetDevices(eRender);

    /// <summary>Microphones and other recording devices that are currently connected and enabled.</summary>
    public static List<AudioDevice> GetRecordingDevices() => GetDevices(eCapture);

    static List<AudioDevice> GetDevices(int flow)
    {
        var list = new List<AudioDevice>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            string? defId = null;
            if (en.GetDefaultAudioEndpoint(flow, eMultimedia, out var def) == 0) { def.GetId(out defId); Marshal.ReleaseComObject(def); }
            Check(en.EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, out var col));
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                try
                {
                    dev.GetId(out var id);
                    list.Add(new AudioDevice(id, FriendlyName(dev) ?? id, id == defId));
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            Marshal.ReleaseComObject(col);
        }
        finally { Marshal.ReleaseComObject(en); }
        return list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static AudioDevice? GetDefault() => GetPlaybackDevices().FirstOrDefault(d => d.IsDefault);

    /// <summary>Finds a device by its endpoint ID, or by name if the ID changed (e.g. after a driver update).</summary>
    public static AudioDevice? Find(string? id, string? name, List<AudioDevice>? devices = null)
    {
        devices ??= GetPlaybackDevices();
        return devices.FirstOrDefault(d => d.Id == id)
            ?? (string.IsNullOrEmpty(name) ? null : devices.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Makes the device the default for all roles (apps, multimedia and communications).</summary>
    public static void SetDefault(string id)
    {
        var pc = (IPolicyConfig)new PolicyConfigCom();
        try
        {
            Check(pc.SetDefaultEndpoint(id, eConsole));
            Check(pc.SetDefaultEndpoint(id, eMultimedia));
            Check(pc.SetDefaultEndpoint(id, eCommunications));
        }
        finally { Marshal.ReleaseComObject(pc); }
    }

    /// <summary>Waits for a device to appear (an HDMI device appears only after its display turns on), then makes it the default.</summary>
    public static async Task<AudioDevice?> SetDefaultWhenAvailableAsync(string? id, string? name, TimeSpan timeout, bool recording = false)
    {
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var dev = Find(id, name, recording ? GetRecordingDevices() : GetPlaybackDevices());
            if (dev is not null) { if (!dev.IsDefault) SetDefault(dev.Id); return dev; }
            if (DateTime.UtcNow > until) return null;
            await Task.Delay(500);
        }
    }

    /// <summary>Volume of a playback device in percent, or null if it can't be read.</summary>
    public static int? GetVolume(string id)
    {
        int? result = null;
        WithVolume(id, v => { if (v.GetMasterVolumeLevelScalar(out var level) == 0) result = (int)Math.Round(level * 100); });
        return result;
    }

    /// <summary>Sets a playback device's volume in percent and unmutes it (unless the volume is 0).</summary>
    public static bool SetVolume(string id, int percent)
    {
        bool ok = false;
        WithVolume(id, v =>
        {
            var ctx = Guid.Empty;
            ok = v.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref ctx) == 0;
            if (ok && percent > 0) v.SetMute(false, ref ctx);
        });
        return ok;
    }

    /// <summary>Every connected playback device with its volume, for Stream Deck dials and Home Assistant.</summary>
    public static List<OutputState> GetOutputs()
    {
        var list = new List<OutputState>();
        foreach (var d in GetPlaybackDevices())
            if (GetLevel(d.Id) is { } l) list.Add(new OutputState(KeyOf(d.Id), d.Id, d.Name, l.Volume, l.Muted, d.IsDefault));
        return list;
    }

    /// <summary>Every connected microphone with its mute state, for the Stream Deck mic key.</summary>
    public static List<OutputState> GetMics()
    {
        var list = new List<OutputState>();
        foreach (var d in GetRecordingDevices())
            if (GetLevel(d.Id) is { } l) list.Add(new OutputState(KeyOf(d.Id), d.Id, d.Name, l.Volume, l.Muted, d.IsDefault));
        return list;
    }

    /// <summary>A microphone's ID from an ID, a key from KeyOf, a name, or "default".</summary>
    public static string? ResolveMic(string? device)
    {
        var all = GetRecordingDevices();
        if (string.IsNullOrWhiteSpace(device) || device == "default") return all.FirstOrDefault(d => d.IsDefault)?.Id;
        return (all.FirstOrDefault(d => d.Id == device)
            ?? all.FirstOrDefault(d => KeyOf(d.Id) == device)
            ?? all.FirstOrDefault(d => string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    /// <summary>A short stable name for a device, safe in MQTT topics and entity IDs.</summary>
    public static string KeyOf(string deviceId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(deviceId)))[..10].ToLowerInvariant();

    /// <summary>A device ID from an ID, a key from KeyOf, a name, or "default".</summary>
    public static string? Resolve(string? device)
    {
        if (string.IsNullOrWhiteSpace(device) || device == "default") return GetDefault()?.Id;
        var all = GetPlaybackDevices();
        return (all.FirstOrDefault(d => d.Id == device)
            ?? all.FirstOrDefault(d => KeyOf(d.Id) == device)
            ?? all.FirstOrDefault(d => string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    /// <summary>Volume in percent and mute state of a playback device, or null if it can't be read.</summary>
    public static (int Volume, bool Muted)? GetLevel(string id)
    {
        (int, bool)? result = null;
        WithVolume(id, v =>
        {
            if (v.GetMasterVolumeLevelScalar(out var level) == 0 && v.GetMute(out var muted) == 0)
                result = ((int)Math.Round(level * 100), muted);
        });
        return result;
    }

    /// <summary>Mutes or unmutes a playback device; null toggles it. Returns the new mute state, or null on failure.</summary>
    public static bool? SetMute(string id, bool? mute)
    {
        bool? result = null;
        WithVolume(id, v =>
        {
            if (v.GetMute(out var now) != 0) return;
            var want = mute ?? !now;
            var ctx = Guid.Empty;
            if (v.SetMute(want, ref ctx) == 0) result = want;
        });
        return result;
    }

    /// <summary>Changes a playback device's volume by a number of percent (unmuting it when turned up).</summary>
    public static int? ChangeVolume(string id, int delta)
    {
        int? result = null;
        WithVolume(id, v =>
        {
            if (v.GetMasterVolumeLevelScalar(out var level) != 0) return;
            var target = Math.Clamp((int)Math.Round(level * 100) + delta, 0, 100);
            var ctx = Guid.Empty;
            if (v.SetMasterVolumeLevelScalar(target / 100f, ref ctx) != 0) return;
            if (delta > 0) v.SetMute(false, ref ctx);
            result = target;
        });
        return result;
    }

    static void WithVolume(string id, Action<IAudioEndpointVolume> action)
    {
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (en.GetDevice(id, out var dev) != 0) return;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) != 0) return;
                var vol = (IAudioEndpointVolume)o;
                try { action(vol); } finally { Marshal.ReleaseComObject(vol); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(en); }
    }

    static string? FriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(STGM_READ, out var store) != 0) return null;
        try
        {
            if (store.GetValue(ref PKEY_Device_FriendlyName, out var pv) != 0) return null;
            try { return pv.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(pv.pointer) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    // ---------- COM interop ----------

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pvar);

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr pointer; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Undocumented but stable since Windows 7; used by Windows' Sound settings and tools like EarTrumpet and SoundSwitch.</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, IntPtr defPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
