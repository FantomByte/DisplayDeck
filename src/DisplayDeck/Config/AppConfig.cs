using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DisplayDeck.Config;

public sealed class LayoutEntry
{
    public string HardwareId { get; set; } = "";      // EDID ID, e.g. GSM780D
    public string DevicePath { get; set; } = "";      // full target path; tells identical monitors apart
    public string Name { get; set; } = "";            // friendly label
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int RefreshHz { get; set; }
    public bool Primary { get; set; }
    /// <summary>Turn HDR on or off when switching; null leaves it as it is.</summary>
    public bool? Hdr { get; set; }
    /// <summary>Display scaling in percent (100, 125, 150…); null leaves it as it is.</summary>
    public int? Scale { get; set; }
    /// <summary>Brightness in percent, set over DDC/CI; null leaves it as it is.</summary>
    public int? Brightness { get; set; }
    /// <summary>MCCS input source code set over DDC/CI (e.g. 0x11 = HDMI 1); null leaves it as it is.</summary>
    public int? Input { get; set; }

    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Name) ? HardwareId : $"{Name} ({HardwareId})";
}

public sealed class Profile
{
    public string Id { get; set; } = "";              // stable slug, used for MQTT unique IDs and the CLI
    public string Name { get; set; } = "";            // shown in the tray and Home Assistant
    public string? Hotkey { get; set; }               // e.g. "Ctrl+Alt+Win+1"
    public List<LayoutEntry> Layout { get; set; } = new();

    /// <summary>Playback device to make the default; null leaves the sound output as it is.</summary>
    public string? AudioDeviceId { get; set; }
    public string? AudioDeviceName { get; set; }
    /// <summary>Volume of the sound output in percent after switching; null leaves it as it is.</summary>
    public int? Volume { get; set; }
    /// <summary>Recording device to make the default microphone; null leaves it as it is.</summary>
    public string? MicDeviceId { get; set; }
    public string? MicDeviceName { get; set; }

    /// <summary>Command, program or URL to run after switching to this profile (e.g. steam://open/bigpicture).</summary>
    public string? StartCommand { get; set; }
    /// <summary>Command to run when switching from this profile to another one (e.g. steam://close/bigpicture).</summary>
    public string? StopCommand { get; set; }
    /// <summary>When switching away, close the program StartCommand started (if no StopCommand is set).</summary>
    public bool CloseOnLeave { get; set; }

    /// <summary>Show the "keep this layout?" countdown after switching to this profile (if enabled in General).</summary>
    public bool ConfirmLayout { get; set; } = true;

    /// <summary>Program names (e.g. "moonlight") that switch to this profile when one of them starts.</summary>
    public List<string>? AutoSwitchPrograms { get; set; }
    /// <summary>Switch back to the previous profile once all of AutoSwitchPrograms have closed.</summary>
    public bool AutoSwitchBack { get; set; } = true;

    /// <summary>TV power when switching to this profile: "on" (before the screens change), "off" (after) or null to leave it.</summary>
    public string? TvPower { get; set; }

    /// <summary>TV input to switch to with this profile (LG input id such as HDMI_2), or null to leave it.</summary>
    public string? TvInput { get; set; }
    /// <summary>The input's name when it was chosen, for showing while the TV is off.</summary>
    public string? TvInputName { get; set; }

    /// <summary>Workspace to open after switching to this profile; null opens none.</summary>
    public string? WorkspaceId { get; set; }

    /// <summary>"eldenring.exe", "C:\Games\x.exe" or "\"…\"" → "eldenring".</summary>
    public static string ProgramName(string s) => Path.GetFileNameWithoutExtension(s.Trim().Trim('"').Trim());
}

