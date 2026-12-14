using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DisplayDeck.Display;

/// <summary>The installed Virtual Display Driver, as Windows knows it.</summary>
public sealed record VddDevice(string InstanceId, bool Disabled, Version? DriverVersion, DateTime? DriverDate, string? InfName);

/// <summary>A published driver release, already downloaded and checked against GitHub's hash.</summary>
public sealed record VddRelease(string Tag, Version DriverVersion, DateTime Published, string ZipPath, string Sha256, string PageUrl);

/// <summary>A resolution and refresh rate the virtual screens offer.</summary>
public sealed record VddMode(int Width, int Height, int RefreshHz)
{
    public override string ToString() => $"{Width} × {Height}";
}

/// <summary>What vdd_settings.xml says: how many virtual screens, their resolutions and the refresh rates all of them get.</summary>
public sealed class VddSettings
{
    public int Count { get; set; } = 1;
    public List<(int Width, int Height, int RefreshHz)> Resolutions { get; } = new();
    public List<int> RefreshRates { get; } = new();

    public bool Offers(int w, int h, int hz) =>
        Resolutions.Any(r => r.Width == w && r.Height == h && (hz <= 0 || r.RefreshHz == hz || RefreshRates.Contains(hz)));
}

/// <summary>
/// Virtual Display Driver (VDD) by MikeTheTech / VirtualDrivers, MIT license:
/// https://github.com/VirtualDrivers/Virtual-Display-Driver. DisplayDeck doesn't ship it; it downloads the
/// signed driver-only package from the project's own releases when the user asks, and drives it through its
/// settings file and its named pipe.
/// </summary>
public static class VirtualDisplay
{
    public const string Repo = "VirtualDrivers/Virtual-Display-Driver";
    public const string ProjectUrl = $"https://github.com/{Repo}";
    public const string DeviceHardwareId = @"Root\MttVDD";
    /// <summary>EDID ID of the screens the driver makes.</summary>
    public const string MonitorHardwareId = "MTT1337";
    const string PipeName = "MTTVirtualDisplayPipe";
    const string DefaultFolder = @"C:\VirtualDisplayDriver";
    const string RegKey = @"SOFTWARE\MikeTheTech\VirtualDisplayDriver";

