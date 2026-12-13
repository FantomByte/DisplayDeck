using System.Text.Json;
using MQTTnet;
using SmartDisplayProfileSwitcher.Config;

namespace SmartDisplayProfileSwitcher.Mqtt;

/// <summary>
/// Publishes the profiles to Home Assistant with MQTT discovery:
///   select.&lt;node&gt;_displays_display_profile  (pick a profile / shows the current one)
///   button.&lt;node&gt;_displays_&lt;profile&gt;       (one per profile)
///   sensor.&lt;node&gt;_displays_screens_on       (how many screens are on; their names as an attribute)
///   sensor.&lt;node&gt;_displays_sound_output     (the default playback device)
/// Topic and unique-ID layout is compatible with the original Python bridge, so existing entities carry over.
/// </summary>
public sealed class HomeAssistantBridge : IAsyncDisposable
{
    readonly MqttSettings _s;
    readonly Func<IReadOnlyList<Profile>> _profiles;
    readonly IMqttClient _client;
    readonly CancellationTokenSource _cts = new();
    readonly HashSet<string> _announcedButtons = new();
    Task? _loop;
    string _lastState = "None";
    string? _screensCount, _screensAttrs, _sound;

    public event Action<string>? ProfileRequested;     // profile id
    public event Action<string>? StatusChanged;
    public string Status { get; private set; } = "Not started";

    string Node => _s.EffectiveNodeId;
    string Base => $"displayprofiles/{Node}";
    string AvailTopic => $"{Base}/availability";
    string StateTopic => $"{Base}/state";
    string SetTopic => $"{Base}/set";
    string HaStatusTopic => $"{_s.DiscoveryPrefix}/status";
    string ScreensTopic => $"{Base}/screens";
    string ScreensAttrTopic => $"{Base}/screens/attributes";
    string SoundTopic => $"{Base}/sound_output";
    string EventTopic => $"{Base}/event";

    /// <summary>Event types of the "Profile switch" event entity.</summary>
    public static readonly string[] EventTypes = ["switching", "switched", "failed", "reverted"];

    public HomeAssistantBridge(MqttSettings settings, Func<IReadOnlyList<Profile>> profiles)
    {
        _s = settings;
        _profiles = profiles;
        _client = new MqttClientFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessage;
        _client.DisconnectedAsync += e =>
        {
            if (!_cts.IsCancellationRequested) SetStatus($"Disconnected ({e.Reason})");
            return Task.CompletedTask;
        };
    }

    public void Start() => _loop = Task.Run(() => RunAsync(_cts.Token));

    void SetStatus(string s)
    {
        if (s == Status) return;
        Status = s;
        Log.Info("MQTT: " + s);
        StatusChanged?.Invoke(s);
    }

