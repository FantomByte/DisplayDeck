using System.Text.Json;

namespace SmartDisplayProfileSwitcher.Config;

/// <summary>Exports profiles to a file and merges profiles from one (an export or a whole config.json).</summary>
public static class ProfileTransfer
{
    public sealed class ProfileFile
    {
        public string Format { get; set; } = "SmartDisplayProfileSwitcher.profiles";
        public string? AppVersion { get; set; }
        public List<Profile> Profiles { get; set; } = new();
    }

    public sealed record Result(int Added, int Replaced, int HotkeysDropped);

    public static int Export(string path, IReadOnlyList<Profile> profiles)
    {
        var file = new ProfileFile { AppVersion = Updates.Updater.CurrentText, Profiles = profiles.ToList() };
        File.WriteAllText(path, JsonSerializer.Serialize(file, AppConfig.Json));
        Log.Info($"Exported {profiles.Count} profile(s) to {path}.");
        return profiles.Count;
    }

    /// <summary>Reads the profiles in a file; both an export and config.json have a "profiles" list. Throws if it isn't JSON.</summary>
    public static List<Profile> Read(string path)
    {
        var list = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(path), AppConfig.Json)?.Profiles ?? [];
        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name) || p.Layout.Count == 0);
        return list;
    }

    public static int CountExisting(AppConfig c, IEnumerable<Profile> incoming) => incoming.Count(p => c.Find(p.Id) is not null);

    /// <summary>
    /// Adds the profiles to the config. A profile with an id that already exists replaces it, or with
    /// <paramref name="replace"/> false is added as "Name (imported)". Hotkeys another profile uses are dropped.
    /// </summary>
    public static Result Merge(AppConfig c, IEnumerable<Profile> incoming, bool replace)
    {
        int added = 0, replaced = 0, dropped = 0;
        foreach (var p in incoming)
        {
            var existing = string.IsNullOrWhiteSpace(p.Id) ? -1 : c.Profiles.FindIndex(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0 && !replace)
            {
                p.Name += " (imported)";
                p.Id = c.UniqueId(p.Name);
                existing = -1;
            }
            if (string.IsNullOrWhiteSpace(p.Id)) p.Id = c.UniqueId(p.Name);
            var self = existing;
            if (p.Hotkey is not null && c.Profiles.Where((x, i) => i != self).Any(x => string.Equals(x.Hotkey, p.Hotkey, StringComparison.OrdinalIgnoreCase)))
            {
                p.Hotkey = null;
                dropped++;
            }
            if (existing >= 0) { c.Profiles[existing] = p; replaced++; }
            else { c.Profiles.Add(p); added++; }
        }
        if (c.FallbackProfileId is not null && c.Find(c.FallbackProfileId) is null) c.FallbackProfileId = null;
        return new Result(added, replaced, dropped);
    }
}
