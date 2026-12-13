using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using SmartDisplayProfileSwitcher.Config;

namespace SmartDisplayProfileSwitcher.Integrations;

/// <summary>
/// Builds the Stream Deck plugin from the files embedded in the exe and opens it, so the Stream Deck app installs it.
/// The plugin gets the port and secret token of this app's local connection in config.js.
/// </summary>
public static class StreamDeckPlugin
{
    public const string Uuid = "com.fantombyte.displayprofiles";
    const string ResourcePrefix = "StreamDeck/";

    public static bool StreamDeckInstalled =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Elgato", "StreamDeck", "StreamDeck.exe"))
        || Directory.Exists(PluginsFolder);

    static string PluginsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "Plugins");

    public static bool Installed => Directory.Exists(Path.Combine(PluginsFolder, Uuid + ".sdPlugin"));

    /// <summary>Writes the .streamDeckPlugin file (a zip) and returns its path.</summary>
    public static string Build(AppConfig cfg)
    {
        var path = Path.Combine(Path.GetTempPath(), "DisplayProfiles.streamDeckPlugin");
        if (File.Exists(path)) File.Delete(path);
        var asm = Assembly.GetExecutingAssembly();
        var version = asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in asm.GetManifestResourceNames())
            {
                var rel = name.Replace('\\', '/');
                if (!rel.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                rel = rel[ResourcePrefix.Length..];
                using var src = asm.GetManifestResourceStream(name)!;
                var entry = zip.CreateEntry($"{Uuid}.sdPlugin/{rel}");
                using var dst = entry.Open();
                if (rel == "manifest.json")
                {
                    var text = new StreamReader(src).ReadToEnd().Replace("__VERSION__", version + ".0");
                    dst.Write(Encoding.UTF8.GetBytes(text));
                }
                else src.CopyTo(dst);
            }
            var config = zip.CreateEntry($"{Uuid}.sdPlugin/config.js");
            using var w = new StreamWriter(config.Open(), new UTF8Encoding(false));
            w.Write($"window.DP = {{ port: {cfg.StreamDeckPort}, token: \"{cfg.ApiToken}\" }};\n");
        }
        return path;
    }

    /// <summary>Builds the plugin and opens it; the Stream Deck app then installs (or updates) it.</summary>
    public static void Install(AppConfig cfg)
    {
        var path = Build(cfg);
        Log.Info("Opening the Stream Deck plugin for installation.");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
