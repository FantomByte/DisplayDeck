using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace DisplayDeck.Display;

/// <summary>
/// The part of the virtual display setup that needs administrator rights. DisplayDeck starts a second copy of
/// itself with "--vdd install|remove …" through the Windows permission prompt; that copy does only this and exits.
/// </summary>
internal static class VirtualDisplayInstaller
{
    /// <summary>args: install &lt;zip&gt; &lt;sha256&gt; &lt;result file&gt;  |  remove &lt;result file&gt;</summary>
    public static int Run(string[] args)
    {
        var result = args.LastOrDefault();
        try
        {
            switch (args.ElementAtOrDefault(0))
            {
                case "install" when args.Length >= 4: Install(args[1], args[2]); break;
                case "remove": Remove(); break;
                default: throw new ArgumentException("Unknown virtual display command.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Virtual display setup: " + ex.Message);
            try { if (result is not null) File.WriteAllText(result, ex.Message); } catch { }
            return 1;
        }
    }

    static void Install(string zipPath, string sha256)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("The downloaded driver is gone. Try again.");
        if (VirtualDisplay.Sha256(zipPath) != sha256.ToLowerInvariant()) throw new InvalidOperationException("The downloaded driver doesn't match its checksum. Not installing it.");

        var work = Path.Combine(Path.GetTempPath(), "DisplayDeck-vdd-" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zipPath, work);
            var inf = Directory.GetFiles(work, "*.inf", SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidOperationException("The download doesn't contain the driver.");

            // The driver reads its settings from this folder; keep the user's file if there is one.
            var folder = VirtualDisplay.SettingsFolder;
            Directory.CreateDirectory(folder);
            var settings = Path.Combine(folder, "vdd_settings.xml");
            var shipped = Directory.GetFiles(work, "vdd_settings.xml", SearchOption.AllDirectories).FirstOrDefault();
            if (!File.Exists(settings) && shipped is not null) File.Copy(shipped, settings);

            bool exists = VirtualDisplay.FindDevice() is not null;
            if (!exists) CreateRootDevice(inf);
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, VirtualDisplay.DeviceHardwareId, inf, INSTALLFLAG_FORCE, out bool reboot))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException($"Windows didn't install the driver ({new System.ComponentModel.Win32Exception(err).Message}).");
            }
            Log.Info($"Virtual display driver {(exists ? "updated" : "installed")} from {Path.GetFileName(zipPath)}{(reboot ? "; Windows wants a restart" : "")}.");
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    /// <summary>A driver for a device that isn't plugged in anywhere needs a device to attach to: make one, as devcon install does.</summary>
    static void CreateRootDevice(string inf)
    {
        var className = new StringBuilder(64);
        if (!SetupDiGetINFClassW(inf, out var classGuid, className, className.Capacity, out _)) Fail("read the driver's INF");
        var set = SetupDiCreateDeviceInfoList(ref classGuid, IntPtr.Zero);
        if (set == new IntPtr(-1)) Fail("prepare a device");
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            if (!SetupDiCreateDeviceInfoW(set, className.ToString(), ref classGuid, null, IntPtr.Zero, DICD_GENERATE_ID, ref data)) Fail("create the device");
            var ids = Encoding.Unicode.GetBytes(VirtualDisplay.DeviceHardwareId + "\0\0");
            if (!SetupDiSetDeviceRegistryPropertyW(set, ref data, SPDRP_HARDWAREID, ids, ids.Length)) Fail("name the device");
            if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, set, ref data)) Fail("register the device");
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    static void Remove()
    {
        var dev = VirtualDisplay.FindDevice();
        if (dev is null) { Log.Info("Virtual display: nothing to remove."); return; }
        PnpUtil($"/remove-device \"{dev.InstanceId}\"");
        if (!string.IsNullOrEmpty(dev.InfName) && dev.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            PnpUtil($"/delete-driver {dev.InfName} /uninstall /force");
        Log.Info("Virtual display driver removed.");
    }

    static void PnpUtil(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 && p.ExitCode != 3010)   // 3010: done, restart needed
            throw new InvalidOperationException($"pnputil {args.Split(' ')[0]} failed: {output.Trim().Split('\n').LastOrDefault()?.Trim()}");
    }

    static void Fail(string what) =>
        throw new InvalidOperationException($"Couldn't {what} ({new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message}).");

    const int DICD_GENERATE_ID = 0x1, SPDRP_HARDWAREID = 0x1, DIF_REGISTERDEVICE = 0x19, INSTALLFLAG_FORCE = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetINFClassW(string infName, out Guid classGuid, StringBuilder className, int classNameSize, out int requiredSize);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwndParent);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string deviceName, ref Guid classGuid, string? description, IntPtr hwndParent, int flags, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int property, byte[] buffer, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(int installFunction, IntPtr set, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwndParent, string hardwareId, string fullInfPath, int installFlags, out bool rebootRequired);
}
