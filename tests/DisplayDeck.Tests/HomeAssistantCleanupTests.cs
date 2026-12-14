using DisplayDeck.Mqtt;

namespace DisplayDeck.Tests;

/// <summary>
/// What the Home Assistant cleanup removes. It deletes entities from someone's Home Assistant, so it must only
/// touch devices that are really gone (or sound entities once they're turned off) and never what is in use.
/// </summary>
public class HomeAssistantCleanupTests
{
    static readonly DateTime Today = new(2026, 12, 14);
    const string Base = "displayprofiles/pc";

    // What the broker holds from this PC: "component/obj" → the device's availability topic, or null.
    static Dictionary<string, string?> Retained() => new()
    {
        ["select/profile"] = null,
        ["button/main"] = null,
        ["button/rescue"] = null,
        ["switch/mic_mute"] = null,                          // always there (default microphone)
        ["number/hdr_all"] = null,
        ["number/volume_speakers"] = $"{Base}/volume/speakers/available",
        ["switch/mute_speakers"] = $"{Base}/volume/speakers/available",
        ["number/volume_klipsch"] = $"{Base}/volume/klipsch/available",
        ["switch/mute_klipsch"] = $"{Base}/volume/klipsch/available",
        ["number/brightness_gsm5b7f"] = $"{Base}/brightness/gsm5b7f/available",
        ["select/input_gsm5b7f"] = $"{Base}/input/gsm5b7f/available",
    };

    static readonly HashSet<string> Announced = ["select/profile", "button/main", "button/rescue", "switch/mic_mute", "number/hdr_all",
        "number/volume_speakers", "switch/mute_speakers", "number/brightness_gsm5b7f", "select/input_gsm5b7f"];

    static readonly HashSet<string> Online = [$"{Base}/volume/speakers/available", $"{Base}/brightness/gsm5b7f/available", $"{Base}/input/gsm5b7f/available"];

    static HomeAssistantBridge.CleanupPlan Plan(Dictionary<string, string>? lastSeen = null, int days = 30, bool all = false, bool sound = true,
        Dictionary<string, string?>? retained = null, HashSet<string>? announced = null) =>
        HomeAssistantBridge.PlanCleanup(retained ?? Retained(), new Dictionary<string, string>(), announced ?? Announced, Online,
            lastSeen ?? new(), days, all, sound, Today);

    static string[] Removed(HomeAssistantBridge.CleanupPlan p) => p.Remove.Select(r => r.Id).Order().ToArray();

    [Fact]
    public void A_device_seen_for_the_first_time_starts_counting_and_is_kept()
    {
        var seen = new Dictionary<string, string>();
        var p = Plan(seen);
        Assert.Empty(p.Remove);
        Assert.True(p.LastSeenChanged);
        Assert.Equal("2026-12-14", seen["number/volume_klipsch"]);
        Assert.Contains($"{Base}/volume/klipsch/available", p.Offline);   // shown as unavailable, not with its old state
        Assert.False(seen.ContainsKey("number/volume_speakers"));          // connected: nothing to count
    }

    [Fact]
    public void Gone_longer_than_the_limit_is_removed()
    {
        var seen = new Dictionary<string, string> { ["number/volume_klipsch"] = "2026-11-01", ["switch/mute_klipsch"] = "2026-11-01" };
        Assert.Equal(["number/volume_klipsch", "switch/mute_klipsch"], Removed(Plan(seen)));
    }

    [Fact]
    public void Gone_for_less_than_the_limit_is_kept()
    {
        var seen = new Dictionary<string, string> { ["number/volume_klipsch"] = "2026-12-01", ["switch/mute_klipsch"] = "2026-12-01" };
        var p = Plan(seen);
        Assert.Empty(p.Remove);
        Assert.False(p.LastSeenChanged);
    }

    [Fact]
    public void Never_keeps_everything()
    {
        var seen = new Dictionary<string, string> { ["number/volume_klipsch"] = "2020-01-01", ["switch/mute_klipsch"] = "2020-01-01" };
        Assert.Empty(Plan(seen, days: 0).Remove);
    }

    [Fact]
    public void Remove_now_takes_every_device_that_is_not_connected_and_nothing_else() =>
        Assert.Equal(["number/volume_klipsch", "switch/mute_klipsch"], Removed(Plan(all: true)));

    [Fact]
    public void Connected_devices_and_fixed_entities_are_never_removed()
    {
        var removed = Removed(Plan(all: true, sound: true));
        foreach (var keep in Announced) Assert.DoesNotContain(keep, removed);
    }

    [Fact]
    public void A_profile_deleted_while_the_app_was_closed_is_removed()
    {
        var retained = Retained();
        retained["button/old_profile"] = null;
        retained["button/workspace_gone"] = null;
        Assert.Equal(["button/old_profile", "button/workspace_gone"], Removed(Plan(retained: retained)));
    }

    [Fact]
    public void Turning_sound_off_removes_only_sound_entities()
    {
        var announcedWithoutSound = Announced.Where(a => !a.Contains("volume") && !a.Contains("mute")).ToHashSet();
        var removed = Removed(Plan(sound: false, announced: announcedWithoutSound));
        Assert.Equal(["number/volume_klipsch", "number/volume_speakers", "switch/mic_mute", "switch/mute_klipsch", "switch/mute_speakers"], removed);
    }

    [Fact]
    public void An_unreadable_date_keeps_the_device()
    {
        var seen = new Dictionary<string, string> { ["number/volume_klipsch"] = "yesterday", ["switch/mute_klipsch"] = "" };
        Assert.Empty(Plan(seen).Remove);
    }
}
