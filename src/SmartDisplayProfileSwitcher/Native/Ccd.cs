using System.Runtime.InteropServices;

namespace SmartDisplayProfileSwitcher.Native;

/// <summary>P/Invoke surface for the Windows CCD API (QueryDisplayConfig / SetDisplayConfig) and GDI mode changes.</summary>
internal static class Ccd
{
    [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] public struct RATIONAL { public uint Num; public uint Den; }
    [StructLayout(LayoutKind.Sequential)] public struct SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
    [StructLayout(LayoutKind.Sequential)]
    public struct TARGET_INFO
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public RATIONAL refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
    }
    [StructLayout(LayoutKind.Sequential)] public struct PATH_INFO { public SOURCE_INFO sourceInfo; public TARGET_INFO targetInfo; public uint flags; }
    [StructLayout(LayoutKind.Sequential)] public struct REGION { public uint cx; public uint cy; }
    [StructLayout(LayoutKind.Sequential)]
    public struct SIGNAL_INFO
    {
        public ulong pixelRate; public RATIONAL hSyncFreq; public RATIONAL vSyncFreq; public REGION activeSize; public REGION totalSize;
        public uint videoStandard; public uint scanLineOrdering;
    }
    [StructLayout(LayoutKind.Sequential)] public struct SOURCE_MODE { public uint width; public uint height; public uint pixelFormat; public int x; public int y; }
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct MODE_INFO
    {
        [FieldOffset(0)] public uint infoType; [FieldOffset(4)] public uint id; [FieldOffset(8)] public LUID adapterId;
        [FieldOffset(16)] public SIGNAL_INFO targetMode; [FieldOffset(16)] public SOURCE_MODE sourceMode;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TARGET_NAME
    {
        public uint type; public uint size; public LUID adapterId; public uint id;
        public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string devicePath;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SOURCE_NAME
    {
        public uint type; public uint size; public LUID adapterId; public uint id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string gdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra; public int dmFields;
        public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation; public int dmDisplayFixedOutput;
        public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption; public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
        public int dmDisplayFlags; public int dmDisplayFrequency;
        public int dmICMMethod; public int dmICMIntent; public int dmMediaType; public int dmDitherType;
        public int dmReserved1; public int dmReserved2; public int dmPanningWidth; public int dmPanningHeight;
    }

    [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths, ref uint numModes, [Out] MODE_INFO[] modes, IntPtr topologyId);
    [DllImport("user32.dll")] public static extern int SetDisplayConfig(uint numPaths, [In] PATH_INFO[]? paths, uint numModes, [In] MODE_INFO[]? modes, uint flags);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME req);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME req);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsEx(string? deviceName, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsEx(string? deviceName, IntPtr devMode, IntPtr hwnd, uint flags, IntPtr lParam);

    public const uint QDC_ALL_PATHS = 1, QDC_ONLY_ACTIVE_PATHS = 2;
    public const uint SDC_TOPOLOGY_EXTEND = 0x4, SDC_APPLY = 0x80, SDC_USE_SUPPLIED = 0x20, SDC_SAVE = 0x200, SDC_ALLOW_CHANGES = 0x400;
    public const uint PATH_ACTIVE = 1, INVALID = 0xFFFFFFFF, MODE_SOURCE = 1, MODE_TARGET = 2;
    public const uint GET_SOURCE_NAME = 1, GET_TARGET_NAME = 2;
    public const int ENUM_CURRENT_SETTINGS = -1;
    public const int DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
    public const uint CDS_UPDATEREGISTRY = 0x1, CDS_NORESET = 0x10000000;

    public static void Check(int rc, string what)
    {
        if (rc != 0) throw new InvalidOperationException($"{what} failed (Win32 error {rc}).");
    }

    public static (PATH_INFO[] paths, MODE_INFO[] modes) Query(uint flags)
    {
        for (int attempt = 0; ; attempt++)
        {
            Check(GetDisplayConfigBufferSizes(flags, out uint np, out uint nm), "GetDisplayConfigBufferSizes");
            var paths = new PATH_INFO[np];
            var modes = new MODE_INFO[nm];
            int rc = QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
            if (rc == 122 && attempt < 5) continue; // ERROR_INSUFFICIENT_BUFFER: topology changed between calls
            Check(rc, "QueryDisplayConfig");
            Array.Resize(ref paths, (int)np);
            Array.Resize(ref modes, (int)nm);
            return (paths, modes);
        }
    }

    public static TARGET_NAME? TargetName(LUID adapter, uint targetId)
    {
        var n = new TARGET_NAME { type = GET_TARGET_NAME, size = (uint)Marshal.SizeOf<TARGET_NAME>(), adapterId = adapter, id = targetId };
        if (DisplayConfigGetDeviceInfo(ref n) != 0 || string.IsNullOrEmpty(n.devicePath)) return null;
        return n;
    }

    public static string? SourceGdiName(LUID adapter, uint sourceId)
    {
        var n = new SOURCE_NAME { type = GET_SOURCE_NAME, size = (uint)Marshal.SizeOf<SOURCE_NAME>(), adapterId = adapter, id = sourceId };
        return DisplayConfigGetDeviceInfo(ref n) == 0 ? n.gdiDeviceName : null;
    }

    // ---------- HDR ----------

    [StructLayout(LayoutKind.Sequential)] public struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
    [StructLayout(LayoutKind.Sequential)] public struct COLOR_INFO { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; }
    [StructLayout(LayoutKind.Sequential)] public struct COLOR_INFO_2 { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; public uint activeColorMode; }
    [StructLayout(LayoutKind.Sequential)] public struct SET_STATE { public HEADER header; public uint value; }

    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO req);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO_2 req);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SET_STATE req);

    const uint GET_ADVANCED_COLOR_INFO = 9, SET_ADVANCED_COLOR_STATE = 10, GET_ADVANCED_COLOR_INFO_2 = 15, SET_HDR_STATE = 16;

    /// <summary>HDR support and state of a display target. Uses the Windows 11 24H2 API when present, else the older advanced-color one.</summary>
    public static (bool supported, bool enabled) GetHdr(LUID adapter, uint targetId)
    {
        var i2 = new COLOR_INFO_2 { header = new HEADER { type = GET_ADVANCED_COLOR_INFO_2, size = (uint)Marshal.SizeOf<COLOR_INFO_2>(), adapterId = adapter, id = targetId } };
        if (DisplayConfigGetDeviceInfo(ref i2) == 0)
            return ((i2.value & 0x10) != 0, (i2.value & 0x20) != 0);   // highDynamicRangeSupported, highDynamicRangeUserEnabled
        var i1 = new COLOR_INFO { header = new HEADER { type = GET_ADVANCED_COLOR_INFO, size = (uint)Marshal.SizeOf<COLOR_INFO>(), adapterId = adapter, id = targetId } };
        if (DisplayConfigGetDeviceInfo(ref i1) == 0)
            return ((i1.value & 0x1) != 0, (i1.value & 0x2) != 0);     // advancedColorSupported, advancedColorEnabled
        return (false, false);
    }

    public static bool SetHdr(LUID adapter, uint targetId, bool on)
    {
        var s = new SET_STATE { header = new HEADER { type = SET_HDR_STATE, size = (uint)Marshal.SizeOf<SET_STATE>(), adapterId = adapter, id = targetId }, value = on ? 1u : 0u };
        if (DisplayConfigSetDeviceInfo(ref s) == 0) return true;
        s.header.type = SET_ADVANCED_COLOR_STATE;
        return DisplayConfigSetDeviceInfo(ref s) == 0;
    }

    // ---------- scaling ----------
    // Undocumented device-info types that Settings › System › Display › Scale uses (types -3 and -4, on the source).
    // Values are steps relative to the monitor's recommended scale; 100% is always the lowest step.

    [StructLayout(LayoutKind.Sequential)] public struct DPI_GET { public HEADER header; public int minRel; public int curRel; public int maxRel; }
    [StructLayout(LayoutKind.Sequential)] public struct DPI_SET { public HEADER header; public int scaleRel; }
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref DPI_GET req);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref DPI_SET req);

    public static readonly int[] ScaleSteps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    /// <summary>Current, recommended and largest allowed scale in percent, or null if Windows doesn't say.</summary>
    public static (int current, int recommended, int max)? GetScale(LUID adapter, uint sourceId)
    {
        var g = new DPI_GET { header = new HEADER { type = unchecked((uint)-3), size = (uint)Marshal.SizeOf<DPI_GET>(), adapterId = adapter, id = sourceId } };
        if (DisplayConfigGetDeviceInfo(ref g) != 0) return null;
        int rec = Math.Abs(g.minRel);
        int Step(int i) => ScaleSteps[Math.Clamp(i, 0, ScaleSteps.Length - 1)];
        return (Step(rec + g.curRel), Step(rec), Step(rec + g.maxRel));
    }

    public static bool SetScale(LUID adapter, uint sourceId, int percent)
    {
        var g = new DPI_GET { header = new HEADER { type = unchecked((uint)-3), size = (uint)Marshal.SizeOf<DPI_GET>(), adapterId = adapter, id = sourceId } };
        if (DisplayConfigGetDeviceInfo(ref g) != 0) return false;
        int target = Array.FindLastIndex(ScaleSteps, s => s <= percent);
        if (target < 0) target = 0;
        int rel = Math.Clamp(target - Math.Abs(g.minRel), g.minRel, g.maxRel);
        var s = new DPI_SET { header = new HEADER { type = unchecked((uint)-4), size = (uint)Marshal.SizeOf<DPI_SET>(), adapterId = adapter, id = sourceId }, scaleRel = rel };
        return DisplayConfigSetDeviceInfo(ref s) == 0;
    }
}
