using System.Text.Json;
using DisplayDeck.Config;

namespace DisplayDeck.Tests;

/// <summary>Settings saved by earlier versions must keep loading, with new settings at their defaults.</summary>
public class ConfigTests
{
    static AppConfig Load(string json) => JsonSerializer.Deserialize<AppConfig>(json, AppConfig.Json)!;
    static AppConfig RoundTrip(AppConfig c) => Load(JsonSerializer.Serialize(c, AppConfig.Json));

    // The shape of config.json from 0.8.0 (before Steam streaming, Home Assistant cleanup and test versions).
    const string V080 = """
    {
      "profiles": [
        { "id": "main", "name": "Default", "hotkey": "Ctrl+Alt+1",
          "layout": [ { "hardwareId": "GSM5B7F", "devicePath": "\\\\?\\DISPLAY#GSM5B7F#1", "name": "Desk", "primary": true,
                        "width": 2560, "height": 1440, "refreshHz": 144, "input": 17 } ] }
      ],
      "mqtt": { "enabled": true, "host": "broker", "port": 1883, "username": "u", "protectedPassword": "", "discoveryPrefix": "homeassistant", "nodeId": "" },
      "confirmMode": "Local",
      "checkForUpdates": true
    }
    """;

    // 0.8.8: Steam streaming to one screen, no per-device choices yet.
    const string V088 = """
    { "profiles": [], "steamStream": { "mode": "screen", "screen": "GSM5B7F", "screenName": "Desk", "matchResolution": true, "switchBack": false } }
    """;

    [Fact]
    public void Settings_from_080_load_with_new_defaults()
    {
        var c = Load(V080);
        var p = Assert.Single(c.Profiles);
        Assert.Equal("Default", p.Name);
        Assert.Equal(17, Assert.Single(p.Layout).Input);
        Assert.True(c.Mqtt.Enabled);
        Assert.True(c.Mqtt.SoundEntities);
        Assert.Equal(30, c.Mqtt.RemoveAfterDays);
        Assert.Empty(c.Mqtt.LastSeen);
        Assert.Null(c.SteamStream);
        Assert.False(c.PreReleases);
    }

    [Fact]
    public void Steam_setting_from_088_carries_over()
    {
        var s = Load(V088).SteamStream!;
        Assert.True(s.Enabled);
        Assert.Equal("screen", s.For(null).Mode);
        Assert.Equal("GSM5B7F", s.For("steamdeck").Screen);   // no per-device choice: the default
        Assert.False(s.SwitchBack);
        Assert.Empty(s.Devices);
    }

    [Fact]
    public void A_device_can_have_its_own_choice_matched_ignoring_case()
    {
        var c = Load(V088);
        c.SteamStream!.Mode = "off";
        c.SteamStream.Devices["SteamDeck"] = new StreamTarget { Mode = "virtual" };
        c.SteamStream.SeenDevices.Add("SteamDeck");
        var s = RoundTrip(c).SteamStream!;
        Assert.True(s.AnyEnabled);
        Assert.Equal("virtual", s.For("steamdeck").Mode);
        Assert.False(s.For("living-room").Enabled);   // others follow the default, which is off
        Assert.Equal(["SteamDeck"], s.SeenDevices);
    }

    [Fact]
    public void Off_everywhere_is_not_enabled()
    {
        var s = new StreamSettings { Mode = "off" };
        s.Devices["deck"] = new StreamTarget { Mode = "off" };
        Assert.False(s.AnyEnabled);
    }

    [Fact]
    public void New_settings_survive_saving()
    {
        var c = new AppConfig { PreReleases = true };
        c.Mqtt.SoundEntities = false;
        c.Mqtt.RemoveAfterDays = 7;
        c.Mqtt.LastSeen["number/volume_klipsch"] = "2026-12-01";
        var r = RoundTrip(c);
        Assert.True(r.PreReleases);
        Assert.False(r.Mqtt.SoundEntities);
        Assert.Equal(7, r.Mqtt.RemoveAfterDays);
        Assert.Equal("2026-12-01", r.Mqtt.LastSeen["number/volume_klipsch"]);
    }

    [Fact]
    public void Unknown_settings_from_newer_versions_are_ignored() =>
        Assert.Empty(Load("""{ "profiles": [], "somethingNew": { "a": 1 } }""").Profiles);
}
