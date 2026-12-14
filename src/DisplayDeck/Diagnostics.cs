using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using DisplayDeck.Config;
using DisplayDeck.Display;
using Microsoft.Win32;

namespace DisplayDeck;

/// <summary>
/// A plain-text report for bug reports: versions, screens, graphics drivers, profiles, settings and the end of the log.
/// Leaves out the user name, PC name, IP and MAC addresses, passwords, keys and the TV's address.
/// </summary>
public static class Diagnostics
{
    public static string Build(AppConfig cfg)
    {
        var sb = new StringBuilder();
        sb.AppendLine("### DisplayDeck diagnostics");
        sb.AppendLine($"DisplayDeck {Updates.Updater.CurrentText}");
        sb.AppendLine($"{WindowsVersion()} · {RuntimeInformation.FrameworkDescription} · {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"Settings: {(AppConfig.Folder.StartsWith(AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "next to the app (portable)" : "in AppData")}");
        sb.AppendLine();

        sb.AppendLine("**Screens**");
        Section(sb, () =>
        {
            foreach (var m in DisplayManager.GetMonitors())
            {
                var line = $"- {(m.Active ? "on " : "off")} {m.HardwareId} \"{m.FriendlyName}\"";
                if (m.Active)
                {
                    line += $" {m.Width}x{m.Height}@{m.RefreshHz}Hz at {m.X},{m.Y}";
                    if (m.HdrSupported) line += $", HDR {(m.HdrEnabled ? "on" : "off")}";
                    if (m.Scale > 0) line += $", scale {m.Scale}%";
                    if (VirtualDisplay.IsVirtual(m.HardwareId)) line += ", virtual";
                    else if (m.GdiName is not null) line += Ddc.GetBrightnessPercent(m.GdiName) is { } b ? $", brightness {b}%" : ", no DDC/CI";
                }
                sb.AppendLine(line);
            }
        });

        sb.AppendLine("**Graphics drivers**");
        Section(sb, () =>
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? [])
            {
                using var k = cls!.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is not string desc) continue;
                sb.AppendLine($"- {desc} {k.GetValue("DriverVersion")} ({k.GetValue("DriverDate")})");
            }
        });
        Section(sb, () =>
        {
            var vdd = VirtualDisplay.FindDevice();
            sb.AppendLine(vdd is null ? "- Virtual Display Driver: not installed"
                : $"- Virtual Display Driver {vdd.DriverVersion}{(vdd.Disabled ? ", disabled" : "")}{(VirtualDisplay.IsRunning() ? ", running" : ", not running")}");
        });
        sb.AppendLine();

