using System.Text;
using HomeGuard.DeviceAdapters;
using HomeGuard.Mqtt;
using HomeGuard.Onvif;
using HomeGuard.RouterIntegrations;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace HomeGuard.Tests;

/// <summary>Bu dosyadaki bütün testler SİMÜLATÖR kullanır; gerçek donanım testi değildir.</summary>
public sealed class IntegrationTests
{
    private static Dictionary<string, string> Url(SimServer s) => new() { ["url"] = s.Url };

    [Fact(DisplayName = "22-26 Home Assistant: bağlantı, keşif, ampul/priz kontrolü, sensör (simülatör)")]
    public async Task HomeAssistant()
    {
        await using var s = new HomeAssistantSim(); await s.StartAsync(); await using var k = new Kit(true); var (_, d) = await k.ConnectAsync("home_assistant", Url(s), new() { ["token"] = "sim-token" }); Device D(string id) => d.First(x => x.ExternalId == id); var c = k.Host.SmartHome;
        Assert.DoesNotContain(d, x => x.ExternalId == "sun.sun"); Assert.Equal("Salon", k.Host.Store.Rooms(k.Home().Id).First(r => r.Id == D("light.salon").RoomId).Name); Assert.True(D("light.salon").Capabilities.HasFlag(Capability.Color)); Assert.False(D("light.koridor").Capabilities.HasFlag(Capability.Color));
        Assert.True((await c.SendAsync(D("light.salon").Id, new(CommandKind.SetBrightness, 80), "t")).Ok); Assert.Equal(80, c.StateOf(D("light.salon").Id)!.Brightness); Assert.True((await c.SendAsync(D("light.salon").Id, new(CommandKind.SetColor, Text: "#FF8800"), "t")).Ok); Assert.True((await c.SendAsync(D("switch.priz").Id, new(CommandKind.TurnOn), "t")).Ok); Assert.Equal(21.5, c.StateOf(D("sensor.salon_sicaklik").Id)!.CurrentTemperature);
        Assert.True((await c.SendAsync(D("climate.kombi").Id, new(CommandKind.SetTemperature, 23.5), "t")).Ok); Assert.True((await c.SendAsync(D("cover.perde").Id, new(CommandKind.SetPosition, 45), "t")).Ok); Assert.True((await c.SendAsync(D("lock.kapi").Id, new(CommandKind.Unlock), "t")).Ok); Assert.True((await c.SendAsync(D("media_player.tv").Id, new(CommandKind.SetVolume, 35), "t")).Ok); Assert.True((await c.SendAsync(D("fan.vantilator").Id, new(CommandKind.SetFanSpeed, 60), "t")).Ok);
        Assert.NotNull(await c.SnapshotAsync(D("camera.bahce").Id, default)); Assert.Equal(CommandOutcome.Failed, (await c.SendAsync(D("light.koridor").Id, new(CommandKind.SetColor, Text: "#FF0000"), "t")).Outcome); // unsupported by the device
    }

    [Fact(DisplayName = "Komut dürüstlüğü: reddedilen başarısız, durum değişmeyen 'doğrulanamadı' sayılır (simülatör)")]
    public async Task HonestResults()
    {
        await using var s = new HomeAssistantSim(); s.Stuck.Add("light.koridor"); s.Refuse.Add("switch.priz"); await s.StartAsync(); await using var k = new Kit(true); var (_, d) = await k.ConnectAsync("home_assistant", Url(s), new() { ["token"] = "sim-token" }); var c = k.Host.SmartHome; long Id(string e) => d.First(x => x.ExternalId == e).Id;
        Assert.Equal(CommandOutcome.Unconfirmed, (await c.SendAsync(Id("light.koridor"), new(CommandKind.TurnOn), "t")).Outcome); var no = await c.SendAsync(Id("switch.priz"), new(CommandKind.TurnOn), "t"); Assert.Equal(CommandOutcome.Failed, no.Outcome); Assert.Contains("offline", no.Message);
        var g = await c.SendGroupAsync([Id("light.salon"), Id("light.koridor"), Id("switch.priz"), Id("sensor.salon_sicaklik")], new(CommandKind.TurnOn), "t"); Assert.Equal((1, 1, 1), (g.Confirmed, g.Unconfirmed, g.Failed));
    }