    public static bool IsVirtual(string? hardwareId) => string.Equals(hardwareId, MonitorHardwareId, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- installed driver

    /// <summary>The driver's device, or null if it isn't installed. Read from the registry, so no admin rights needed.</summary>
    public static VddDevice? FindDevice()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\DISPLAY");
            if (root is null) return null;
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("HardwareID") is not string[] hw || !hw.Any(h => string.Equals(h, DeviceHardwareId, StringComparison.OrdinalIgnoreCase))) continue;
                bool disabled = k.GetValue("ConfigFlags") is int flags && (flags & 0x1) != 0;   // CONFIGFLAG_DISABLED
                Version? ver = null; DateTime? date = null; string? inf = null;
                if (k.GetValue("Driver") is string drv)
                {
                    using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + drv);
                    if (Version.TryParse(cls?.GetValue("DriverVersion") as string, out var v)) ver = v;
                    if (DateTime.TryParseExact(cls?.GetValue("DriverDate") as string, "M-d-yyyy", null, System.Globalization.DateTimeStyles.None, out var d)) date = d;
                    inf = cls?.GetValue("InfPath") as string;
                }
                return new VddDevice(@"ROOT\DISPLAY\" + name, disabled, ver, date, inf);
            }
        }
        catch (Exception ex) { Log.Warn("Virtual display: " + ex.Message); }
        return null;
    }

    /// <summary>The driver is loaded and listening (its pipe exists).</summary>
    public static bool IsRunning()
    {
        try { return Directory.GetFiles(@"\\.\pipe\", PipeName).Length > 0; }
        catch { return false; }
    }

    // ---------------------------------------------------------------- settings file

    public static string SettingsFolder
    {
        get
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(RegKey);
                if (k?.GetValue("VDDPATH") is string p && !string.IsNullOrWhiteSpace(p)) return p.Trim();
            }
            catch { }
            return DefaultFolder;
        }
    }

    public static string SettingsPath => Path.Combine(SettingsFolder, "vdd_settings.xml");

    public static VddSettings? ReadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return Parse(XDocument.Load(SettingsPath));
        }
        catch (Exception ex) { Log.Warn("Virtual display settings: " + ex.Message); return null; }
    }

    static VddSettings Parse(XDocument doc)
    {
        var s = new VddSettings();
        var root = doc.Root!;
        if (int.TryParse(root.Element("monitors")?.Element("count")?.Value.Trim(), out var n)) s.Count = n;
        foreach (var r in root.Element("resolutions")?.Elements("resolution") ?? [])
            if (int.TryParse(r.Element("width")?.Value.Trim(), out var w) && int.TryParse(r.Element("height")?.Value.Trim(), out var h))
                s.Resolutions.Add((w, h, Hz(r.Element("refresh_rate")?.Value)));
        foreach (var g in root.Element("global")?.Elements("g_refresh_rate") ?? [])
            if (Hz(g.Value) is > 0 and var hz && !s.RefreshRates.Contains(hz)) s.RefreshRates.Add(hz);
        return s;
    }

    static int Hz(string? s) => double.TryParse(s?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? (int)Math.Round(d) : 0;

    /// <summary>
    /// Writes the screen count, resolutions and refresh rates into vdd_settings.xml, leaving every other setting
    /// (and the file's comments) as it was. Returns false if nothing changed.
    /// </summary>
    public static bool WriteSettings(VddSettings want)
    {
        var path = SettingsPath;
        var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        var before = doc.ToString(SaveOptions.DisableFormatting);

        var monitors = root.Element("monitors") ?? Add(root, "monitors");
        (monitors.Element("count") ?? Add(monitors, "count")).Value = Math.Clamp(want.Count, 1, 8).ToString();

        var res = root.Element("resolutions") ?? Add(root, "resolutions");
        var have = Parse(doc).Resolutions;
        if (!have.SequenceEqual(want.Resolutions))
        {
            res.RemoveNodes();
            foreach (var (w, h, hz) in want.Resolutions)
            {
                res.Add(new XText("\n        "));
                res.Add(new XElement("resolution",
                    new XText("\n            "), new XElement("width", w),
                    new XText("\n            "), new XElement("height", h),
                    new XText("\n            "), new XElement("refresh_rate", hz > 0 ? hz : 60),
                    new XText("\n        ")));
            }
            res.Add(new XText("\n    "));
        }

        var global = root.Element("global") ?? Add(root, "global");
        var rates = global.Elements("g_refresh_rate").Select(e => Hz(e.Value)).ToList();
        if (!rates.SequenceEqual(want.RefreshRates))
        {
            // Keep the comments and their layout; drop each rate with the indentation in front of it.
            foreach (var e in global.Elements("g_refresh_rate").ToList())
            {
                if (e.PreviousNode is XText t && string.IsNullOrWhiteSpace(t.Value)) t.Remove();
                e.Remove();
            }
            var indent = global.Nodes().OfType<XText>().FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Value))?.Value ?? "\n        ";
            var closing = "\n    ";
            if (global.LastNode is XText tail && string.IsNullOrWhiteSpace(tail.Value)) { closing = tail.Value; tail.Remove(); }
            foreach (var hz in want.RefreshRates)
                global.Add(new XText(indent), new XElement("g_refresh_rate", hz));
            global.Add(new XText(closing));
        }

        if (doc.ToString(SaveOptions.DisableFormatting) == before) return false;
        try
        {
            using var w = new StreamWriter(path, false, new UTF8Encoding(false));
            doc.Save(w, SaveOptions.DisableFormatting);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"DisplayDeck isn't allowed to change {path}. Reinstalling the driver from DisplayDeck fixes this.");
        }
        Log.Info($"Virtual display settings: {want.Count} screen(s), {string.Join(", ", want.Resolutions.Select(r => $"{r.Width}x{r.Height}"))}, {string.Join("/", want.RefreshRates)} Hz.");
        return true;

        static XElement Add(XElement parent, string name) { var e = new XElement(name); parent.Add(e); return e; }
    }

    /// <summary>Asks the running driver to read its settings again; the virtual screens briefly disappear and come back.</summary>
    public static void Reload() => Send("RELOAD_DRIVER");

    static void Send(string command)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
        try { pipe.Connect(3000); }
        catch (TimeoutException) { throw new InvalidOperationException("The virtual display driver isn't running. Check that it's enabled in Device Manager."); }
        var bytes = Encoding.Unicode.GetBytes(command);
        pipe.Write(bytes, 0, bytes.Length);
        pipe.Flush();
        Log.Info($"Virtual display: sent {command}.");
    }

    /// <summary>
    /// Before switching to a profile with virtual screens: make sure the driver offers each screen's resolution and
    /// refresh rate, and enough screens. Returns true if the driver was restarted (the screens need a moment to return).
    /// </summary>
    public static bool EnsureModes(IReadOnlyList<(int Width, int Height, int RefreshHz)> screens)
    {
        if (screens.Count == 0 || FindDevice() is null) return false;
        var s = ReadSettings();
        if (s is null) return false;
        bool change = false;
        if (s.Count < screens.Count) { s.Count = screens.Count; change = true; }
        foreach (var (w, h, hz) in screens.Where(x => x.Width > 0 && x.Height > 0))
        {
            if (!s.Resolutions.Any(r => r.Width == w && r.Height == h)) { s.Resolutions.Add((w, h, hz > 0 ? hz : 60)); change = true; }
            else if (hz > 0 && !s.Offers(w, h, hz)) { s.RefreshRates.Add(hz); change = true; }
        }
        if (!change) return false;
        s.RefreshRates.Sort();
        if (!WriteSettings(s)) return false;
        Reload();
        return true;
    }

    // ---------------------------------------------------------------- releases

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DisplayDeck/{Updates.Updater.CurrentText}");
        return c;
    }

    static string AssetName => RuntimeInformation.OSArchitecture == Architecture.Arm64
        ? "VirtualDisplayDriver-ARM64.Driver.Only.zip"
        : "VirtualDisplayDriver-x64.Driver.Only.zip";

    /// <summary>
    /// Finds the latest release, downloads its signed driver-only package (about 200 KB) and checks it against the
    /// SHA-256 hash GitHub lists for it. The driver version comes from the package's INF.
    /// </summary>
    public static async Task<VddRelease> GetLatestAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        var tag = r.GetProperty("tag_name").GetString() ?? "";
        var published = r.TryGetProperty("published_at", out var p) && p.TryGetDateTime(out var pd) ? pd : DateTime.UtcNow;
        string? url = null, sha = null;
        foreach (var a in r.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
            url = a.GetProperty("browser_download_url").GetString();
            if (a.TryGetProperty("digest", out var d) && d.GetString() is { } dg && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = dg[7..].ToLowerInvariant();
        }
        if (url is null) throw new InvalidOperationException($"The latest release ({tag}) has no {AssetName}.");
        if (sha is null) throw new InvalidOperationException($"GitHub doesn't list a checksum for {AssetName}, so it can't be checked. Not installing it.");

        var dir = Path.Combine(Path.GetTempPath(), "DisplayDeck-vdd");
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, $"{SafeName(tag)}-{AssetName}");
        if (!File.Exists(zip) || Sha256(zip) != sha)
        {
            var tmp = zip + ".part";
            using (var dl = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                dl.EnsureSuccessStatusCode();
                await using var fs = File.Create(tmp);
                await dl.Content.CopyToAsync(fs, ct);
            }
            if (Sha256(tmp) != sha) { File.Delete(tmp); throw new InvalidOperationException("The download doesn't match the checksum GitHub lists for it. Not installing it."); }
            File.Move(tmp, zip, overwrite: true);
        }
        var ver = InfVersion(zip) ?? throw new InvalidOperationException("The download doesn't contain the driver.");
        return new VddRelease(tag, ver, published, zip, sha, r.GetProperty("html_url").GetString() ?? ProjectUrl + "/releases");
    }

    static string SafeName(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_'));

    public static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    static Version? InfVersion(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var inf = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase));
        if (inf is null) return null;
        using var sr = new StreamReader(inf.Open());
        var m = Regex.Match(sr.ReadToEnd(), @"DriverVer\s*=\s*[\d/]+\s*,\s*([\d.]+)", RegexOptions.IgnoreCase);
        return m.Success && Version.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    // ---------------------------------------------------------------- install / remove (needs admin)

    /// <summary>Installs or updates the driver from a downloaded release. Windows asks for administrator permission.</summary>
    public static Task InstallAsync(VddRelease r) => RunElevatedAsync("install", r.ZipPath, r.Sha256);

    /// <summary>Removes the virtual screens and the driver. The settings folder stays.</summary>
    public static Task RemoveAsync() => RunElevatedAsync("remove");

    static async Task RunElevatedAsync(params string[] args)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find DisplayDeck.exe.");
        var result = Path.Combine(Path.GetTempPath(), $"DisplayDeck-vdd-{Guid.NewGuid():N}.txt");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        psi.ArgumentList.Add("--vdd");
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(result);
        Process? proc;
        try { proc = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        { throw new InvalidOperationException("Windows didn't get permission, so nothing was changed."); }
        if (proc is null) throw new InvalidOperationException("Couldn't start the installer.");
        using (proc)
        {
            await proc.WaitForExitAsync();
            string msg = "";
            try { if (File.Exists(result)) { msg = File.ReadAllText(result).Trim(); File.Delete(result); } } catch { }
            if (proc.ExitCode != 0) throw new InvalidOperationException(msg.Length > 0 ? msg : $"It didn't work (code {proc.ExitCode}). Details are in switcher.log.");
        }
    }
}
