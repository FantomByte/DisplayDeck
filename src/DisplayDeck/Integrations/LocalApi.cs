using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DisplayDeck.Integrations;

/// <summary>
/// A tiny HTTP server on 127.0.0.1 for the Stream Deck plugin. Only this PC can reach it, and every request needs the
/// secret token from config.json (written into the plugin when it is installed), so web pages can't use it.
///   GET  /events   server-sent events: the current state, then again on every change
///   GET  /state    the current state as JSON
///   POST /switch?id=&lt;profile&gt;   switch profiles
///   POST /rescue   the rescue shortcut
///   POST /sound-follow?on=true|false|toggle   turn Sound follows the window on or off
/// </summary>
public sealed class LocalApi : IDisposable
{
    readonly int _port;
    readonly byte[] _token;
    readonly Func<string, Task> _switch;
    readonly Func<Task> _rescue;
    readonly Func<bool?, Task> _soundFollow;
    readonly CancellationTokenSource _cts = new();
    readonly List<Stream> _listeners = new();
    TcpListener? _server;
    string _state = "{}";

    public LocalApi(int port, string token, Func<string, Task> switchTo, Func<Task> rescue, Func<bool?, Task> soundFollow)
    {
        _port = port;
        _token = Encoding.UTF8.GetBytes(token);
        _switch = switchTo;
        _rescue = rescue;
        _soundFollow = soundFollow;
    }

    public bool Listening => _server is not null;

    public void Start()
    {
        try
        {
            _server = new TcpListener(IPAddress.Loopback, _port);
            _server.Start();
            _ = AcceptLoopAsync(_server, _cts.Token);
            Log.Info($"Stream Deck connection: listening on 127.0.0.1:{_port}.");
        }
        catch (Exception ex)
        {
            _server = null;
            Log.Warn($"Stream Deck connection: couldn't use port {_port}: {ex.Message}");
        }
    }

    /// <summary>Sends the new state to every connected plugin.</summary>
    public void Publish(string json)
    {
        byte[] msg;
        lock (_listeners)
        {
            if (json == _state) return;
            _state = json;
            msg = Encoding.UTF8.GetBytes($"data: {json}\n\n");
        }
        _ = Task.Run(() =>
        {
            List<Stream> targets;
            lock (_listeners) targets = _listeners.ToList();
            foreach (var s in targets)
            {
                try { lock (s) { s.Write(msg); s.Flush(); } }
                catch { lock (_listeners) _listeners.Remove(s); }
            }
        });
    }

    async Task AcceptLoopAsync(TcpListener server, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await server.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = HandleAsync(client, ct);
        }
    }

    async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        var stream = client.GetStream();
        bool keepOpen = false;
        try
        {
            // Read the request line and headers (no body is needed).
            var head = new StringBuilder();
            var buf = new byte[1];
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(5000);
            while (head.Length < 8192)
            {
                if (await stream.ReadAsync(buf, timeout.Token) == 0) return;
                head.Append((char)buf[0]);
                if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") break;
            }
            var requestLine = head.ToString().Split("\r\n")[0].Split(' ');
            if (requestLine.Length < 2) return;
            var method = requestLine[0];
            var uri = new Uri("http://localhost" + requestLine[1]);
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

            if (method == "OPTIONS") { await RespondAsync(stream, 204, ""); return; }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(query["token"] ?? ""), _token))
            {
                await RespondAsync(stream, 403, "Wrong or missing token. Reinstall the Stream Deck plugin from the app's Stream Deck page.");
                return;
            }

            switch (uri.AbsolutePath)
            {
                case "/events":
                    var header = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: keep-alive\r\nAccess-Control-Allow-Origin: *\r\n\r\n";
                    string first;
                    lock (_listeners) { first = _state; _listeners.Add(stream); }
                    lock (stream) { stream.Write(Encoding.UTF8.GetBytes(header + $"retry: 2000\ndata: {first}\n\n")); stream.Flush(); }
                    keepOpen = true;
                    // Hold the connection until the plugin goes away; a comment every 20 s notices that.
                    while (!ct.IsCancellationRequested)
                    {
                        await Task.Delay(20000, ct);
                        lock (stream) { stream.Write(": ping\n\n"u8); stream.Flush(); }
                    }
                    break;
                case "/state":
                    await RespondAsync(stream, 200, _state, "application/json");
                    break;
                case "/switch" when method == "POST" && !string.IsNullOrEmpty(query["id"]):
                    await RespondAsync(stream, 204, "");
                    await _switch(query["id"]!);
                    break;
                case "/sound-follow" when method == "POST":
                    await RespondAsync(stream, 204, "");
                    await _soundFollow(query["on"] switch { "true" or "1" or "on" => true, "false" or "0" or "off" => false, _ => null });
                    break;
                case "/rescue" when method == "POST":
                    await RespondAsync(stream, 204, "");
                    await _rescue();
                    break;
                default:
                    await RespondAsync(stream, 404, "Not found");
                    break;
            }
        }
        catch { /* client went away */ }
        finally
        {
            if (keepOpen) lock (_listeners) _listeners.Remove(stream);
            client.Dispose();
        }
    }

    static async Task RespondAsync(Stream s, int code, string body, string type = "text/plain")
    {
        var reason = code switch { 200 => "OK", 204 => "No Content", 403 => "Forbidden", _ => "Not Found" };
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\n" +
                   "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, POST\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.UTF8.GetBytes(head));
        if (bytes.Length > 0) await s.WriteAsync(bytes);
        await s.FlushAsync();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _server?.Stop(); } catch { }
        lock (_listeners) _listeners.Clear();
    }
}