    [Fact(DisplayName = "44 Yanlış token reddedilir ve hiçbir kayıt kalmaz; bağlantı kopunca yeniden bağlanır (simülatör)")]
    public async Task WrongTokenAndReconnect()
    {
        await using var s = new HomeAssistantSim(); await s.StartAsync(); await using var k = new Kit(true); var e = await Assert.ThrowsAsync<IntegrationException>(() => k.ConnectAsync("home_assistant", Url(s), new() { ["token"] = "yanlis" })); Assert.Equal(LinkState.AuthenticationFailed, e.State); Assert.Empty(k.Host.Store.Integrations());
        var (r, d) = await k.ConnectAsync("home_assistant", Url(s), new() { ["token"] = "sim-token" }); var lamp = d.First(x => x.ExternalId == "light.koridor"); s.DropConnections(); await Kit.Until(() => k.Host.SmartHome.LinkOf(r) != LinkState.Connected); Assert.False(k.Host.SmartHome.StateOf(lamp.Id)!.Available); await Kit.Until(() => k.Host.SmartHome.LinkOf(r) == LinkState.Connected, 9000); await Kit.Until(() => k.Host.SmartHome.StateOf(lamp.Id)!.Available); Assert.Equal(DeviceStatus.Online, k.Host.Registry.Find(lamp.Id)!.Status);
    }

    [Fact(DisplayName = "Erişilemeyen adres anlaşılır hata verir, uygulama çökmez")]
    public async Task Unreachable() { await using var k = new Kit(true); var e = await Assert.ThrowsAsync<IntegrationException>(() => k.ConnectAsync("home_assistant", new() { ["url"] = "http://127.0.0.1:9" }, new() { ["token"] = "x" })); Assert.Contains("reddetti", e.Message); await Assert.ThrowsAsync<IntegrationException>(() => k.ConnectAsync("shelly", new() { ["url"] = "abc def" })); }

    [Fact(DisplayName = "TLS: kendi imzalı sertifika onaysız kabul edilmez; parmak izi onaylanınca bağlanır (simülatör)")]
    public async Task Pinning()
    {
        await using var s = new HomeAssistantSim(); await s.StartAsync(https: true); await using var k = new Kit(true); var e = await Assert.ThrowsAsync<CertificateNotTrustedException>(() => k.ConnectAsync("home_assistant", Url(s), new() { ["token"] = "sim-token" })); Assert.Equal(s.Fingerprint, e.Fingerprint);
        var c = Url(s); c["fingerprint"] = "AA:BB"; await Assert.ThrowsAsync<CertificateNotTrustedException>(() => k.ConnectAsync("home_assistant", c, new() { ["token"] = "sim-token" })); c["fingerprint"] = e.Fingerprint; var (_, d) = await k.ConnectAsync("home_assistant", c, new() { ["token"] = "sim-token" }); Assert.NotEmpty(d);
    }

