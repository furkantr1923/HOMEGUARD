using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HomeGuard.Simulators;

/// <summary>SİMÜLATÖR: Philips Hue Bridge (CLIP v2).</summary>
public sealed class HueSim : SimServer
{
    public bool ButtonPressed { get; set; } public const string Key = "sim-hue-key"; private readonly JsonObject _light = new() { ["id"] = "11111111-1111-1111-1111-111111111111", ["type"] = "light", ["owner"] = new JsonObject { ["rid"] = "dev-1" }, ["metadata"] = new JsonObject { ["name"] = "Hue salon" }, ["on"] = new JsonObject { ["on"] = false }, ["dimming"] = new JsonObject { ["brightness"] = 50.0 }, ["color"] = new JsonObject { ["xy"] = new JsonObject { ["x"] = .45, ["y"] = .41 } }, ["color_temperature"] = new JsonObject { ["mirek"] = 370 } };
    protected override void Map(WebApplication app)
    {
        app.MapPost("/api", () => ButtonPressed ? Results.Json(new[] { new { success = new { username = Key, clientkey = "00" } } }) : Results.Json(new[] { new { error = new { type = 101, address = "", description = "link button not pressed" } } }));
        app.Use(async (c, next) => { if (c.Request.Path.StartsWithSegments("/clip") && c.Request.Headers["hue-application-key"] != Key) { c.Response.StatusCode = 403; return; } await next(); });
        JsonObject Wrap(params JsonNode[] data) => new() { ["errors"] = new JsonArray(), ["data"] = new JsonArray([.. data.Select(d => d.DeepClone())]) };
        app.MapGet("/clip/v2/resource/light/{id}", (string id) => Results.Json(Wrap(_light)));
        app.MapGet("/clip/v2/resource/{type}", (string type) => Results.Json(type switch
        {
            "bridge" => Wrap(new JsonObject { ["id"] = "b" }), "light" => Wrap(_light), "device" => Wrap(new JsonObject { ["id"] = "dev-1", ["metadata"] = new JsonObject { ["name"] = "Hue salon" }, ["product_data"] = new JsonObject { ["product_name"] = "Hue color lamp" } }, new JsonObject { ["id"] = "dev-2", ["metadata"] = new JsonObject { ["name"] = "Antre sensörü" }, ["product_data"] = new JsonObject { ["product_name"] = "Hue motion sensor" } }),
            "room" => Wrap(new JsonObject { ["metadata"] = new JsonObject { ["name"] = "Salon" }, ["children"] = new JsonArray(new JsonObject { ["rid"] = "dev-1" }) }), "zigbee_connectivity" => Wrap(new JsonObject { ["owner"] = new JsonObject { ["rid"] = "dev-1" }, ["status"] = "connected" }), "motion" => Wrap(new JsonObject { ["id"] = "m1", ["owner"] = new JsonObject { ["rid"] = "dev-2" }, ["motion"] = new JsonObject { ["motion"] = true } }), "temperature" => Wrap(new JsonObject { ["id"] = "t1", ["owner"] = new JsonObject { ["rid"] = "dev-2" }, ["temperature"] = new JsonObject { ["temperature"] = 19.8 } }), _ => Wrap()
        }));
        app.MapPut("/clip/v2/resource/light/{id}", async (HttpRequest r) => { var b = (await JsonNode.ParseAsync(r.Body))!; if (b["on"]?["on"] is { } on) _light["on"]!["on"] = (bool)on; if (b["dimming"]?["brightness"] is { } d) _light["dimming"]!["brightness"] = (double)d; if (b["color"]?["xy"] is { } xy) { _light["color"]!["xy"] = xy.DeepClone(); _light["color_temperature"]!["mirek"] = null; } if (b["color_temperature"]?["mirek"] is { } m) _light["color_temperature"]!["mirek"] = (int)m; return Results.Json(Wrap(new JsonObject { ["rid"] = "x" })); });
        app.MapGet("/eventstream/clip/v2", async (HttpContext c) => { c.Response.ContentType = "text/event-stream"; await c.Response.WriteAsync(": hi\n\n"); await c.Response.Body.FlushAsync(); try { await Task.Delay(-1, c.RequestAborted); } catch (OperationCanceledException) { } });
    }
}

