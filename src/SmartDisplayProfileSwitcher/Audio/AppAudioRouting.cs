using System.Runtime.InteropServices;

namespace SmartDisplayProfileSwitcher.Audio;

/// <summary>
/// Per-app sound output, the same setting as Settings › System › Sound › Volume mixer › (app) › Output device.
/// Uses the undocumented Windows.Media.Internal.AudioPolicyConfig factory (also used by EarTrumpet and SoundSwitch).
/// Windows stores the choice per program, so it applies to every process of that program.
/// </summary>
public static class AppAudioRouting
{
    // IAudioPolicyConfigFactory: IUnknown (3) + IInspectable (3) + 19 methods we don't use, then:
    const int SlotSet = 25, SlotGet = 26;
    const int eRender = 0, eConsole = 0, eMultimedia = 1;
    const string RenderInterface = "{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    static IntPtr _factory;
    static bool _unavailable;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int SetFn(IntPtr self, uint processId, int flow, int role, IntPtr deviceId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetFn(IntPtr self, uint processId, int flow, int role, out IntPtr deviceId);

    public static bool Available => Factory() != IntPtr.Zero;

    /// <summary>
    /// Sends a program's sound to a playback device, or back to the default device when <paramref name="deviceId"/> is null.
    /// Windows only accepts a process that has sound open (an audio session); for others it returns E_INVALIDARG.
    /// </summary>
    public static bool SetOutput(int processId, string? deviceId)
    {
        var f = Factory();
        if (f == IntPtr.Zero) return false;
        IntPtr h = IntPtr.Zero;
        try
        {
            if (deviceId is not null)
            {
                var full = $@"\\?\SWD#MMDEVAPI#{deviceId}#{RenderInterface}";
                if (WindowsCreateString(full, full.Length, out h) != 0) return false;
            }
            var set = Method<SetFn>(f, SlotSet);
            int a = set(f, (uint)processId, eRender, eMultimedia, h);
            int b = set(f, (uint)processId, eRender, eConsole, h);
            return a == 0 && b == 0;
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    /// <summary>The playback device a program is set to, or null if it follows the default.</summary>
    public static string? GetOutput(int processId)
    {
        var f = Factory();
        if (f == IntPtr.Zero) return null;
        if (Method<GetFn>(f, SlotGet)(f, (uint)processId, eRender, eMultimedia, out var h) != 0 || h == IntPtr.Zero) return null;
        try
        {
            var s = Marshal.PtrToStringUni(WindowsGetStringRawBuffer(h, out _));
            if (string.IsNullOrEmpty(s)) return null;
            // \\?\SWD#MMDEVAPI#{0.0.0.00000000}.{guid}#{interface}
            var parts = s.Split('#');
            return parts.Length >= 3 ? parts[2] : s;
        }
        finally { WindowsDeleteString(h); }
    }

    /// <summary>The HRESULT of asking for a process's setting: 0 when it has sound open.</summary>
    public static int GetOutputResult(int processId)
    {
        var f = Factory();
        if (f == IntPtr.Zero) return -1;
        int hr = Method<GetFn>(f, SlotGet)(f, (uint)processId, eRender, eMultimedia, out var h);
        if (h != IntPtr.Zero) WindowsDeleteString(h);
        return hr;
    }

    static T Method<T>(IntPtr obj, int slot) where T : Delegate
    {
        var vtbl = Marshal.ReadIntPtr(obj);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
    }

    static IntPtr Factory()
    {
        if (_factory != IntPtr.Zero || _unavailable) return _factory;
        const string cls = "Windows.Media.Internal.AudioPolicyConfig";
        var iid = Environment.OSVersion.Version.Build >= 21390
            ? new Guid("ab3d4648-e242-459f-b02f-541c70306324")
            : new Guid("2a59116d-6c4f-45e0-a74f-707e3fef9258");
        IntPtr h = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(cls, cls.Length, out h) == 0 && RoGetActivationFactory(h, ref iid, out var f) == 0) _factory = f;
            else { _unavailable = true; Log.Warn("Per-app sound output isn't available on this version of Windows."); }
        }
        catch (Exception ex) { _unavailable = true; Log.Warn("Per-app sound output: " + ex.Message); }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
        return _factory;
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
}
