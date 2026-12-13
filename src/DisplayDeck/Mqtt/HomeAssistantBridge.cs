using System.Text.Json;
using MQTTnet;
using DisplayDeck.Config;

namespace DisplayDeck.Mqtt;

/// <summary>
/// Publishes the profiles to Home Assistant with MQTT discovery:
///   select.&lt;node&gt;_displays_display_profile  (pick a profile / shows the current one)
///   button.&lt;node&gt;_displays_&lt;profile&gt;       (one per profile)
///   sensor.&lt;node&gt;_displays_screens_on       (how many screens are on; their names as an attribute)
///   sensor.&lt;node&gt;_displays_sound_output     (the default playback device)
///   button.&lt;node&gt;_displays_rescue           (the rescue shortcut)
///   switch.&lt;node&gt;_displays_sound_follows    (Sound follows the window)
///   button.&lt;node&gt;_displays_workspace_&lt;id&gt;  (one per workspace)
///   switch.&lt;node&gt;_displays_tv               (TV power, if a TV is set up)
///   number.&lt;node&gt;_displays_volume_&lt;key&gt;    and switch.&lt;node&gt;_displays_mute_&lt;key&gt; (one per sound output)
/// Topic and unique-ID layout is compatible with the original Python bridge, so existing entities carry over.
/// </summary>
public sealed class HomeAssistantBridge : IAsyncDisposable
{
    /// <summary>What the extra entities show, read whenever they're published.</summary>
    public sealed record Extras(bool SoundFollows, IReadOnlyList<Workspace> Workspaces, string? TvName, bool? TvOn, IReadOnlyList<Audio.OutputState> Outputs);

    readonly MqttSettings _s;
    readonly Func<IReadOnlyList<Profile>> _profiles;
    readonly Func<Extras> _extras;
    readonly IMqttClient _client;
    readonly CancellationTokenSource _cts = new();
    readonly HashSet<string> _announcedButtons = new();
    readonly HashSet<string> _announcedExtras = new();   // "component/object" of entities that can come and go
    Task? _loop;
    string _lastState = "None";
    string? _screensCount, _screensAttrs, _sound;
    readonly Dictionary<string, string> _lastExtras = new();
    readonly Dictionary<string, string> _knownOutputs = new();   // key → name of every sound output seen while running

    public event Action<string>? ProfileRequested;     // profile id
    /// <summary>A command for the app: name and arguments, as for the Stream Deck connection.</summary>
    public event Action<string, Dictionary<string, string>>? CommandRequested;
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
    string CmdTopic => $"{Base}/cmd";        // {Base}/cmd/<command>[/<key>], payload = value

    /// <summary>Event types of the "Profile switch" event entity.</summary>
    public static readonly string[] EventTypes = ["switching", "switched", "failed", "reverted"];

