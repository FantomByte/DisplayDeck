using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartDisplayProfileSwitcher.Config;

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

    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Name) ? HardwareId : $"{Name} ({HardwareId})";
}

public sealed class Profile
{
    public string Id { get; set; } = "";              // stable slug, used for MQTT unique IDs and the CLI
    public string Name { get; set; } = "";            // shown in the tray and Home Assistant
    public string? Hotkey { get; set; }               // e.g. "Ctrl+Alt+Win+1"
    public List<LayoutEntry> Layout { get; set; } = new();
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

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SmartDisplayProfileSwitcher.mqtt");
}

public sealed class AppConfig
{
    public List<Profile> Profiles { get; set; } = new();
    public MqttSettings Mqtt { get; set; } = new();
    public int PollSeconds { get; set; } = 5;
    public bool ShowNotifications { get; set; } = true;

    static readonly JsonSerializerOptions Json = new()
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
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmartDisplayProfileSwitcher");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static AppConfig Load()
    {
        if (!File.Exists(FilePath)) return new AppConfig();
        return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? new AppConfig();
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