public sealed class MqttSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1883;
    public string Username { get; set; } = "";
    /// <summary>Password encrypted with Windows DPAPI for the current user (base64). Never stored in plain text.</summary>
    public string ProtectedPassword { get; set; } = "";
    public string DiscoveryPrefix { get; set; } = "homeassistant";
    /// <summary>Node ID used in topics and unique IDs. Defaults to the computer name.</summary>
    public string NodeId { get; set; } = "";
    /// <summary>When each device with Home Assistant entities (sound output, app, microphone, screen) was last connected, as yyyy-MM-dd.</summary>
    public Dictionary<string, string> LastSeen { get; set; } = new();
    /// <summary>Add volume and mute entities for sound outputs and apps, and microphone mute.</summary>
    public bool SoundEntities { get; set; } = true;
    /// <summary>Remove entities of devices that haven't been connected for this many days; 0 keeps them.</summary>
    public int RemoveAfterDays { get; set; } = 30;

    [JsonIgnore]
    public string Password
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedPassword)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedPassword), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return ""; } // config copied from another user/PC: password must be re-entered
        }
        set => ProtectedPassword = string.IsNullOrEmpty(value) ? "" :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    [JsonIgnore] public string EffectiveNodeId => string.IsNullOrWhiteSpace(NodeId) ? Environment.MachineName.ToLowerInvariant() : NodeId.Trim().ToLowerInvariant();

    // Must stay the same as before the rename, or saved passwords can't be read.
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SmartDisplayProfileSwitcher.mqtt");
}

public sealed class AppConfig
{
    public List<Profile> Profiles { get; set; } = new();
    public MqttSettings Mqtt { get; set; } = new();
    public int PollSeconds { get; set; } = 5;
    public bool ShowNotifications { get; set; } = true;
    /// <summary>When to ask "keep this layout?" after a switch: Off, Local (hotkey, tray, settings) or Always.</summary>
    public string ConfirmMode { get; set; } = "Local";
    public int ConfirmSeconds { get; set; } = 15;
    public bool CheckForUpdates { get; set; } = true;
    public string? SkippedVersion { get; set; }
    /// <summary>Also update to test versions (GitHub pre-releases such as v0.9.0-beta.1).</summary>
    public bool PreReleases { get; set; }
    /// <summary>Put windows back where they were when switching back to a profile.</summary>
    public bool RestoreWindows { get; set; } = true;
    /// <summary>Profile to switch to when no screen is on (e.g. the virtual display); null does nothing.</summary>
    public string? FallbackProfileId { get; set; }
    /// <summary>What to do with the screens while Steam Remote Play streams from this PC; null does nothing.</summary>
    public StreamSettings? SteamStream { get; set; }
    /// <summary>Port on 127.0.0.1 for the Stream Deck plugin.</summary>
    public int StreamDeckPort { get; set; } = 47821;
    /// <summary>Secret the Stream Deck plugin sends with every request; created on first start.</summary>
    public string? ApiToken { get; set; }

    /// <summary>Shortcut that always works, even if other hotkeys clash: back to the rescue profile without asking.</summary>
    public string RescueHotkey { get; set; } = "Ctrl+Alt+Win+Home";
    /// <summary>Profile the rescue shortcut switches to; null picks the profile called "Default", else the first one.</summary>
    public string? RescueProfileId { get; set; }

    /// <summary>The profile the rescue shortcut goes to.</summary>
    public Profile? RescueProfile => RescueProfileId == "*all" ? null :
        Profiles.FirstOrDefault(p => p.Id == RescueProfileId)
        ?? Profiles.FirstOrDefault(p => string.Equals(p.Name, "Default", StringComparison.OrdinalIgnoreCase))
        ?? Profiles.FirstOrDefault();

    /// <summary>Send a listed program's sound to the sound device of the screen its window is on.</summary>
    public bool SoundFollowsWindow { get; set; }
    /// <summary>Program names (without .exe) whose sound follows their window.</summary>
    public List<string>? SoundFollowsPrograms { get; set; }
    /// <summary>Sound device for each screen, by monitor hardware ID. Screens not listed use the default output.</summary>
    public List<ScreenSound> ScreenSounds { get; set; } = new();

    /// <summary>The TV this app turns on and off; null if none is set up.</summary>
    public TvSettings? Tv { get; set; }

    /// <summary>Named sets of programs, each opened and placed on a given screen.</summary>
    public List<Workspace> Workspaces { get; set; } = new();