        sb.AppendLine("**Profiles**");
        foreach (var p in cfg.Profiles)
        {
            sb.AppendLine($"- {p.Id} \"{p.Name}\"{(p.Hotkey is null ? "" : " " + p.Hotkey)}{(p.AutoSwitchPrograms is { Count: > 0 } a ? " · starts with " + string.Join(", ", a) : "")}");
            foreach (var e in p.Layout)
            {
                var extra = new List<string>();
                if (e.Primary) extra.Add("main");
                if (e.Hdr is { } h) extra.Add("HDR " + (h ? "on" : "off"));
                if (e.Scale is { } s) extra.Add($"scale {s}%");
                if (e.Brightness is { } br) extra.Add($"brightness {br}%");
                if (e.Input is { } i) extra.Add(Ddc.InputName(i));
                sb.AppendLine($"  - {e.HardwareId} {(e.Width > 0 ? $"{e.Width}x{e.Height}@{e.RefreshHz}Hz at {e.X},{e.Y}" : "automatic")}{(extra.Count > 0 ? " · " + string.Join(", ", extra) : "")}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("**Settings**");
        sb.AppendLine($"- Keep-layout question: {cfg.ConfirmMode}, {cfg.ConfirmSeconds} s · check every {cfg.PollSeconds} s · put windows back: {OnOff(cfg.RestoreWindows)}");
        sb.AppendLine($"- Rescue: {cfg.RescueProfileId ?? "-"} · when no screen is on: {cfg.FallbackProfileId ?? "-"}");
        sb.AppendLine($"- When Steam streams: {(cfg.SteamStream is { Enabled: true } st ? st.Mode + (st.Mode == "screen" ? " " + st.Screen : st.Mode == "profile" ? " " + st.ProfileId : "") + (st.SwitchBack ? ", switch back" : "") : "off")}" +
            (cfg.SteamStream is { Devices.Count: > 0 } sd ? $"; {sd.Devices.Count} device(s) with their own choice: " + string.Join(", ", sd.Devices.Values.Select(d => d.Mode)) : ""));
        sb.AppendLine($"- Sound follows the window: {OnOff(cfg.SoundFollowsWindow)} · TV: {(cfg.Tv is { } tv ? $"set up ({tv.HardwareId ?? "no screen"}{(tv.ScreenOffOnly ? ", screen off only" : "")})" : "no")}");
        sb.AppendLine($"- Home Assistant: {(cfg.Mqtt.Enabled ? "on" : "off")} · Stream Deck plugin: {(Integrations.StreamDeckPlugin.Installed ? "installed" : "not installed")} · workspaces: {cfg.Workspaces.Count}");
        sb.AppendLine();

        sb.AppendLine("**Sound**");
        Section(sb, () =>
        {
            foreach (var d in Audio.AudioDevices.GetPlaybackDevices()) sb.AppendLine($"- {(d.IsDefault ? "* " : "")}{d.Name}");
            foreach (var d in Audio.AudioDevices.GetRecordingDevices()) sb.AppendLine($"- mic: {(d.IsDefault ? "* " : "")}{d.Name}");
        });
        sb.AppendLine();

        sb.AppendLine("**Log (last 60 lines)**");
        sb.AppendLine("```");
        Section(sb, () =>
        {
            using var fs = new FileStream(Log.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            foreach (var l in sr.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(60)) sb.AppendLine(l);
        });
        sb.AppendLine("```");
        return Redact(sb.ToString(), cfg);
    }

    static string OnOff(bool b) => b ? "on" : "off";

    static void Section(StringBuilder sb, Action fill)
    {
        try { fill(); }
        catch (Exception ex) { sb.AppendLine($"- (couldn't read: {ex.Message})"); }
    }

    static string WindowsVersion()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = Environment.OSVersion.Version.Build;
            var name = build >= 22000 ? "Windows 11" : "Windows 10";
            return $"{name} {k?.GetValue("DisplayVersion")} (build {build}.{k?.GetValue("UBR")})";
        }
        catch { return Environment.OSVersion.VersionString; }
    }

    static readonly Regex Ipv4 = new(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", RegexOptions.Compiled);
    static readonly Regex Mac = new(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled);

    /// <summary>Takes out what could identify the person or their network before the report leaves the PC.</summary>
    public static string Redact(string text, AppConfig cfg)
    {
        foreach (var secret in new[] { cfg.Mqtt.Host, cfg.Mqtt.Username, cfg.Tv?.Host, cfg.Tv?.Mac, cfg.ApiToken })
            if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 3) text = text.Replace(secret, "<hidden>", StringComparison.OrdinalIgnoreCase);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length >= 3) text = Regex.Replace(text, $@"\b{Regex.Escape(Environment.UserName)}\b", "<user>", RegexOptions.IgnoreCase);
        if (Environment.MachineName.Length >= 3) text = Regex.Replace(text, $@"\b{Regex.Escape(Environment.MachineName)}\b", "<pc>", RegexOptions.IgnoreCase);
        // Driver versions like 26.12.3.103 look like IP addresses, so only local-network addresses (the ones the log mentions) are hidden.
        text = Ipv4.Replace(text, m =>
        {
            var o = m.Value.Split('.').Select(int.Parse).ToArray();
            bool local = o[0] == 10 || o[0] == 127 || (o[0] == 192 && o[1] == 168) || (o[0] == 172 && o[1] is >= 16 and <= 31)
                         || (o[0] == 169 && o[1] == 254) || (o[0] == 100 && o[1] is >= 64 and <= 127);
            return local && o.All(x => x <= 255) ? "<ip>" : m.Value;
        });
        return Mac.Replace(text, "<mac>");
    }
}