    async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!_client.IsConnected)
            {
                var delay = TimeSpan.FromSeconds(10);
                try
                {
                    SetStatus($"Connecting to {_s.Host}:{_s.Port}…");
                    var opts = new MqttClientOptionsBuilder()
                        .WithTcpServer(_s.Host, _s.Port)
                        .WithClientId($"smart-display-switcher-{Node}")
                        .WithCredentials(_s.Username, _s.Password)
                        .WithCleanSession(true)
                        .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
                        .WithWillTopic(AvailTopic).WithWillPayload("offline").WithWillRetain(true)
                        .Build();
                    var result = await _client.ConnectAsync(opts, ct);
                    if (result.ResultCode != MqttClientConnectResultCode.Success)
                        throw new InvalidOperationException(result.ResultCode.ToString());
                    await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                        .WithTopicFilter(SetTopic).WithTopicFilter(HaStatusTopic).Build(), ct);
                    await AnnounceAsync(ct);
                    SetStatus($"Connected to {_s.Host}");
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    var msg = ex.Message;   // MQTTnet puts the CONNACK result code (e.g. NotAuthorized) in the message
                    bool auth = msg.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase) || msg.Contains("BadUserNameOrPassword", StringComparison.OrdinalIgnoreCase);
                    if (auth) delay = TimeSpan.FromMinutes(2); // don't hammer the broker with a wrong password
                    SetStatus(auth ? "Login rejected: check username/password" : $"Can't connect: {msg}");
                }
                try { if (!_client.IsConnected) await Task.Delay(delay, ct); } catch (OperationCanceledException) { break; }
            }
            else
            {
                try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
    {
        var topic = e.ApplicationMessage.Topic;
        var payload = e.ApplicationMessage.ConvertPayloadToString()?.Trim() ?? "";
        if (topic == HaStatusTopic)
        {
            if (payload == "online") _ = AnnounceAsync(_cts.Token);   // Home Assistant restarted
            return Task.CompletedTask;
        }
        if (topic == SetTopic)
        {
            var p = _profiles().FirstOrDefault(x => x.Name == payload) ?? _profiles().FirstOrDefault(x => x.Id == payload);
            if (p is null) Log.Warn($"MQTT: unknown profile '{payload}'");
            else ProfileRequested?.Invoke(p.Id);
        }
        return Task.CompletedTask;
    }

    /// <summary>(Re)publish discovery for all profiles. Call after profiles are added, renamed or deleted.</summary>
    public async Task AnnounceAsync(CancellationToken ct = default)
    {
        if (!_client.IsConnected) return;
        var profiles = _profiles();
        var device = new Dictionary<string, object>
        {
            ["identifiers"] = new[] { $"displayprofiles_{Node}" },
            ["name"] = $"{Environment.MachineName} Displays",
            ["manufacturer"] = "Smart Display Profile Switcher",
            ["model"] = "Windows display profiles",
            ["sw_version"] = typeof(HomeAssistantBridge).Assembly.GetName().Version?.ToString(3) ?? "",
        };

        await PublishAsync($"{_s.DiscoveryPrefix}/select/{Node}_display/profile/config", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = "Display profile",
            ["unique_id"] = $"{Node}_display_profile",
            ["object_id"] = $"{Node}_display_profile",
            ["icon"] = "mdi:monitor-multiple",
            ["options"] = profiles.Select(p => p.Name).ToArray(),
            ["state_topic"] = StateTopic,
            ["command_topic"] = SetTopic,
            ["availability_topic"] = AvailTopic,
            ["device"] = device,
        }), ct);

        await PublishAsync($"{_s.DiscoveryPrefix}/sensor/{Node}_display/screens/config", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = "Screens on",
            ["unique_id"] = $"{Node}_display_screens_on",
            ["object_id"] = $"{Node}_display_screens_on",
            ["icon"] = "mdi:monitor-multiple",
            ["state_topic"] = ScreensTopic,
            ["json_attributes_topic"] = ScreensAttrTopic,
            ["availability_topic"] = AvailTopic,
            ["device"] = device,
        }), ct);
        await PublishAsync($"{_s.DiscoveryPrefix}/sensor/{Node}_display/sound_output/config", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = "Sound output",
            ["unique_id"] = $"{Node}_display_sound_output",
            ["object_id"] = $"{Node}_display_sound_output",
            ["icon"] = "mdi:speaker",
            ["state_topic"] = SoundTopic,
            ["availability_topic"] = AvailTopic,
            ["device"] = device,
        }), ct);
        await PublishAsync($"{_s.DiscoveryPrefix}/event/{Node}_display/switch/config", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = "Profile switch",
            ["unique_id"] = $"{Node}_display_profile_switch",
            ["object_id"] = $"{Node}_display_profile_switch",
            ["icon"] = "mdi:monitor-arrow-down-variant",
            ["state_topic"] = EventTopic,
            ["event_types"] = EventTypes,
            ["availability_topic"] = AvailTopic,
            ["device"] = device,
        }), ct);

        var current = new HashSet<string>();
        foreach (var p in profiles)
        {
            var key = p.Id.Replace('-', '_');
            current.Add(key);
            await PublishAsync($"{_s.DiscoveryPrefix}/button/{Node}_display/{key}/config", JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["name"] = p.Name,
                ["unique_id"] = $"{Node}_display_{key}",
                ["object_id"] = $"{Node}_display_{key}",
                ["icon"] = "mdi:monitor-shimmer",
                ["command_topic"] = SetTopic,
                ["payload_press"] = p.Id,
                ["availability_topic"] = AvailTopic,
                ["device"] = device,
            }), ct);
        }
        // Remove buttons for profiles that were deleted while we were running.
        foreach (var gone in _announcedButtons.Except(current).ToList())
            await PublishAsync($"{_s.DiscoveryPrefix}/button/{Node}_display/{gone}/config", "", ct);
        _announcedButtons.Clear();
        _announcedButtons.UnionWith(current);

        await PublishAsync(AvailTopic, "online", ct);
        await PublishAsync(StateTopic, _lastState, ct);
        if (_screensCount is not null) { await PublishAsync(ScreensTopic, _screensCount, ct); await PublishAsync(ScreensAttrTopic, _screensAttrs!, ct); }
        if (_sound is not null) await PublishAsync(SoundTopic, _sound, ct);
    }

    /// <summary>Publishes which screens are on and the sound output, if they changed.</summary>
    public async Task PublishStatusAsync(IReadOnlyList<string> screens, string? sound)
    {
        var count = screens.Count.ToString();
        var attrs = JsonSerializer.Serialize(new Dictionary<string, object> { ["screens"] = screens });
        var snd = string.IsNullOrEmpty(sound) ? "None" : sound;
        bool screensChanged = count != _screensCount || attrs != _screensAttrs, soundChanged = snd != _sound;
        _screensCount = count; _screensAttrs = attrs; _sound = snd;
        if (!_client.IsConnected) return;
        if (screensChanged) { await PublishAsync(ScreensAttrTopic, attrs, _cts.Token); await PublishAsync(ScreensTopic, count, _cts.Token); }
        if (soundChanged) await PublishAsync(SoundTopic, snd, _cts.Token);
    }

    public async Task PublishStateAsync(Profile? current)
    {
        _lastState = current?.Name ?? "None";
        if (_client.IsConnected) await PublishAsync(StateTopic, _lastState, _cts.Token);
    }

    /// <summary>
    /// Fires the "Profile switch" event. Not retained, so Home Assistant doesn't replay it on restart.
    /// The extra fields become the event's attributes, usable in automations as trigger.to_state.attributes.profile etc.
    /// </summary>
    public async Task PublishEventAsync(string type, Profile profile, Profile? previous, string source, string? error = null)
    {
        if (!_client.IsConnected) return;
        var payload = new Dictionary<string, object?>
        {
            ["event_type"] = type,
            ["profile"] = profile.Name,
            ["profile_id"] = profile.Id,
            ["previous"] = previous?.Name,
            ["previous_id"] = previous?.Id,
            ["source"] = source,
        };
        if (error is not null) payload["error"] = error;
        try
        {
            await _client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(EventTopic)
                .WithPayload(JsonSerializer.Serialize(payload)).WithRetainFlag(false).Build(), _cts.Token);
        }
        catch (Exception ex) { Log.Warn($"MQTT event: {ex.Message}"); }
    }

    Task PublishAsync(string topic, string payload, CancellationToken ct) =>
        _client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).WithRetainFlag(true).Build(), ct);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await PublishAsync(AvailTopic, "offline", CancellationToken.None);
                await _client.DisconnectAsync();
            }
        }
        catch { }
        _cts.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        _client.Dispose();
    }
}
