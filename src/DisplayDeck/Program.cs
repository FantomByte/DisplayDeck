using System.IO.Pipes;
using System.Runtime.InteropServices;
using DisplayDeck.Config;
using DisplayDeck.Display;
using DisplayDeck.UI;

namespace DisplayDeck;

internal static class Program
{
    // Kept from the old name (Smart Display Profile Switcher), so an old and a new copy never run at the same time.
    public static readonly string PipeName = $"SmartDisplayProfileSwitcher-{Environment.UserName}";
    const string MutexName = "Local\\SmartDisplayProfileSwitcher";

    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// <summary>
    ///   (no args) / --tray     start the tray app (or open Settings in the running one)
    ///   &lt;profile&gt;             switch to a profile (by id or name), via the running app if there is one
    ///   --list | --status      print profiles / monitors to the console
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        // After an in-app update the new exe starts while the old one is still closing: wait for it.
        int au = Array.FindIndex(args, a => a.Equals("--after-update", StringComparison.OrdinalIgnoreCase));
        if (au >= 0)
        {
            if (au + 1 < args.Length && int.TryParse(args[au + 1], out var oldPid))
                try { using var old = System.Diagnostics.Process.GetProcessById(oldPid); old.WaitForExit(20000); } catch { /* already gone */ }
            args = args.Where((_, i) => i != au && i != au + 1).ToArray();
        }

        var first = args.FirstOrDefault()?.Trim() ?? "--tray";
        if (first.Equals("--profile", StringComparison.OrdinalIgnoreCase)) first = args.ElementAtOrDefault(1) ?? "--tray";

        // Started by the app itself, with administrator rights, to install or remove the virtual display driver.
        if (first.Equals("--vdd", StringComparison.OrdinalIgnoreCase)) return VirtualDisplayInstaller.Run(args[1..]);

        if (first is "--list" or "--status" or "--audio" or "--diagnostics" or "--help" or "-h" or "/?")
        {
            AttachConsole(-1);
            Console.WriteLine();
            return PrintInfo(first);
        }

        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        bool tray = first.Equals("--tray", StringComparison.OrdinalIgnoreCase);
        bool rescue = first.Equals("--rescue", StringComparison.OrdinalIgnoreCase);

        // Workspaces and the TV need the running app (windows, pairing); pass them on.
        if (first is "--workspace" or "--tv")
        {
            var arg = args.ElementAtOrDefault(1) ?? (first == "--tv" ? "toggle" : "");
            if (isFirst) { Log.Error($"CLI: {first} needs DisplayDeck to be running."); return 1; }
            return SendToRunning($"{first[2..]} {arg}") ? 0 : 1;
        }

        if (!isFirst)
        {
            // Hand the request to the running instance.
            return SendToRunning(tray ? "show" : rescue ? "rescue" : "apply " + first) ? 0 : 1;
        }

        if (!tray)
        {
            // Not running: switch once and exit.
            var cfg = AppConfig.Load();
            var p = rescue ? cfg.RescueProfile : cfg.Find(first);
            if (rescue && p is null) return DisplayManager.ExtendAll() ? 0 : 1;
            if (p is null) { Log.Error($"CLI: unknown profile '{first}'"); return 2; }
            if (rescue)
            {
                try { DisplayManager.ApplyAsync(p).GetAwaiter().GetResult(); return 0; }
                catch (Exception ex) { Log.Error($"Rescue: {ex.Message}"); return DisplayManager.ExtendAll() ? 0 : 1; }
            }
            try
            {
                DisplayManager.ApplyAsync(p).GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(p.AudioDeviceId))
                    Audio.AudioDevices.SetDefaultWhenAvailableAsync(p.AudioDeviceId, p.AudioDeviceName, TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                Switching.ProgramRunner.OnEnter(p);
                return 0;
            }
            catch (Exception ex) { Log.Error($"CLI: {ex.Message}"); return 1; }
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Fatal: " + e.ExceptionObject);
        var app = new App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) => { Log.Error("UI: " + e.Exception); e.Handled = true; };
        app.Startup += (_, _) =>
        {
            try { AppController.Start(); }
            catch (Exception ex)
            {
                // Without this the app would keep running with no tray icon and no window.
                Log.Error("Startup failed: " + ex);
                System.Windows.MessageBox.Show($"DisplayDeck couldn't start:\n\n{ex.Message}\n\nDetails are in switcher.log.", "DisplayDeck", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                app.Shutdown(1);
            }
        };
        app.Exit += (_, _) => AppController.Instance?.Shutdown();
        app.Run();
        return 0;
    }

    static bool SendToRunning(string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(3000);
            using var w = new StreamWriter(client) { AutoFlush = true };
            w.WriteLine(command);
            return true;
        }
        catch (Exception ex) { Log.Error($"Could not reach the running app: {ex.Message}"); return false; }
    }

    static int PrintInfo(string what)
    {
        if (what is "--help" or "-h" or "/?")
        {
            Console.WriteLine("DisplayDeck [--tray | <profile id or name> | --rescue | --workspace <id or name> | --tv on|off|toggle | --list | --status | --audio | --diagnostics]");
            return 0;
        }
        if (what == "--audio")
        {
            Console.WriteLine("Sound output:");
            foreach (var d in Audio.AudioDevices.GetPlaybackDevices())
                Console.WriteLine($"{(d.IsDefault ? "*" : " ")} {d.Name}" + (d.IsDefault && Audio.AudioDevices.GetVolume(d.Id) is { } v ? $"  ({v}%)" : ""));
            Console.WriteLine("Microphones:");
            foreach (var d in Audio.AudioDevices.GetRecordingDevices())
                Console.WriteLine($"{(d.IsDefault ? "*" : " ")} {d.Name}");
            return 0;
        }
        var cfg = AppConfig.Load();
        if (what == "--diagnostics") { Console.WriteLine(Diagnostics.Build(cfg)); return 0; }
        var mons = DisplayManager.GetMonitors();
        if (what == "--list")
        {
            var cur = DisplayManager.MatchCurrent(cfg.Profiles, mons);
            foreach (var p in cfg.Profiles)
                Console.WriteLine($"{(p == cur ? "*" : " ")} {p.Id,-16} {p.Name,-34} {p.Hotkey}");
        }
        else
        {
            foreach (var m in mons)
                Console.WriteLine($"{(m.Active ? "on " : "off")} {m.HardwareId,-9} {m.FriendlyName,-16} " +
                    (m.Active ? $"{m.Width}x{m.Height}@{m.RefreshHz}Hz at {m.X},{m.Y} {m.GdiName}" + (m.HdrSupported ? $" HDR {(m.HdrEnabled ? "on" : "off")}" : "") +
                    (m.Scale > 0 ? $" scale {m.Scale}% (recommended {m.ScaleRecommended}%, max {m.ScaleMax}%)" : "") +
                    (m.GdiName is not null && Display.Ddc.GetBrightnessPercent(m.GdiName) is { } b ? $" brightness {b}%" : "") : ""));
        }
        return 0;
    }
}
