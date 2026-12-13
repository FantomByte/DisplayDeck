using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DisplayDeck.Config;

namespace DisplayDeck.Integrations;

/// <summary>
/// Turns TVs on and off. On: Wake-on-LAN, which most smart TVs answer when their "turn on over network" option is on.
/// Off: LG webOS TVs over their local control connection (the same one LG's phone remote uses), after a one-time
/// pairing that the user accepts on the TV.
/// </summary>
public static class TvPower
{
    // ---------- on ----------

    /// <summary>Sends Wake-on-LAN magic packets to the TV's MAC address, a few times since UDP can get lost.</summary>
    public static async Task WakeAsync(TvSettings tv)
    {
        var mac = ParseMac(tv.Mac) ?? throw new InvalidOperationException("The TV's network (MAC) address isn't known. Click Find or Pair first.");
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int i = 1; i <= 16; i++) Buffer.BlockCopy(mac, 0, packet, i * 6, 6);

        var targets = new List<IPAddress> { IPAddress.Broadcast };
        if (IPAddress.TryParse(tv.Host, out var ip) && SubnetBroadcast(ip) is { } b) targets.Add(b);
        using var udp = new UdpClient { EnableBroadcast = true };
        for (int round = 0; round < 3; round++)
        {
            foreach (var t in targets)
                foreach (var port in new[] { 9, 7 })
                    try { await udp.SendAsync(packet, packet.Length, new IPEndPoint(t, port)); } catch { }
            await Task.Delay(200);
        }
    }

    /// <summary>The broadcast address of the local network that contains ip, if this PC is on it.</summary>
    static IPAddress? SubnetBroadcast(IPAddress ip)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var ua in nic.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                var a = ua.Address.GetAddressBytes(); var m = ua.IPv4Mask.GetAddressBytes(); var t = ip.GetAddressBytes();
                bool same = true;
                for (int i = 0; i < 4; i++) same &= (a[i] & m[i]) == (t[i] & m[i]);
                if (!same) continue;
                var b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
                return new IPAddress(b);
            }
        return null;
    }

    static byte[]? ParseMac(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var hex = new string(s.Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 12 ? Convert.FromHexString(hex) : null;
    }

    /// <summary>Looks up the MAC address of a device on the local network (it must have been reached recently).</summary>
    public static string? LookupMac(string host)
    {
        if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        try { using var p = new Ping(); p.Send(ip, 800); } catch { }
        var mac = new byte[6]; int len = 6;
        if (SendARP(BitConverter.ToUInt32(ip.GetAddressBytes(), 0), 0, mac, ref len) != 0 || len != 6) return null;
        return string.Join(":", mac.Select(b => b.ToString("x2")));
    }

    [DllImport("iphlpapi.dll")] static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref int len);

    // ---------- finding LG TVs ----------

    /// <summary>Finds LG webOS TVs on the local network (SSDP), as (address, name) pairs.</summary>
    public static async Task<List<(string Host, string Name)>> FindLgTvsAsync(TimeSpan wait)
    {
        var found = new Dictionary<string, string?>();   // address → description URL
        var msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:lge-com:service:webos-second-screen:1\r\n\r\n");
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        // Search from every network adapter: a search sent from the wrong one (VPN, Hyper-V) gets no answers.
        var locals = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();
        var listeners = new List<Task>();
        var sockets = new List<UdpClient>();
        using var stop = new CancellationTokenSource(wait);
        foreach (var local in locals)
        {
            UdpClient udp;
            try { udp = new UdpClient(new IPEndPoint(local, 0)); } catch { continue; }
            sockets.Add(udp);
            try { for (int i = 0; i < 2; i++) await udp.SendAsync(msg, msg.Length, target); } catch { continue; }
            listeners.Add(Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        var r = await udp.ReceiveAsync(stop.Token);
                        var text = Encoding.UTF8.GetString(r.Buffer);
                        if (!text.Contains("webos-second-screen", StringComparison.OrdinalIgnoreCase)) continue;
                        var loc = text.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))?[9..].Trim();
                        lock (found) found[r.RemoteEndPoint.Address.ToString()] = loc;
                    }
                    catch (OperationCanceledException) { break; }
                    catch (SocketException) { break; }
                }
            }));
        }
        try { await Task.WhenAll(listeners); } finally { foreach (var s in sockets) s.Dispose(); }
        var list = new List<(string, string)>();
        foreach (var (host, loc) in found)
            list.Add((host, (loc is null ? null : await LgNameAsync(loc)) ?? $"LG TV ({host})"));
        return list;
    }

    /// <summary>The TV's friendly name from its UPnP description, if it answers.</summary>
    static async Task<string?> LgNameAsync(string location)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var xml = await http.GetStringAsync(location);
            var i = xml.IndexOf("<friendlyName>", StringComparison.Ordinal);
            if (i >= 0) { var j = xml.IndexOf("</friendlyName>", i, StringComparison.Ordinal); if (j > i) return WebUtility.HtmlDecode(xml[(i + 14)..j]); }
        }
        catch { }
        return null;
    }

    // ---------- LG webOS control ----------

    /// <summary>
    /// Connects and registers with the TV. Without a key the TV shows a prompt; this waits up to a minute for the user
    /// to accept it. Returns the open connection and the client key to save.
    /// </summary>
    static async Task<(ClientWebSocket Ws, string Key)> ConnectLgAsync(string host, string? clientKey, TimeSpan acceptWait, CancellationToken ct)
    {
        // webOS updates from 2026 on reject the signed manifest that most remotes share ("403 Pairing rejected:
        // blacklisted certificate detected"). Without its signature the TV still pairs and turns off; only signed
        // permissions such as WRITE_SETTINGS are lost, which DisplayDeck doesn't use. Remember which one worked.
        if (!UnsignedHosts.ContainsKey(host))
        {
            try { return await ConnectLgAsync(host, clientKey, acceptWait, signed: true, ct); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("blacklisted certificate", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info($"TV {host} rejects the signed manifest; pairing without it.");
                UnsignedHosts[host] = true;
            }
        }
        return await ConnectLgAsync(host, clientKey, acceptWait, signed: false, ct);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> UnsignedHosts = new(StringComparer.OrdinalIgnoreCase);

    static async Task<(ClientWebSocket Ws, string Key)> ConnectLgAsync(string host, string? clientKey, TimeSpan acceptWait, bool signed, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var uri in new[] { $"wss://{host}:3001/", $"ws://{host}:3000/" })
        {
            var ws = new ClientWebSocket();
            ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;   // the TV's certificate is self-signed
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(5));
                await ws.ConnectAsync(new Uri(uri), connectCts.Token);
            }
            catch (Exception ex) { last = ex; ws.Dispose(); continue; }

            var register = JsonNode.Parse(LgRegistration)!.AsObject();
            if (!signed && register["payload"]!["manifest"] is JsonObject manifest) { manifest.Remove("signed"); manifest.Remove("signatures"); }
            if (!string.IsNullOrEmpty(clientKey)) register["payload"]!["client-key"] = clientKey;
            await SendAsync(ws, register.ToJsonString(), ct);

            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(acceptWait);
            try
            {
                while (true)
                {
                    var msg = JsonNode.Parse(await ReceiveAsync(ws, waitCts.Token));
                    var type = (string?)msg?["type"];
                    if (type == "registered") return (ws, (string?)msg!["payload"]?["client-key"] ?? clientKey ?? "");
                    if (type == "error") throw new InvalidOperationException("The TV refused the connection: " + (string?)msg!["error"]);
                    // "response" with pairingType PROMPT: the TV is showing the prompt; keep waiting.
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ws.Dispose();
                throw new TimeoutException(string.IsNullOrEmpty(clientKey)
                    ? "The TV's pairing prompt wasn't accepted in time."
                    : "The TV didn't accept the saved pairing. Pair again.");
            }
            catch { ws.Dispose(); throw; }
        }
        throw new InvalidOperationException($"Couldn't connect to the TV at {host}: {last?.Message}");
    }

    /// <summary>Pairs with an LG TV: the TV shows a prompt to accept. Returns the client key to save.</summary>
    public static async Task<string> PairLgAsync(string host, CancellationToken ct = default)
    {
        var (ws, key) = await ConnectLgAsync(host, null, TimeSpan.FromSeconds(60), ct);
        using (ws) await CloseAsync(ws);
        return key;
    }

    /// <summary>Turns an LG TV off (standby). Returns false if the TV can't be reached, which usually means it's off already.</summary>
    public static async Task<bool> TurnOffLgAsync(TvSettings tv, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(tv.ClientKey)) throw new InvalidOperationException("Pair with the TV first.");
        ClientWebSocket ws;
        try { (ws, _) = await ConnectLgAsync(tv.Host, tv.ClientKey, TimeSpan.FromSeconds(8), ct); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Couldn't connect", StringComparison.Ordinal)) { return false; }
        using (ws)
        {
            if (tv.ScreenOffOnly)
            {
                // The TV stays on with its screen dark. Newer webOS has the first URI, older the second.
                try { await RequestAsync(ws, "com.webos.service.tvpower/power/turnOffScreen", "{\"standbyMode\":\"active\"}", ct); }
                catch (InvalidOperationException) { await RequestAsync(ws, "com.webos.service.tv.power/turnOffScreen", null, ct); }
                await CloseAsync(ws);
                return true;
            }
            await SendAsync(ws, """{"type":"request","id":"off_1","uri":"ssap://system/turnOff"}""", ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                while (true)
                {
                    var msg = JsonNode.Parse(await ReceiveAsync(ws, cts.Token));
                    if ((string?)msg?["id"] != "off_1") continue;
                    if ((string?)msg!["type"] == "error") throw new InvalidOperationException("The TV refused to turn off: " + (string?)msg["error"]);
                    break;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* some models close the connection instead of answering */ }
            catch (WebSocketException) { /* same */ }
            await CloseAsync(ws);
        }
        return true;
    }

    /// <summary>
    /// Asks a paired LG TV for its power state: "Active", "Screen Off", "Screen Saver", "Active Standby", "Suspend"…
    /// Null if the TV can't be reached or isn't paired. With Quick Start+ the TV keeps answering in standby, so
    /// answering alone doesn't mean it's on.
    /// </summary>
    public static async Task<string?> GetLgPowerStateAsync(TvSettings tv, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(tv.ClientKey) || !await IsReachableAsync(tv.Host, 800)) return null;
        try
        {
            var (ws, _) = await ConnectLgAsync(tv.Host, tv.ClientKey, TimeSpan.FromSeconds(5), ct);
            using (ws)
            {
                var msg = await RequestAsync(ws, "com.webos.service.tvpower/power/getPowerState", null, ct);
                await CloseAsync(ws);
                return (string?)msg?["payload"]?["state"];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { return null; }
    }

    public sealed record TvInput(string Id, string Name, bool Connected);

    /// <summary>The TV's inputs (HDMI ports and the names given to them on the TV). Empty if the TV is off or unpaired.</summary>
    public static async Task<List<TvInput>> GetLgInputsAsync(TvSettings tv, CancellationToken ct = default)
    {
        var list = new List<TvInput>();
        if (string.IsNullOrEmpty(tv.ClientKey) || !await IsReachableAsync(tv.Host, 800)) return list;
        try
        {
            var (ws, _) = await ConnectLgAsync(tv.Host, tv.ClientKey, TimeSpan.FromSeconds(5), ct);
            using (ws)
            {
                var msg = await RequestAsync(ws, "tv/getExternalInputList", null, ct);
                await CloseAsync(ws);
                if (msg?["payload"]?["devices"] is JsonArray devices)
                    foreach (var d in devices)
                    {
                        var id = (string?)d?["id"];
                        if (string.IsNullOrEmpty(id)) continue;
                        var label = (string?)d!["label"] ?? id;
                        var product = (string?)d["spdProductDescription"];
                        var name = string.IsNullOrEmpty(product) || label.Contains(product, StringComparison.OrdinalIgnoreCase) ? label : $"{label} ({product})";
                        list.Add(new TvInput(id, name, (bool?)d["connected"] == true));
                    }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Log.Warn("TV inputs: " + ex.Message); }
        return list;
    }

    /// <summary>Switches the TV to an input such as HDMI_2.</summary>
    public static async Task SwitchLgInputAsync(TvSettings tv, string inputId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(tv.ClientKey)) throw new InvalidOperationException("Pair with the TV first.");
        var (ws, _) = await ConnectLgAsync(tv.Host, tv.ClientKey, TimeSpan.FromSeconds(5), ct);
        using (ws)
        {
            await RequestAsync(ws, "tv/switchInput", JsonSerializer.Serialize(new { inputId }), ct);
            await CloseAsync(ws);
        }
    }

    /// <summary>True for power states where the picture is on.</summary>
    public static bool IsOnState(string? state) =>
        state is not null && (state.Equals("Active", StringComparison.OrdinalIgnoreCase) || state.Equals("Screen Saver", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Wakes a TV that is still on the network but not showing a picture: the screen-off mode gets its screen back,
    /// standby gets Wake-on-LAN (which the caller sends anyway). Returns the state it found.
    /// </summary>
    public static async Task<string?> WakeLgScreenAsync(TvSettings tv, CancellationToken ct = default)
    {
        var state = await GetLgPowerStateAsync(tv, ct);
        if (state is not null && state.Equals("Screen Off", StringComparison.OrdinalIgnoreCase))
        {
            var (ws, _) = await ConnectLgAsync(tv.Host, tv.ClientKey, TimeSpan.FromSeconds(5), ct);
            using (ws)
            {
                try { await RequestAsync(ws, "com.webos.service.tvpower/power/turnOnScreen", "{\"standbyMode\":\"active\"}", ct); }
                catch (InvalidOperationException) { await RequestAsync(ws, "com.webos.service.tv.power/turnOnScreen", null, ct); }
                await CloseAsync(ws);
            }
        }
        return state;
    }

    static async Task<JsonNode?> RequestAsync(ClientWebSocket ws, string uri, string? payload, CancellationToken ct)
    {
        var id = "req_" + Environment.TickCount64;
        await SendAsync(ws, $"{{\"type\":\"request\",\"id\":\"{id}\",\"uri\":\"ssap://{uri}\"{(payload is null ? "" : ",\"payload\":" + payload)}}}", ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));
        while (true)
        {
            var msg = JsonNode.Parse(await ReceiveAsync(ws, cts.Token));
            if ((string?)msg?["id"] != id) continue;
            if ((string?)msg!["type"] == "error") throw new InvalidOperationException((string?)msg["error"]);
            return msg;
        }
    }

    /// <summary>True if the TV's control connection answers, which means it's on (or in a quick-start standby).</summary>
    public static async Task<bool> IsReachableAsync(string host, int timeoutMs = 1500)
    {
        try
        {
            using var c = new TcpClient();
            var t = c.ConnectAsync(host, 3001);
            return await Task.WhenAny(t, Task.Delay(timeoutMs)) == t && c.Connected;
        }
        catch { return false; }
    }

    static Task SendAsync(ClientWebSocket ws, string text, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);

    static async Task<string> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16384]; var sb = new StringBuilder();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("The TV closed the connection.");
            sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
            if (r.EndOfMessage) return sb.ToString();
        }
    }

    static async Task CloseAsync(ClientWebSocket ws)
    {
        try { using var cts = new CancellationTokenSource(1000); await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", cts.Token); } catch { }
    }

    // The registration message LG's own remote app sends. Older webOS only accepts it signed; newer versions refuse the
    // signature and accept it without (see ConnectLgAsync).
    // From aiowebostv (Apache License 2.0), see THIRD-PARTY-NOTICES.md.
    const string LgRegistration = """
    {"type":"register","id":"register_0","payload":{"forcePairing":false,"pairingType":"PROMPT","manifest":{
    "manifestVersion":1,"appVersion":"1.1",
    "signed":{"created":"20140509","appId":"com.lge.test","vendorId":"com.lge",
    "localizedAppNames":{"":"LG Remote App","ko-KR":"리모컨 앱","zxx-XX":"ЛГ Rэмotэ AПП"},
    "localizedVendorNames":{"":"LG Electronics"},
    "permissions":["TEST_SECURE","CONTROL_INPUT_TEXT","CONTROL_MOUSE_AND_KEYBOARD","READ_INSTALLED_APPS","READ_LGE_SDX","READ_NOTIFICATIONS","SEARCH","WRITE_SETTINGS","WRITE_NOTIFICATION_ALERT","CONTROL_POWER","READ_CURRENT_CHANNEL","READ_RUNNING_APPS","READ_UPDATE_INFO","UPDATE_FROM_REMOTE_APP","READ_LGE_TV_INPUT_EVENTS","READ_TV_CURRENT_TIME"],
    "serial":"2f930e2d2cfe083771f68e4fe7bb07"},
    "permissions":["LAUNCH","LAUNCH_WEBAPP","APP_TO_APP","CLOSE","TEST_OPEN","TEST_PROTECTED","CONTROL_AUDIO","CONTROL_DISPLAY","CONTROL_INPUT_JOYSTICK","CONTROL_INPUT_MEDIA_RECORDING","CONTROL_INPUT_MEDIA_PLAYBACK","CONTROL_INPUT_TV","CONTROL_POWER","CONTROL_TV_SCREEN","READ_APP_STATUS","READ_CURRENT_CHANNEL","READ_INPUT_DEVICE_LIST","READ_NETWORK_STATE","READ_RUNNING_APPS","READ_TV_CHANNEL_LIST","WRITE_NOTIFICATION_TOAST","READ_POWER_STATE","READ_COUNTRY_INFO","CONTROL_INPUT_TEXT","CONTROL_MOUSE_AND_KEYBOARD","READ_INSTALLED_APPS","READ_SETTINGS"],
    "signatures":[{"signatureVersion":1,"signature":"eyJhbGdvcml0aG0iOiJSU0EtU0hBMjU2Iiwia2V5SWQiOiJ0ZXN0LXNpZ25pbmctY2VydCIsInNpZ25hdHVyZVZlcnNpb24iOjF9.hrVRgjCwXVvE2OOSpDZ58hR+59aFNwYDyjQgKk3auukd7pcegmE2CzPCa0bJ0ZsRAcKkCTJrWo5iDzNhMBWRyaMOv5zWSrthlf7G128qvIlpMT0YNY+n/FaOHE73uLrS/g7swl3/qH/BGFG2Hu4RlL48eb3lLKqTt2xKHdCs6Cd4RMfJPYnzgvI4BNrFUKsjkcu+WD4OO2A27Pq1n50cMchmcaXadJhGrOqH5YmHdOCj5NSHzJYrsW0HPlpuAx/ECMeIZYDh6RMqaFM2DXzdKX9NmmyqzJ3o/0lkk/N97gfVRLW5hA29yeAwaCViZNCP8iC9aO0q9fQojoa7NQnAtw=="}]}}}
    """;
}
