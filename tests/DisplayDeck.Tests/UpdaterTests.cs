using DisplayDeck.Updates;

namespace DisplayDeck.Tests;

public class UpdaterTests
{
    static int Cmp(string a, string b) =>
        Updater.Compare(Updater.ParseVersion(a)!, Updater.ParsePre(a), Updater.ParseVersion(b)!, Updater.ParsePre(b));

    [Theory]
    [InlineData("v0.9.0", "v0.8.9")]
    [InlineData("v0.9.0", "v0.9.0-beta.1")]        // the release comes after its test versions
    [InlineData("v0.9.0-beta.2", "v0.9.0-beta.1")]
    [InlineData("v0.9.0-beta.10", "v0.9.0-beta.2")] // numbers compare as numbers
    [InlineData("v0.9.0-rc.1", "v0.9.0-beta.5")]
    [InlineData("v0.9.0-beta.1", "v0.8.9")]
    [InlineData("v0.10.0", "v0.9.9")]
    [InlineData("v0.9.0-beta.1.1", "v0.9.0-beta.1")]
    public void Newer(string newer, string older)
    {
        Assert.Equal(1, Cmp(newer, older));
        Assert.Equal(-1, Cmp(older, newer));
    }

    [Fact]
    public void Same() => Assert.Equal(0, Cmp("v0.9.0-beta.1", "0.9.0-beta.1+abc123"));

    [Theory]
    [InlineData("v0.9.0-beta.1", "beta.1")]
    [InlineData("0.9.0-beta.1+abc123", "beta.1")]
    [InlineData("0.8.9+abc123", null)]
    [InlineData("v0.8.9", null)]
    [InlineData(null, null)]
    public void Pre_release_part(string? s, string? pre) => Assert.Equal(pre, Updater.ParsePre(s));

    [Fact]
    public void Build_metadata_is_not_part_of_the_version() => Assert.Equal(new Version(0, 8, 9), Updater.ParseVersion("0.8.9+30d4fbf"));

    static string Release(string tag, bool pre = false, bool draft = false) =>
        $$"""{ "tag_name": "{{tag}}", "prerelease": {{(pre ? "true" : "false")}}, "draft": {{(draft ? "true" : "false")}}, "html_url": "https://example/{{tag}}", "body": "notes", "assets": [ { "name": "DisplayDeck-win-x64.zip", "browser_download_url": "https://example/{{tag}}.zip" } ] }""";

    [Fact]
    public void Picks_the_newest_including_test_versions_and_skips_drafts()
    {
        var json = $"[{Release("v1.0.0", draft: true)}, {Release("v0.9.0-beta.2", pre: true)}, {Release("v0.8.9")}, {Release("v0.9.0-beta.1", pre: true)}]";
        var r = Updater.PickLatest(json)!;
        Assert.Equal("v0.9.0-beta.2", r.Tag);
        Assert.True(r.IsPreRelease);
        Assert.Equal("https://example/v0.9.0-beta.2.zip", r.ZipUrl);
    }

    [Fact]
    public void The_release_wins_over_its_test_versions() =>
        Assert.Equal("v0.9.0", Updater.PickLatest($"[{Release("v0.9.0-beta.3", pre: true)}, {Release("v0.9.0")}]")!.Tag);

    [Fact]
    public void Reads_a_single_release()
    {
        var r = Updater.PickLatest(Release("v0.8.9"))!;
        Assert.Equal(new Version(0, 8, 9), r.Version);
        Assert.False(r.IsPreRelease);
    }

    [Fact]
    public void Nothing_usable_is_null() => Assert.Null(Updater.PickLatest($"[{Release("nightly")}]"));
}