/// <summary>SİMÜLATÖR: Shelly Gen2+ (RPC, isteğe bağlı SHA-256 digest) ya da Gen1 (REST).</summary>
public sealed class ShellySim(int generation = 2, string? password = null) : SimServer
{
    public bool On { get; set; } public double Power => On ? 42.5 : 0; public string Mac { get; init; } = "A8032AB12345"; public double Position { get; set; } = 0;
    protected override void Map(WebApplication app)
    {
        app.MapGet("/shelly", () => generation >= 2 ? Results.Json(new { name = "Mutfak Shelly", id = "shellyplus1pm-a8032ab12345", mac = Mac, model = "SNSW-001P16EU", gen = 2, app = "Plus1PM", auth_en = password is not null }) : Results.Json(new { type = "SHSW-PM", mac = Mac, auth = password is not null, fw = "1.14" }));
        app.Use(async (c, next) => { if (password is not null && c.Request.Path != "/shelly" && !Authorized(c)) { c.Response.StatusCode = 401; c.Response.Headers.WWWAuthenticate = generation >= 2 ? "Digest qop=\"auth\", realm=\"shellysim\", nonce=\"6f2a\", algorithm=SHA-256" : "Basic realm=\"shelly\""; return; } await next(); });
        app.MapGet("/rpc/Shelly.GetConfig", () => Results.Json(new Dictionary<string, object> { ["switch:0"] = new { id = 0, name = "Tezgâh ışığı" }, ["cover:0"] = new { id = 0, name = "Mutfak perdesi" } }));
        app.MapGet("/rpc/Shelly.GetStatus", () => Results.Json(new Dictionary<string, object> { ["switch:0"] = new { id = 0, output = On, apower = Power, aenergy = new { total = 1234.5 } }, ["cover:0"] = new { id = 0, state = Position > 0 ? "open" : "closed", current_pos = Position, pos_control = true }, ["temperature:100"] = new { id = 100, tC = 23.4 }, ["input:0"] = new { id = 0, state = false }, ["sys"] = new { mac = Mac } }));
        app.MapGet("/rpc/Switch.Set", (int id, bool on) => { On = on; return Results.Json(new { was_on = !on }); }); app.MapGet("/rpc/Switch.Toggle", () => { On = !On; return Results.Json(new { was_on = !On }); }); app.MapGet("/rpc/Cover.GoToPosition", (int pos) => { Position = pos; return Results.Json(new { }); }); app.MapGet("/rpc/Cover.Open", () => { Position = 100; return Results.Json(new { }); }); app.MapGet("/rpc/Cover.Close", () => { Position = 0; return Results.Json(new { }); });
        app.MapGet("/settings", () => Results.Json(new { name = "Eski Shelly", mode = "relay", relays = new[] { new { name = "Bahçe pompası" } } })); app.MapGet("/status", () => Results.Json(new { relays = new[] { new { ison = On } }, meters = new[] { new { power = Power, total = 60000 } } })); app.MapGet("/relay/0", (string turn) => { On = turn == "toggle" ? !On : turn == "on"; return Results.Json(new { ison = On }); });
    }
    private bool Authorized(HttpContext c)
    {
        var a = c.Request.Headers.Authorization.ToString(); if (generation < 2) return a == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"admin:{password}")); if (!a.StartsWith("Digest ")) return false;
        string V(string n) => System.Text.RegularExpressions.Regex.Match(a, $@"\b{n}=""?([^"",]*)").Groups[1].Value; static string H(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        return V("response") == H($"{H($"admin:shellysim:{password}")}:6f2a:{V("nc")}:{V("cnonce")}:auth:{H($"GET:{V("uri")}")}");
    }
}