    private static async Task<(MqttServer Server, int Port)> Broker(string? user = null, string? password = null)
    {
        var port = Free(); var server = new MqttServerFactory().CreateMqttServer(new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointBoundIPAddress(System.Net.IPAddress.Loopback).WithDefaultEndpointBoundIPV6Address(System.Net.IPAddress.None).WithDefaultEndpointPort(port).Build());
        server.ValidatingConnectionAsync += a => { if (user is not null && (a.UserName != user || a.Password != password)) a.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword; return Task.CompletedTask; }; await server.StartAsync(); return (server, port);
        static int Free() { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    }

    [Fact(DisplayName = "27-30, 45 MQTT: bağlantı, yanlış parola, yayın, alma, kontrol ve kopma (yerel broker + sanal cihaz)")]
    public async Task Mqtt()
    {
        var (server, port) = await Broker("ev", "parola"); await using var k = new Kit(true); var config = new Dictionary<string, string> { ["host"] = "127.0.0.1", ["port"] = $"{port}", ["username"] = "ev", ["topics"] = "ev/#" };
        var wrong = await Assert.ThrowsAsync<IntegrationException>(() => k.ConnectAsync("mqtt", config, new() { ["password"] = "yanlis" })); Assert.Equal(LinkState.AuthenticationFailed, wrong.State); var (r, _) = await k.ConnectAsync("mqtt", config, new() { ["password"] = "parola" }); var m = (MqttIntegration)k.Host.SmartHome.Find(r.Id)!;
        await m.PublishAsync("ev/deneme", "{\"a\":1}", true); await Kit.Until(() => m.Topics.Any(t => t.Topic == "ev/deneme")); await Assert.ThrowsAsync<IntegrationException>(() => m.PublishAsync("ev/deneme", "{bozuk", true)); await Assert.ThrowsAsync<IntegrationException>(() => m.PublishAsync("ev/#", "x"));
        k.Host.Store.Save(new MqttDeviceDefinition { IntegrationId = r.Id, Name = "Zigbee lamba", Kind = DeviceKind.Light, StateTopic = "z/lamba", CommandTopic = "z/lamba/set", StatePath = "state", PayloadOn = "{\"state\":\"ON\"}", PayloadOff = "{\"state\":\"OFF\"}", BrightnessPath = "brightness", BrightnessTemplate = "{\"brightness\":{value}}", BrightnessMax = 254 }); await m.SubscribeAsync("z/lamba"); k.Host.SmartHome.Import(r, await m.ListAsync(default), _ => true); var lamp = k.Host.Registry.All.First(d => d.Name == "Zigbee lamba"); Assert.False(k.Host.SmartHome.StateOf(lamp.Id)!.Available);
        async Task Device(string payload) => await server.InjectApplicationMessage(new InjectedMqttApplicationMessage(new MQTTnet.MqttApplicationMessageBuilder().WithTopic("z/lamba").WithPayload(payload).Build()) { SenderClientId = "sim" }); var answer = true; server.InterceptingPublishAsync += async a => { if (!answer || a.ApplicationMessage.Topic != "z/lamba/set") return; var t = Encoding.UTF8.GetString(System.Buffers.BuffersExtensions.ToArray(a.ApplicationMessage.Payload)); await Task.Yield(); _ = Device(t.Contains("brightness") ? "{\"state\":\"ON\",\"brightness\":127}" : t); };
        await Device("{\"state\":\"OFF\",\"brightness\":0}"); await Kit.Until(() => k.Host.SmartHome.StateOf(lamp.Id)!.Available); Assert.True((await k.Host.SmartHome.SendAsync(lamp.Id, new(CommandKind.TurnOn), "t")).Ok); Assert.True((await k.Host.SmartHome.SendAsync(lamp.Id, new(CommandKind.SetBrightness, 50), "t")).Ok); answer = false; Assert.Equal(CommandOutcome.Unconfirmed, (await k.Host.SmartHome.SendAsync(lamp.Id, new(CommandKind.TurnOff), "t")).Outcome); // no reply from the device is never success
        await server.StopAsync(); await Kit.Until(() => k.Host.SmartHome.LinkOf(r) != LinkState.Connected); Assert.False(k.Host.SmartHome.StateOf(lamp.Id)!.Available); server.Dispose();
    }

    [Theory(DisplayName = "MQTT topic eşleşmesi")]
    [InlineData("a/+/c", "a/b/c", true)][InlineData("a/#", "a/b/c", true)][InlineData("a/#", "a", true)][InlineData("a/+", "a/b/c", false)][InlineData("#", "$SYS/x", false)][InlineData("a", "a", true)]
    public void Topics(string f, string t, bool ok) => Assert.Equal(ok, MqttTopics.Matches(f, t));
    [Fact(DisplayName = "MQTT şema doğrulama")]
    public void Schema() { Assert.NotNull(MqttTopics.ValidateFilter("a/#/b")); Assert.NotNull(MqttTopics.ValidateFilter("a/b+")); Assert.NotNull(MqttTopics.Validate(new() { Name = "x", StateTopic = "s", CommandTopic = "c", PayloadOn = "{bozuk" })); Assert.Null(MqttTopics.Validate(new() { Name = "x", StateTopic = "s", CommandTopic = "c" })); Assert.Null(MqttTopics.Interpret(new() { StatePath = "state" }, "düz metin", null)); Assert.Equal(21.5, MqttTopics.Interpret(new() { Kind = DeviceKind.Sensor, StatePath = "t.v" }, "{\"t\":{\"v\":21.5}}", null)!.Value); }

    [Fact(DisplayName = "Philips Hue: eşleştirme, https parmak izi, renk ve sensör (simülatör)")]
    public async Task Hue()
    {
        await using var s = new HueSim(); await s.StartAsync(https: true); await using var k = new Kit(true); await Assert.ThrowsAsync<CertificateNotTrustedException>(() => HueIntegration.PairAsync(s.Url, null, default)); var e = await Assert.ThrowsAsync<IntegrationException>(() => HueIntegration.PairAsync(s.Url, s.Fingerprint, default)); Assert.Contains("düğmeye", e.Message); s.ButtonPressed = true; var key = await HueIntegration.PairAsync(s.Url, s.Fingerprint, default);
        var (_, d) = await k.ConnectAsync("hue", new() { ["url"] = s.Url, ["fingerprint"] = s.Fingerprint! }, new() { ["appkey"] = key }); Assert.Equal(3, d.Count); var l = d.First(x => x.Kind == DeviceKind.Light); foreach (var c in new DeviceCommand[] { new(CommandKind.TurnOn), new(CommandKind.SetBrightness, 30), new(CommandKind.SetColor, Text: "#3366FF"), new(CommandKind.SetColorTemperature, 4000), new(CommandKind.TurnOff) }) { var r = await k.Host.SmartHome.SendAsync(l.Id, c, "t"); Assert.True(r.Ok, $"{c}: {r.Message}"); }
        Assert.True(k.Host.SmartHome.StateOf(d.First(x => x.Kind == DeviceKind.BinarySensor).Id)!.On);
    }

    [Theory(DisplayName = "Shelly: Gen1/Gen2, parolalı ve parolasız (simülatör)")][InlineData(2, null)][InlineData(2, "gizli")][InlineData(1, null)][InlineData(1, "gizli")]
    public async Task Shelly(int gen, string? password)
    {
        await using var s = new ShellySim(gen, password); await s.StartAsync(); await using var k = new Kit(true); if (password is not null) Assert.Equal(LinkState.AuthenticationFailed, (await Assert.ThrowsAsync<IntegrationException>(() => k.ConnectAsync("shelly", Url(s), new() { ["password"] = "yanlis" }))).State);
        k.Host.Registry.Apply(k.Home().Id, [k.Seen("192.168.50.33", "A8:03:2A:B1:23:45")], false); var (_, d) = await k.ConnectAsync("shelly", Url(s), new() { ["password"] = password }); var relay = d.First(x => x.Capabilities.HasFlag(Capability.OnOff)); Assert.NotNull(relay.LinkedDeviceId); // same physical device as the network record
        Assert.True((await k.Host.SmartHome.SendAsync(relay.Id, new(CommandKind.TurnOn), "t")).Ok); Assert.True(s.On); Assert.Equal(42.5, k.Host.SmartHome.StateOf(relay.Id)!.PowerWatts); Assert.True((await k.Host.SmartHome.SendAsync(relay.Id, new(CommandKind.Toggle), "t")).Ok); Assert.False(s.On); if (gen == 2) Assert.True((await k.Host.SmartHome.SendAsync(d.First(x => x.Kind == DeviceKind.Cover).Id, new(CommandKind.SetPosition, 40), "t")).Ok);
    }

    [Fact(DisplayName = "ESPHome web_server (simülatör)")]
    public async Task EspHome() { await using var s = new EspHomeSim(); await s.StartAsync(); await using var k = new Kit(true); var (_, d) = await k.ConnectAsync("esphome", Url(s)); Assert.Equal(4, d.Count); k.Host.SmartHome.VerifyTimeout = TimeSpan.FromSeconds(4); Assert.True((await k.Host.SmartHome.SendAsync(d.First(x => x.Kind == DeviceKind.Switch).Id, new(CommandKind.TurnOn), "t")).Ok); Assert.True(s.Relay); Assert.True((await k.Host.SmartHome.SendAsync(d.First(x => x.Kind == DeviceKind.Light).Id, new(CommandKind.SetBrightness, 40), "t")).Ok); Assert.Equal(("%", 37.2), (k.Host.SmartHome.StateOf(d.First(x => x.Kind == DeviceKind.Sensor).Id)!.Unit, k.Host.SmartHome.StateOf(d.First(x => x.Kind == DeviceKind.Sensor).Id)!.Value!.Value)); }

    [Fact(DisplayName = "31-32, 45 ONVIF/RTSP kamera: yetki, yanlış parola, saat farkı, hareket olayı, kart kayıtları (simülatör)")]
    public async Task Camera()
    {
        await using var s = new CameraSim(); await s.StartAsync(); await using var k = new Kit(true); CameraRecord C() => new() { HomeId = k.Home().Id, Name = "Bahçe", OnvifUrl = s.OnvifUrl, Username = "izleyici", AuthorizationConfirmed = true }; var none = C(); none.AuthorizationConfirmed = false; await Assert.ThrowsAsync<IntegrationException>(() => k.Host.Cameras.AddAsync(none, "kamera-parola", default));
        Assert.Equal(LinkState.AuthenticationFailed, (await Assert.ThrowsAsync<IntegrationException>(() => k.Host.Cameras.AddAsync(C(), "yanlis", default))).State); Assert.Empty(k.Host.Store.Cameras()); var c = await k.Host.Cameras.AddAsync(C(), "kamera-parola", default); Assert.Equal(("SimCam", "main", false), (c.Manufacturer, c.ProfileToken, c.RecordAudio)); Assert.True(CameraService.Features(c)!.PrivacyMask); Assert.Equal("kamera-parola", k.Host.Cameras.Password(c));
        await Task.Delay(700); s.TriggerMotion(true); await Kit.Until(() => k.Host.Cameras.Motion(c.Id)); Assert.Contains(k.Host.Store.CameraEvents(c.Id), e => e.Kind == "Hareket"); using var client = new OnvifClient(s.OnvifUrl, "izleyici", "kamera-parola"); await client.ConnectAsync(default); Assert.Equal("SD kart", Assert.Single(await client.RecordingsAsync(default)).Source); Assert.StartsWith("rtsp://", await client.ReplayUriAsync("rec1", default));
        var direct = await k.Host.Cameras.AddAsync(new() { HomeId = c.HomeId, Name = "RTSP", RtspUrl = $"rtsp://izleyici:kamera-parola@127.0.0.1:{s.RtspPort}/stream1", AuthorizationConfirmed = true }, "kamera-parola", default); Assert.DoesNotContain("kamera-parola", direct.RtspUrl); Assert.Equal("izleyici", direct.Username); Assert.Contains("404", (await Assert.ThrowsAsync<IntegrationException>(() => RtspProbe.CheckAsync(s.RtspUrl + "x", "izleyici", "kamera-parola", default))).Message);
    }

    [Fact(DisplayName = "33 Router: OpenWrt entegrasyonu ve desteklenmeyen özelliklerin gerekçesi (simülatör)")]
    public async Task Router()
    {
        await using var s = new OpenWrtSim(); await s.StartAsync(); await using var k = new Kit(true); var basic = await k.Host.Router.ReadAsync(default); Assert.All(basic.Features.Where(f => !f.Supported), f => Assert.NotEmpty(f.Reason)); Assert.False(basic.Features.First(f => f.Id == RouterFeatureId.Reboot).Supported);
        await Assert.ThrowsAsync<IntegrationException>(() => k.Host.Router.ConfigureAsync(s.Url, "root", "yanlis", null, default)); Assert.False(k.Host.Router.HasIntegration); await k.Host.Router.ConfigureAsync(s.Url, "root", "router-pass", null, default); var r = await k.Host.Router.ReadAsync(default); Assert.Equal(("Sim Router AX", "OpenWrt 24.10.2"), (r.Model, r.Firmware)); Assert.Equal("A4:C1:38:12:34:56", Assert.Single(r.Clients!).Mac); Assert.Single(r.Forwards!);
        var guest = r.Wifi!.First(w => w.LooksLikeGuest); Assert.False(guest.Enabled); await k.Host.Router.SetWifiAsync(guest, true, default); Assert.True((await k.Host.Router.ReadAsync(default)).Wifi!.First(w => w.LooksLikeGuest).Enabled); await k.Host.Router.RebootAsync(default); Assert.Equal(1, s.Reboots);
    }
}