    public Workspace? FindWorkspace(string idOrName) =>
        Workspaces.FirstOrDefault(w => string.Equals(w.Id, idOrName, StringComparison.OrdinalIgnoreCase))
        ?? Workspaces.FirstOrDefault(w => string.Equals(w.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    public string UniqueWorkspaceId(string name)
    {
        var baseId = Slugify(name); var id = baseId; int n = 2;
        while (Workspaces.Any(w => string.Equals(w.Id, id, StringComparison.OrdinalIgnoreCase))) id = $"{baseId}-{n++}";
        return id;
    }

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Portable: config.json next to the exe. Falls back to %APPDATA% if that folder isn't writable.</summary>
    public static string Folder { get; } = ResolveFolder();
    public static string FilePath => Path.Combine(Folder, "config.json");

    static string ResolveFolder()
    {
        var exeDir = AppContext.BaseDirectory;
        try
        {
            var probe = Path.Combine(exeDir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return exeDir;
        }
        catch
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "DisplayDeck");
            var oldDir = Path.Combine(appData, "SmartDisplayProfileSwitcher");   // before the rename
            if (!Directory.Exists(dir) && File.Exists(Path.Combine(oldDir, "config.json"))) dir = oldDir;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    static string BackupPath => Path.Combine(Folder, "config.last-good.json");

    /// <summary>Set when config.json couldn't be read at startup: what happened, for the user.</summary>
    public static string? LoadProblem { get; private set; }

    /// <summary>
    /// Reads config.json. A file that can't be read (for example after a hand edit) is kept as
    /// config.broken-&lt;time&gt;.json, and the last settings that loaded fine are used instead.
    /// </summary>
    public static AppConfig Load()
    {
        if (!File.Exists(FilePath)) return new AppConfig();
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex) { LoadProblem = $"config.json couldn't be opened ({ex.Message}). Using default settings for now."; return new AppConfig(); }
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(text, Json) ?? new AppConfig();
            try { if (!File.Exists(BackupPath) || File.ReadAllText(BackupPath) != text) File.WriteAllText(BackupPath, text); } catch { /* backup is best effort */ }
            return cfg;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            var broken = Path.Combine(Folder, $"config.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Move(FilePath, broken); } catch { broken = FilePath; }
            var why = ex is JsonException je && je.LineNumber is { } line ? $"line {line + 1}: {ShortReason(je)}" : ex.Message;
            var kept = $"The broken file was kept as {Path.GetFileName(broken)}.";
            Log.Error($"config.json couldn't be read ({why}). {kept}");
            try
            {
                if (File.Exists(BackupPath) && JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(BackupPath), Json) is { } good)
                {
                    File.Copy(BackupPath, FilePath, overwrite: true);
                    LoadProblem = $"config.json couldn't be read ({why}), so DisplayDeck went back to the last settings that worked. {kept}";
                    return good;
                }
            }
            catch { /* the backup is broken too */ }
            LoadProblem = $"config.json couldn't be read ({why}), and there are no earlier settings to go back to, so DisplayDeck starts fresh. {kept}";
            return new AppConfig();
        }
    }

    static string ShortReason(JsonException ex)
    {
        var m = ex.Message;
        var cut = m.IndexOf(" Path:", StringComparison.Ordinal);
        return (cut > 0 ? m[..cut] : m).TrimEnd('.');
    }

    public void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public Profile? Find(string idOrName) =>
        Profiles.FirstOrDefault(p => string.Equals(p.Id, idOrName, StringComparison.OrdinalIgnoreCase))
        ?? Profiles.FirstOrDefault(p => string.Equals(p.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    public static string Slugify(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) ? c : '-');
        var s = string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? "profile" : s;
    }

    public string UniqueId(string name, Profile? except = null)
    {
        var baseId = Slugify(name); var id = baseId; int n = 2;
        while (Profiles.Any(p => p != except && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))) id = $"{baseId}-{n++}";
        return id;
    }
}