    public HomeAssistantBridge(MqttSettings settings, Func<IReadOnlyList<Profile>> profiles, Func<Extras> extras)
    {
        _s = settings;
        _profiles = profiles;
        _extras = extras;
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
                        .WithTopicFilter(SetTopic).WithTopicFilter(HaStatusTopic).WithTopicFilter(CmdTopic + "/#").Build(), ct);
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
        else if (topic.StartsWith(CmdTopic + "/", StringComparison.Ordinal))
        {
            var parts = topic[(CmdTopic.Length + 1)..].Split('/');
            var args = new Dictionary<string, string>();
            switch (parts[0])
            {
                case "rescue": CommandRequested?.Invoke("rescue", args); break;
                case "sound_follow": args["on"] = payload; CommandRequested?.Invoke("sound-follow", args); break;
                case "tv": args["on"] = payload; CommandRequested?.Invoke("tv", args); break;
                case "workspace": args["id"] = payload; CommandRequested?.Invoke("workspace", args); break;
                case "volume" when parts.Length > 1:
                    args["device"] = parts[1];
                    args["set"] = ((int)Math.Round(double.TryParse(payload, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1)).ToString();
                    if (v >= 0) CommandRequested?.Invoke("volume", args);
                    break;
                case "mute" when parts.Length > 1: args["device"] = parts[1]; args["on"] = payload; CommandRequested?.Invoke("mute", args); break;
                default: Log.Warn($"MQTT: unknown command topic {topic}"); break;
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Announces the entities that match the Stream Deck actions, and removes ones that went away.</summary>
    async Task AnnounceExtrasAsync(Dictionary<string, object> device, CancellationToken ct)
    {
        var x = _extras();
        var now = new HashSet<string>();
        async Task Entity(string component, string obj, Dictionary<string, object> cfg)
        {
            now.Add($"{component}/{obj}");
            cfg["unique_id"] = $"{Node}_display_{obj}";
            cfg["object_id"] = $"{Node}_display_{obj}";
            if (obj.StartsWith("volume_") || obj.StartsWith("mute_"))
            {
                cfg["availability"] = new[] { new Dictionary<string, string> { ["topic"] = AvailTopic }, new Dictionary<string, string> { ["topic"] = $"{Base}/volume/{obj[(obj.IndexOf('_') + 1)..]}/available" } };
                cfg["availability_mode"] = "all";
            }
            else cfg["availability_topic"] = AvailTopic;
            cfg["device"] = device;
            await PublishAsync($"{_s.DiscoveryPrefix}/{component}/{Node}_display/{obj}/config", JsonSerializer.Serialize(cfg), ct);
        }

        await Entity("button", "rescue", new() { ["name"] = "Rescue", ["icon"] = "mdi:lifebuoy", ["command_topic"] = $"{CmdTopic}/rescue", ["payload_press"] = "PRESS" });
        await Entity("switch", "sound_follows", new()
        {
            ["name"] = "Sound follows the window", ["icon"] = "mdi:speaker-multiple",
            ["command_topic"] = $"{CmdTopic}/sound_follow", ["state_topic"] = $"{Base}/sound_follow",
        });
        foreach (var w in x.Workspaces)
            await Entity("button", "workspace_" + w.Id.Replace('-', '_'), new()
            {
                ["name"] = "Workspace " + w.Name, ["icon"] = "mdi:view-dashboard-variant",
                ["command_topic"] = $"{CmdTopic}/workspace", ["payload_press"] = w.Id,
            });
        if (x.TvName is not null)
            await Entity("switch", "tv", new()
            {
                ["name"] = x.TvName, ["icon"] = "mdi:television",
                ["command_topic"] = $"{CmdTopic}/tv", ["state_topic"] = $"{Base}/tv",
            });
        // Sound outputs come and go (a TV's disappears when it's off): keep their entities, shown as unavailable while gone.
        foreach (var o in x.Outputs) _knownOutputs[o.Key] = o.Name;
        foreach (var (key, name) in _knownOutputs)
        {
            await Entity("number", "volume_" + key, new()
            {
                ["name"] = "Volume " + name, ["icon"] = "mdi:volume-high",
                ["command_topic"] = $"{CmdTopic}/volume/{key}", ["state_topic"] = $"{Base}/volume/{key}",
                ["min"] = 0, ["max"] = 100, ["step"] = 1, ["unit_of_measurement"] = "%", ["mode"] = "slider",
            });
            await Entity("switch", "mute_" + key, new()
            {
                ["name"] = "Mute " + name, ["icon"] = "mdi:volume-off",
                ["command_topic"] = $"{CmdTopic}/mute/{key}", ["state_topic"] = $"{Base}/mute/{key}",
            });
            await PublishAsync($"{Base}/volume/{key}/available", x.Outputs.Any(o => o.Key == key) ? "online" : "offline", ct);
        }
        // Workspaces that were deleted (or the TV removed) while we were running.
        foreach (var gone in _announcedExtras.Except(now).ToList())
        {
            var (component, obj) = (gone.Split('/')[0], gone.Split('/')[1]);
            await PublishAsync($"{_s.DiscoveryPrefix}/{component}/{Node}_display/{obj}/config", "", ct);
        }
        _announcedExtras.Clear();
        _announcedExtras.UnionWith(now);
        _lastExtras.Clear();
        await PublishExtrasAsync(ct);
    }

    /// <summary>Publishes the state of the extra entities that changed since last time.</summary>
    public async Task PublishExtrasAsync(CancellationToken ct = default)
    {
        if (!_client.IsConnected) return;
        if (ct == default) ct = _cts.Token;
        var x = _extras();
        var states = new Dictionary<string, string> { [$"{Base}/sound_follow"] = x.SoundFollows ? "ON" : "OFF" };
        if (x.TvName is not null) states[$"{Base}/tv"] = x.TvOn == true ? "ON" : "OFF";
        foreach (var o in x.Outputs)
        {
            states[$"{Base}/volume/{o.Key}"] = o.Volume.ToString();
            states[$"{Base}/mute/{o.Key}"] = o.Muted ? "ON" : "OFF";
        }
        try
        {
            foreach (var (topic, value) in states)
            {
                if (_lastExtras.TryGetValue(topic, out var old) && old == value) continue;
                _lastExtras[topic] = value;
                await PublishAsync(topic, value, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("MQTT: " + ex.Message); }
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
            ["manufacturer"] = "DisplayDeck",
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
        await AnnounceExtrasAsync(device, ct);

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