/// <summary>SİMÜLATÖR: ESPHome web_server.</summary>
public sealed class EspHomeSim : SimServer
{
    public bool Relay { get; private set; } public int Brightness { get; private set; } = 0;
    protected override void Map(WebApplication app)
    {
        app.MapGet("/events", async (HttpContext c) =>
        {
            c.Response.ContentType = "text/event-stream"; async Task E(string k, object o) => await c.Response.WriteAsync($"event: {k}\ndata: {JsonSerializer.Serialize(o)}\n\n"); await E("ping", new { title = "Balkon düğümü" });
            await E("state", new { id = "switch-role", name = "Balkon rölesi", state = Relay ? "ON" : "OFF", value = Relay }); await E("state", new { id = "light-serit", name = "LED şerit", state = Brightness > 0 ? "ON" : "OFF", brightness = Brightness, color = new { r = 255, g = 100, b = 0 } }); await E("state", new { id = "sensor-nem", name = "Toprak nemi", state = "37.2 %", value = 37.2 }); await E("state", new { id = "binary_sensor-kapi", name = "Balkon kapısı", state = "ON", value = true }); await c.Response.Body.FlushAsync(); try { await Task.Delay(-1, c.RequestAborted); } catch (OperationCanceledException) { }
        });
        app.MapPost("/switch/role/{a}", (string a) => { Relay = a == "toggle" ? !Relay : a == "turn_on"; return Results.Ok(); }); app.MapPost("/light/serit/{a}", (string a, int? brightness) => { Brightness = a == "turn_off" ? 0 : brightness ?? 255; return Results.Ok(); });
    }
}

/// <summary>SİMÜLATÖR: OpenWrt ubus JSON-RPC.</summary>
public sealed class OpenWrtSim(string password = "router-pass") : SimServer
{
    public int Reboots { get; private set; } public Dictionary<string, string> Disabled { get; } = new() { ["default_radio0"] = "0", ["guest"] = "1" }; private const string Session = "c1ed6c7b025d0caca723a816fa61b668";
    protected override void Map(WebApplication app) => app.MapPost("/ubus", async (HttpRequest r) =>
    {
        var q = (await JsonNode.ParseAsync(r.Body))!; var p = q["params"]!.AsArray(); var session = (string)p[0]!; var call = $"{p[1]}.{p[2]}"; var a = p[3]!; IResult Ok(object? data) => Results.Json(new { jsonrpc = "2.0", id = (int)q["id"]!, result = data is null ? new object[] { 0 } : [0, data] }); IResult Code(int c) => Results.Json(new { jsonrpc = "2.0", id = (int)q["id"]!, result = new object[] { c } });
        if (call == "session.login") return (string?)a["username"] == "root" && (string?)a["password"] == password ? Ok(new { ubus_rpc_session = Session }) : Code(6); if (session != Session) return Results.Json(new { jsonrpc = "2.0", id = 1, error = new { code = -32002, message = "Access denied" } });
        object Iface(string name, string ssid, string net, string enc) => new Dictionary<string, object> { [".type"] = "wifi-iface", [".name"] = name, ["ssid"] = ssid, ["network"] = net, ["encryption"] = enc, ["disabled"] = Disabled[name] };
        switch (call)
        {
            case "system.board": return Ok(new { model = "Sim Router AX", release = new { version = "24.10.2", description = "OpenWrt 24.10.2" } }); case "system.info": return Ok(new { uptime = 86400 }); case "system.reboot": Reboots++; return Ok(null); case "network.reload" or "uci.commit": return Ok(null);
            case "luci-rpc.getDHCPLeases": return Ok(new { dhcp_leases = new[] { new { hostname = "telefon", macaddr = "a4:c1:38:12:34:56", ipaddr = "192.168.1.50", expires = 36000 } } });
            case "uci.set": Disabled[(string)a["section"]!] = (string)a["values"]!["disabled"]!; return Ok(null);
            case "uci.get" when (string?)a["section"] is { } s: return Ok(new { values = new { disabled = Disabled[s] } });
            case "uci.get": return (string?)a["config"] switch { "wireless" => Ok(new { values = new Dictionary<string, object> { ["default_radio0"] = Iface("default_radio0", "EvAgi", "lan", "sae-mixed"), ["guest"] = Iface("guest", "Misafir", "guest", "psk2") } }), "dhcp" => Ok(new { values = new Dictionary<string, object> { ["lan"] = new Dictionary<string, object> { [".type"] = "dhcp", ["interface"] = "lan", ["start"] = "100", ["limit"] = "150", ["leasetime"] = "12h" }, ["d"] = new Dictionary<string, object> { [".type"] = "dnsmasq", ["server"] = new[] { "9.9.9.9" } } } }), "firewall" => Ok(new { values = new Dictionary<string, object> { ["r"] = new Dictionary<string, object> { [".type"] = "redirect", ["name"] = "Oyun", ["proto"] = "udp", ["src_dport"] = "3074", ["dest_ip"] = "192.168.1.60" } } }), _ => Code(4) };
            default: return Code(3);
        }
    });
}