/// <summary>A TV turned on with Wake-on-LAN and off over its network control connection (LG webOS).</summary>
public sealed class TvSettings
{
    public string Name { get; set; } = "TV";
    /// <summary>IP address or host name.</summary>
    public string Host { get; set; } = "";
    /// <summary>Network (MAC) address, for Wake-on-LAN.</summary>
    public string? Mac { get; set; }
    /// <summary>Monitor hardware ID of the TV (e.g. GSMC0C8), so the app knows when its screen has come up.</summary>
    public string? HardwareId { get; set; }
    /// <summary>
    /// "screen": turning off only blanks the screen (the TV stays on, wakes instantly; good for OLEDs used as a monitor).
    /// Null: standby, as with the remote's power button.
    /// </summary>
    public string? OffMode { get; set; }
    [JsonIgnore] public bool ScreenOffOnly => string.Equals(OffMode, "screen", StringComparison.OrdinalIgnoreCase);
    /// <summary>Key the TV gave when pairing, encrypted with Windows DPAPI for the current user.</summary>
    public string? ProtectedClientKey { get; set; }

    [JsonIgnore]
    public string? ClientKey
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedClientKey)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedClientKey), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return null; }
        }
        set => ProtectedClientKey = string.IsNullOrEmpty(value) ? null :
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DisplayDeck.tv");
}

/// <summary>What to do when a stream starts.</summary>
public class StreamTarget
{
    /// <summary>"virtual": only the virtual screen. "screen": only <see cref="Screen"/>. "profile": switch to <see cref="ProfileId"/>. "off" (or anything else) does nothing.</summary>
    public string Mode { get; set; } = "virtual";
    /// <summary>Monitor hardware ID for "screen".</summary>
    public string? Screen { get; set; }
    public string? ScreenName { get; set; }
    public string? ProfileId { get; set; }

    [JsonIgnore] public bool Enabled => Mode is "virtual" or "screen" or "profile";
}

/// <summary>Screens to use while Steam Remote Play streams from this PC.</summary>
public sealed class StreamSettings : StreamTarget
{
    /// <summary>For "virtual": size the virtual screen to the streaming device's resolution.</summary>
    public bool MatchResolution { get; set; } = true;
    /// <summary>Put the screens back as they were when the stream ends.</summary>
    public bool SwitchBack { get; set; } = true;
    /// <summary>A different target for a device, by the name the streaming app gives it (e.g. "steamdeck").</summary>
    public Dictionary<string, StreamTarget> Devices { get; set; } = new();
    /// <summary>Devices that have streamed from this PC, so they can be picked in Settings.</summary>
    public List<string> SeenDevices { get; set; } = new();

    /// <summary>The target for a device: its own, or the default. Names are matched ignoring case (JSON loading drops a dictionary's comparer).</summary>
    public StreamTarget For(string? device) =>
        device is null ? this : Devices.FirstOrDefault(d => string.Equals(d.Key, device, StringComparison.OrdinalIgnoreCase)).Value ?? this;

    [JsonIgnore] public bool AnyEnabled => Enabled || Devices.Values.Any(d => d.Enabled);
}

/// <summary>A named set of programs, each opened if needed and placed on a screen.</summary>
public sealed class Workspace
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Hotkey { get; set; }
    public List<WorkspaceApp> Apps { get; set; } = new();
}

public sealed class WorkspaceApp
{
    /// <summary>Program to start if it isn't running: a path, shortcut or URL, optionally with arguments.</summary>
    public string Command { get; set; } = "";
    /// <summary>Process name (without .exe) to look for; empty uses the program's file name.</summary>
    public string? ProcessName { get; set; }
    /// <summary>Only windows whose title contains this, for programs with several windows.</summary>
    public string? TitleContains { get; set; }
    /// <summary>Monitor hardware ID of the screen to put it on; null keeps the screen it's on.</summary>
    public string? Screen { get; set; }
    public string? ScreenName { get; set; }
    /// <summary>Maximized, Left, Right, Top, Bottom, LeftThird, CenterThird, RightThird, Center or Custom.</summary>
    public string Placement { get; set; } = "Maximized";
    /// <summary>For Custom: position and size as a percentage of the screen's work area.</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 100;
    public double Height { get; set; } = 100;

    [JsonIgnore] public string EffectiveProcessName =>
        !string.IsNullOrWhiteSpace(ProcessName) ? ProcessName.Trim() : Switching.ProgramRunner.ProgramNameOf(Command) ?? "";
}

/// <summary>The sound device that plays a program's sound while its window is on this screen.</summary>
public class ScreenSound
{
    public string HardwareId { get; set; } = "";
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
}
