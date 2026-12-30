using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HomeGuard.Simulators;

/// <summary>SİMÜLATÖR: Home Assistant WebSocket + REST API'sinin HomeGuard'ın kullandığı bölümü.</summary>
public sealed class HomeAssistantSim : SimServer
{
    public string Token { get; set; } = "sim-token"; public ConcurrentDictionary<string, JsonObject> States { get; } = new(); public List<string> Calls { get; } = [];
    /// <summary>Komutu kabul eder ama durumu değiştirmez (gerçekte sık görülen arıza).</summary>
    public HashSet<string> Stuck { get; } = []; public HashSet<string> Refuse { get; } = []; private readonly ConcurrentDictionary<WebSocket, (SemaphoreSlim Lock, int Sub)> _clients = new();
    public HomeAssistantSim()
    {
        Add("light.salon", "on", new() { ["friendly_name"] = "Salon ışığı", ["brightness"] = 128, ["supported_color_modes"] = new JsonArray("color_temp", "rgb"), ["color_temp_kelvin"] = 2700 }); Add("light.koridor", "off", new() { ["friendly_name"] = "Koridor ışığı", ["supported_color_modes"] = new JsonArray("brightness") }); Add("switch.priz", "off", new() { ["friendly_name"] = "Çamaşır prizi", ["device_class"] = "outlet" });
        Add("sensor.salon_sicaklik", "21.5", new() { ["friendly_name"] = "Salon sıcaklığı", ["unit_of_measurement"] = "°C", ["device_class"] = "temperature" }); Add("binary_sensor.koridor_hareket", "off", new() { ["friendly_name"] = "Koridor hareketi", ["device_class"] = "motion" }); Add("climate.kombi", "heat", new() { ["friendly_name"] = "Kombi", ["temperature"] = 21, ["current_temperature"] = 20.5, ["hvac_modes"] = new JsonArray("off", "heat") });
        Add("cover.perde", "closed", new() { ["friendly_name"] = "Salon perdesi", ["current_position"] = 0, ["supported_features"] = 15 }); Add("fan.vantilator", "off", new() { ["friendly_name"] = "Vantilatör", ["percentage"] = 0, ["supported_features"] = 1 }); Add("media_player.tv", "paused", new() { ["friendly_name"] = "Televizyon", ["volume_level"] = 0.2, ["supported_features"] = 16389, ["device_class"] = "tv" }); Add("lock.kapi", "locked", new() { ["friendly_name"] = "Giriş kilidi" }); Add("camera.bahce", "idle", new() { ["friendly_name"] = "Bahçe kamerası" }); Add("sun.sun", "above_horizon", []); Add("sensor.uptime", "12", new() { ["friendly_name"] = "Çalışma süresi" });
    }
    public void Add(string id, string state, JsonObject attributes) => States[id] = new JsonObject { ["entity_id"] = id, ["state"] = state, ["attributes"] = attributes, ["last_updated"] = DateTime.UtcNow.ToString("O") };
    public async Task SetAsync(string id, string? state, Action<JsonObject>? change = null)
    {
        var s = (JsonObject)States[id].DeepClone(); if (state is not null) s["state"] = state; change?.Invoke((JsonObject)s["attributes"]!); s["last_updated"] = DateTime.UtcNow.ToString("O"); States[id] = s;
        foreach (var (ws, c) in _clients) if (c.Sub > 0) await Send(ws, new JsonObject { ["id"] = c.Sub, ["type"] = "event", ["event"] = new JsonObject { ["event_type"] = "state_changed", ["data"] = new JsonObject { ["entity_id"] = id, ["new_state"] = s.DeepClone() } } });
    }
    public void DropConnections() { foreach (var ws in _clients.Keys) ws.Abort(); }
    private async Task Send(WebSocket ws, JsonNode n) { if (!_clients.TryGetValue(ws, out var c)) return; await c.Lock.WaitAsync(); try { if (ws.State == WebSocketState.Open) await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(n), WebSocketMessageType.Text, true, default); } catch (WebSocketException) { } finally { c.Lock.Release(); } }

    protected override void Map(WebApplication app)
    {
        app.MapGet("/api/camera_proxy/{id}", (HttpContext c, string id) => c.Request.Headers.Authorization == $"Bearer {Token}" ? Results.Bytes(Pixel, "image/png") : Results.Unauthorized());
        app.Map("/api/websocket", async (HttpContext http) =>
        {
            using var ws = await http.WebSockets.AcceptWebSocketAsync(); _clients[ws] = (new(1, 1), 0); var buffer = new byte[65536]; var authed = false;
            try
            {
                await Send(ws, new JsonObject { ["type"] = "auth_required", ["ha_version"] = "2026.12.1" });
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buffer, http.RequestAborted); if (r.MessageType == WebSocketMessageType.Close) break; var m = JsonNode.Parse(buffer.AsSpan(0, r.Count))!; var type = (string?)m["type"]; var id = (int?)m["id"];
                    if (!authed) { if (type == "auth" && (string?)m["access_token"] == Token) { authed = true; await Send(ws, new JsonObject { ["type"] = "auth_ok" }); continue; } await Send(ws, new JsonObject { ["type"] = "auth_invalid", ["message"] = "Invalid access token" }); break; }
                    async Task Ok(JsonNode? result) => await Send(ws, new JsonObject { ["id"] = id, ["type"] = "result", ["success"] = true, ["result"] = result }); async Task No(string message) => await Send(ws, new JsonObject { ["id"] = id, ["type"] = "result", ["success"] = false, ["error"] = new JsonObject { ["code"] = "home_assistant_error", ["message"] = message } });
                    switch (type)
                    {
                        case "subscribe_events": _clients[ws] = (_clients[ws].Lock, id!.Value); await Ok(null); break;
                        case "get_states": await Ok(new JsonArray([.. States.Values.Select(s => s.DeepClone())])); break;
                        case "ping": await Send(ws, new JsonObject { ["id"] = id, ["type"] = "pong" }); break;
                        case "config/area_registry/list": await Ok(new JsonArray(new JsonObject { ["area_id"] = "salon", ["name"] = "Salon" }, new JsonObject { ["area_id"] = "koridor", ["name"] = "Koridor" })); break;
                        case "config/device_registry/list": await Ok(new JsonArray(new JsonObject { ["id"] = "dev1", ["area_id"] = "salon", ["manufacturer"] = "SimLight", ["model"] = "RGB-1", ["connections"] = new JsonArray(new JsonArray("mac", "a4:c1:38:00:00:01")) })); break;
                        case "config/entity_registry/list": await Ok(new JsonArray(new JsonObject { ["entity_id"] = "light.salon", ["device_id"] = "dev1" }, new JsonObject { ["entity_id"] = "light.koridor", ["area_id"] = "koridor" }, new JsonObject { ["entity_id"] = "sensor.uptime", ["entity_category"] = "diagnostic" })); break;
                        case "call_service":
                            {
                                var domain = (string)m["domain"]!; var service = (string)m["service"]!; var data = m["service_data"] as JsonObject; var entity = (string?)m["target"]?["entity_id"] ?? (string?)data?["entity_id"]; lock (Calls) Calls.Add($"{domain}.{service} {entity} {data?.ToJsonString()}");
                                if (entity is null || !States.ContainsKey(entity)) { await No("Entity not found"); break; } if (Refuse.Contains(entity)) { await No("Device is offline"); break; } await Ok(new JsonObject { ["context"] = new JsonObject() }); if (!Stuck.Contains(entity)) await Apply(entity, service, data); break;
                            }
                        default: await No("Unknown command."); break;
                    }
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
            finally { _clients.TryRemove(ws, out _); }
        });
    }
    private Task Apply(string id, string service, JsonObject? d) => service switch
    {
        "turn_on" => SetAsync(id, "on", a => { if (d?["brightness_pct"] is { } b) a["brightness"] = (int)Math.Round((int)b * 2.55); if (d?["rgb_color"] is { } c) { a["rgb_color"] = c.DeepClone(); a.Remove("color_temp_kelvin"); } if (d?["color_temp_kelvin"] is { } k) a["color_temp_kelvin"] = (int)k; }), "turn_off" => SetAsync(id, "off"), "toggle" => SetAsync(id, (string)States[id]["state"]! == "on" ? "off" : "on"),
        "set_temperature" => SetAsync(id, null, a => a["temperature"] = (double)d!["temperature"]!), "set_hvac_mode" => SetAsync(id, (string)d!["hvac_mode"]!), "open_cover" => SetAsync(id, "open", a => a["current_position"] = 100), "close_cover" => SetAsync(id, "closed", a => a["current_position"] = 0), "set_cover_position" => SetAsync(id, (int)d!["position"]! > 0 ? "open" : "closed", a => a["current_position"] = (int)d["position"]!),
        "set_percentage" => SetAsync(id, "on", a => a["percentage"] = (int)d!["percentage"]!), "lock" => SetAsync(id, "locked"), "unlock" => SetAsync(id, "unlocked"), "media_play" => SetAsync(id, "playing"), "media_pause" => SetAsync(id, "paused"), "volume_set" => SetAsync(id, null, a => a["volume_level"] = (double)d!["volume_level"]!), _ => Task.CompletedTask
    };
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
}