/// <summary>SİMÜLATÖR: ONVIF kamera (WS-UsernameToken denetimli) ve RTSP DESCRIBE yanıtlayan küçük bir sunucu.</summary>
public sealed class CameraSim(string user = "izleyici", string password = "kamera-parola") : SimServer
{
    private TcpListener? _rtsp; private int _motion; public int RtspPort => ((IPEndPoint)_rtsp!.LocalEndpoint).Port; public string? ExternalStream { get; set; } public string OnvifUrl => $"{Url}/onvif/device_service"; public string RtspUrl => ExternalStream ?? $"rtsp://{Address}:{RtspPort}/stream1";
    public void TriggerMotion(bool on) => Interlocked.Exchange(ref _motion, on ? 1 : 2);
    protected override Task StartedAsync() { _rtsp = new TcpListener(IPAddress.Parse(Address), 0); _rtsp.Start(); _ = Task.Run(async () => { while (true) { TcpClient c; try { c = await _rtsp.AcceptTcpClientAsync(); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { return; } _ = Task.Run(() => ServeAsync(c)); } }); return Task.CompletedTask; }
    protected override void Map(WebApplication app)
    {
        app.MapPost("/onvif/{**path}", async (HttpRequest r) =>
        {
            var x = System.Xml.Linq.XDocument.Parse(await new StreamReader(r.Body).ReadToEndAsync()); var action = x.Descendants().First(e => e.Name.LocalName == "Body").Elements().First().Name.LocalName; IResult Xml(string body) => Results.Text($"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:tt=\"http://www.onvif.org/ver10/schema\"><s:Body>{body}</s:Body></s:Envelope>", "application/soap+xml");
            if (action == "GetSystemDateAndTime") { var n = DateTime.UtcNow.AddMinutes(-7); return Xml($"<r><tt:UTCDateTime><tt:Time><tt:Hour>{n.Hour}</tt:Hour><tt:Minute>{n.Minute}</tt:Minute><tt:Second>{n.Second}</tt:Second></tt:Time><tt:Date><tt:Year>{n.Year}</tt:Year><tt:Month>{n.Month}</tt:Month><tt:Day>{n.Day}</tt:Day></tt:Date></tt:UTCDateTime></r>"); } // clock is 7 minutes slow on purpose
            string? V(string n) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value; var ok = V("Username") == user && V("Created") is { } created && V("Password") == Convert.ToBase64String(SHA1.HashData([.. Convert.FromBase64String(V("Nonce")!), .. Encoding.UTF8.GetBytes(created), .. Encoding.UTF8.GetBytes(password)])) && Math.Abs((DateTime.Parse(created).ToUniversalTime() - DateTime.UtcNow.AddMinutes(-7)).TotalSeconds) < 60;
            if (!ok) { return Results.Text("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault><s:Code><s:Value>s:Sender</s:Value><s:Subcode><s:Value>ter:NotAuthorized</s:Value></s:Subcode></s:Code><s:Reason><s:Text>Sender not Authorized</s:Text></s:Reason></s:Fault></s:Body></s:Envelope>", "application/soap+xml", statusCode: 400); }
            switch (action)
            {
                case "GetDeviceInformation": return Xml("<r><Manufacturer>SimCam</Manufacturer><Model>SC-200</Model><FirmwareVersion>5.7.3</FirmwareVersion><SerialNumber>SIM001</SerialNumber></r>");
                case "GetServices": return Xml("<r>" + string.Concat(new[] { "ver10/media", "ver10/events", "ver10/search", "ver10/replay", "ver10/recording", "ver20/media" }.Select(s => $"<Service><Namespace>http://www.onvif.org/{s}/wsdl</Namespace><XAddr>{Url}/onvif/{s.Replace('/', '_')}</XAddr><Capabilities><c Mask=\"{(s == "ver20/media" ? "true" : "false")}\"/></Capabilities></Service>")) + "</r>");
                case "GetProfiles": return Xml("<r><Profiles token=\"main\"><tt:Name>Ana yayın</tt:Name><tt:VideoEncoderConfiguration><tt:Encoding>H264</tt:Encoding><tt:Resolution><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration><tt:AudioEncoderConfiguration/></Profiles><Profiles token=\"sub\"><tt:Name>Alt yayın</tt:Name><tt:VideoEncoderConfiguration><tt:Encoding>H264</tt:Encoding><tt:Resolution><tt:Width>640</tt:Width><tt:Height>360</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration></Profiles></r>");
                case "GetStreamUri" or "GetReplayUri": return Xml($"<r><MediaUri><tt:Uri>{RtspUrl}</tt:Uri></MediaUri></r>"); case "GetSnapshotUri": return Xml($"<r><tt:Uri>{Url}/snap.jpg</tt:Uri></r>"); case "CreatePullPointSubscription": return Xml($"<r><SubscriptionReference><Address>{Url}/onvif/pull</Address></SubscriptionReference></r>");
                case "PullMessages": { var until = DateTime.UtcNow.AddSeconds(2); int m = 0; while (DateTime.UtcNow < until && (m = Interlocked.Exchange(ref _motion, 0)) == 0) await Task.Delay(50); return Xml(m == 0 ? "<r/>" : $"<r><NotificationMessage><Topic>tns1:RuleEngine/CellMotionDetector/Motion</Topic><Message><tt:Message PropertyOperation=\"Changed\"><tt:Data><tt:SimpleItem Name=\"IsMotion\" Value=\"{(m == 1 ? "true" : "false")}\"/></tt:Data></tt:Message></Message></NotificationMessage></r>"); }
                case "FindRecordings": return Xml("<r><SearchToken>s1</SearchToken></r>"); case "GetRecordingSearchResults": return Xml("<r><tt:RecordingInformation><tt:RecordingToken>rec1</tt:RecordingToken><tt:Source><tt:Name>SD kart</tt:Name></tt:Source><tt:EarliestRecording>2026-12-01T00:00:00Z</tt:EarliestRecording><tt:LatestRecording>2026-12-30T00:00:00Z</tt:LatestRecording></tt:RecordingInformation></r>"); default: return Xml("<r/>");
            }
        });
    }
    private async Task ServeAsync(TcpClient c)
    {
        using (c)
        {
            var s = c.GetStream(); var reader = new StreamReader(s, Encoding.ASCII);
            while (true)
            {
                var first = await reader.ReadLineAsync(); if (first is null) return; var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); while (await reader.ReadLineAsync() is { Length: > 0 } l) { var i = l.IndexOf(':'); headers[l[..i]] = l[(i + 1)..].Trim(); }
                var uri = first.Split(' ')[1]; static string H(string t) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(t))); var expected = H($"{H($"{user}:cam:{password}")}:n1:{H($"DESCRIBE:{uri}")}"); var sdp = "v=0\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\nm=audio 0 RTP/AVP 0\r\n"; var cseq = $"CSeq: {headers.GetValueOrDefault("CSeq")}\r\n";
                var answer = !uri.EndsWith("/stream1") ? $"RTSP/1.0 404 Not Found\r\n{cseq}\r\n" : headers.GetValueOrDefault("Authorization")?.Contains($"response=\"{expected}\"") == true ? $"RTSP/1.0 200 OK\r\n{cseq}Content-Type: application/sdp\r\nContent-Length: {sdp.Length}\r\n\r\n{sdp}" : $"RTSP/1.0 401 Unauthorized\r\n{cseq}WWW-Authenticate: Digest realm=\"cam\", nonce=\"n1\"\r\n\r\n"; await s.WriteAsync(Encoding.ASCII.GetBytes(answer));
            }
        }
    }
    public override async ValueTask DisposeAsync() { _rtsp?.Stop(); await base.DisposeAsync(); }
}

/// <summary>SİMÜLATÖR: hız testi uç noktaları. Sonuç internet hızını değil yerel döngüyü ölçer; yalnızca hesabı sınar.</summary>
public sealed class SpeedSim : SimServer
{
    public long Uploaded; protected override void Map(WebApplication app)
    {
        app.MapGet("/cdn-cgi/trace", () => "fl=1\ncolo=IST\nip=0.0.0.0\n");
        app.MapGet("/__down", async (HttpContext c, long bytes) => { var b = new byte[65536]; for (var left = bytes; left > 0; left -= b.Length) { await c.Response.Body.WriteAsync(b.AsMemory(0, (int)Math.Min(left, b.Length)), c.RequestAborted); await Task.Delay(1, c.RequestAborted); } });
        app.MapPost("/__up", async (HttpContext c) => { var b = new byte[65536]; int n; while ((n = await c.Request.Body.ReadAsync(b)) > 0) Interlocked.Add(ref Uploaded, n); return Results.Ok(); });
    }
}
