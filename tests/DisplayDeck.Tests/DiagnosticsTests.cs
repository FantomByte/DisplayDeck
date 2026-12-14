using DisplayDeck.Config;

namespace DisplayDeck.Tests;

/// <summary>Copy diagnostics must not leak anything that identifies the person or their network.</summary>
public class DiagnosticsTests
{
    static AppConfig Config() => new()
    {
        Mqtt = new MqttSettings { Host = "broker.home.example", Username = "mqtt-user", Enabled = true },
        Tv = new TvSettings { Host = "tv.home.example", Mac = "AA:BB:CC:11:22:33" },
        ApiToken = "secret-token-1234",
    };

    [Fact]
    public void Hides_settings_that_identify_the_network()
    {
        var text = Diagnostics.Redact("MQTT: Connected to broker.home.example as MQTT-USER; TV tv.home.example (AA:BB:CC:11:22:33); token secret-token-1234", Config());
        Assert.DoesNotContain("broker.home.example", text);
        Assert.DoesNotContain("mqtt-user", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tv.home.example", text);
        Assert.DoesNotContain("AA:BB:CC", text);
        Assert.DoesNotContain("secret-token", text);
    }

    [Theory]
    [InlineData("192.168.1.10"), InlineData("10.0.0.5"), InlineData("172.20.3.4"), InlineData("169.254.10.10"), InlineData("100.70.1.2"), InlineData("127.0.0.1")]
    public void Hides_local_addresses(string ip) =>
        Assert.Equal("Can't connect to <ip>:1883", Diagnostics.Redact($"Can't connect to {ip}:1883", new AppConfig()));

    [Theory]
    [InlineData("NVIDIA driver 32.0.15.6094")]
    [InlineData("Virtual Display Driver 25.7.23.1")]
    public void Keeps_driver_versions(string line) => Assert.Equal(line, Diagnostics.Redact(line, new AppConfig()));

    [Fact]
    public void Hides_any_mac_address() =>
        Assert.Equal("Woke <mac>", Diagnostics.Redact("Woke 01-23-45-67-89-ab", new AppConfig()));

    [Fact]
    public void Hides_the_user_folder_user_name_and_pc_name()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = Diagnostics.Redact($@"Settings in {profile}\Apps\config.json, user {Environment.UserName} on {Environment.MachineName}", new AppConfig());
        Assert.DoesNotContain(profile, text, StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        if (Environment.MachineName.Length >= 3) Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Short_settings_are_not_used_as_patterns()
    {
        // A two-letter username would otherwise blank out every "ab" in the report.
        var cfg = new AppConfig { Mqtt = new MqttSettings { Username = "ab" } };
        Assert.Equal("table", Diagnostics.Redact("table", cfg));
    }
}
