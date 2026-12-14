using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace DisplayDeck.Updates;

/// <param name="Pre">The pre-release part of the tag ("beta.1" in v0.9.0-beta.1), or null for a regular release.</param>
public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, string? ZipUrl, string Notes, string? Pre = null)
{
    public bool IsPreRelease => Pre is not null;
}

/// <summary>Checks GitHub Releases for a newer version and replaces the portable exe in place.</summary>
public static class Updater
{
    public const string Repo = "FantomByte/DisplayDeck";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases";
    const string AssetName = "DisplayDeck-win-x64.zip";
    const string ExeName = "DisplayDeck.exe";
    const string OldExeName = "SmartDisplayProfileSwitcher.exe";   // in releases before the rename

    static readonly string? InformationalVersion = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    public static Version Current { get; } = ParseVersion(InformationalVersion) ?? new Version(0, 0, 0);
    /// <summary>"beta.1" when this is a test version, else null.</summary>
    public static string? CurrentPre { get; } = ParsePre(InformationalVersion);

    public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Current.Build}" + (CurrentPre is null ? "" : "-" + CurrentPre);

    /// <summary>The pre-release part of a version or tag: "v0.9.0-beta.1+abc" → "beta.1"; null for a regular release.</summary>
    public static string? ParsePre(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Split('+')[0];
        int dash = s.IndexOf('-');
        return dash < 0 || dash == s.Length - 1 ? null : s[(dash + 1)..];
    }

    /// <summary>
    /// Compares versions as semantic versioning does: by number, then a pre-release comes before the release
    /// (0.9.0-beta.1 &lt; 0.9.0-beta.2 &lt; 0.9.0-rc.1 &lt; 0.9.0). Numbers in the pre-release part compare as numbers.
    /// </summary>
    public static int Compare(Version a, string? aPre, Version b, string? bPre)
    {
        int c = a.CompareTo(b);
        if (c != 0) return c;
        if (aPre is null || bPre is null) return aPre is null ? (bPre is null ? 0 : 1) : -1;
        var x = aPre.Split('.'); var y = bPre.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool xn = int.TryParse(x[i], out var xi), yn = int.TryParse(y[i], out var yi);
            c = xn && yn ? xi.CompareTo(yi) : xn ? -1 : yn ? 1 : string.CompareOrdinal(x[i], y[i]);
            if (c != 0) return Math.Sign(c);
        }
        return x.Length.CompareTo(y.Length);
    }

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DisplayDeck/{CurrentText}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimStart('v', 'V').Split('+', '-')[0];
        return Version.TryParse(s, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <summary>
    /// The latest published release, or null if the repository has none yet (or isn't public).
    /// With <paramref name="preReleases"/>, test versions count too, whichever is newest.
    /// </summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(bool preReleases = false, CancellationToken ct = default)
    {
        var path = preReleases ? "releases?per_page=30" : "releases/latest";
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/{path}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return PickLatest(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>The newest release in a GitHub API answer: one release, or a list of them (drafts are skipped).</summary>
    public static ReleaseInfo? PickLatest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement];
        ReleaseInfo? best = null;
        foreach (var r in list)
        {
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (ParseVersion(tag) is not { } ver) continue;
            string? zip = null;
            if (r.TryGetProperty("assets", out var assets))
                foreach (var a in assets.EnumerateArray())
                    if (string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
                        zip = a.GetProperty("browser_download_url").GetString();
            var info = new ReleaseInfo(ver, tag, r.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage, zip,
                r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", ParsePre(tag));
            if (best is null || Compare(info.Version, info.Pre, best.Version, best.Pre) > 0) best = info;
        }
        return best;
    }

    public static bool IsNewer(ReleaseInfo r) => Compare(r.Version, r.Pre, Current, CurrentPre) > 0;

    /// <summary>
    /// Downloads the release, swaps the exe (a running exe can be renamed, not overwritten) and starts the new one,
    /// which waits for this process to exit. The caller should shut down right after this returns.
    /// </summary>
    public static async Task InstallAsync(ReleaseInfo r, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (r.ZipUrl is null) throw new InvalidOperationException("This release has no download for Windows x64.");
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find the running exe.");
        var dir = Path.GetDirectoryName(exe)!;
        var work = Path.Combine(Path.GetTempPath(), "DisplayDeck-update");
        Directory.CreateDirectory(work);
        var zipPath = Path.Combine(work, AssetName);

        progress?.Report("Downloading…");
        using (var resp = await Http.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var fs = File.Create(zipPath);
            await resp.Content.CopyToAsync(fs, ct);
        }

        progress?.Report("Installing…");
        var newExe = exe + ".new";
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, ExeName, StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(e => string.Equals(e.Name, OldExeName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("The download doesn't contain the app.");
            entry.ExtractToFile(newExe, overwrite: true);
            // Ship the license and readme alongside, if present.
            foreach (var extra in zip.Entries.Where(e => e.Name is "README.md" or "LICENSE" or "THIRD-PARTY-NOTICES.md"))
                try { extra.ExtractToFile(Path.Combine(dir, extra.Name), overwrite: true); } catch { /* optional */ }
        }
        try { File.Delete(zipPath); } catch { }

        var old = exe + ".old";
        File.Delete(old);
        File.Move(exe, old);
        try { File.Move(newExe, exe); }
        catch { File.Move(old, exe); throw; }

        Log.Info($"Updated to {r.Tag}; restarting.");
        Process.Start(new ProcessStartInfo(exe, $"--tray --after-update {Environment.ProcessId}") { UseShellExecute = false, WorkingDirectory = dir });
    }

    /// <summary>Called at start-up: removes the previous exe left behind by an update.</summary>
    public static void CleanUp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null && File.Exists(exe + ".old")) File.Delete(exe + ".old");
        }
        catch { /* still locked; next start */ }
    }
}
