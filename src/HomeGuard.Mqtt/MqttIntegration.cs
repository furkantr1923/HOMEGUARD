using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using HomeGuard.Core;
using MQTTnet;
using MQTTnet.Protocol;

namespace HomeGuard.Mqtt;

public sealed record MqttLogEntry(DateTime At, bool Outgoing, string Topic, string Payload, int Qos, bool Retain) { public string AtText => At.ToLocalTime().ToString("HH:mm:ss"); public string Direction => Outgoing ? "↑" : "↓"; }

/// <summary>MQTT istemcisi. Cihaz kontrolü yalnızca kullanıcının tanımladığı topic ve mesaj şemalarıyla yapılır.</summary>
public sealed class MqttIntegration(IntegrationRecord record, ISecretVault vault, IIntegrationStore store, IAppLog log) : SmartIntegrationBase(record)
{
    private const int HistoryLimit = 500, TopicLimit = 2000;
    private IMqttClient? _client; private bool _closing;
    private readonly ConcurrentQueue<MqttLogEntry> _history = new();
    private readonly ConcurrentDictionary<string, MqttLogEntry> _topics = new();
    private readonly ConcurrentDictionary<long, EntityState> _states = new();
    private readonly ConcurrentDictionary<string, byte> _subscriptions = new();
    public event Action<MqttLogEntry>? Message;
    public override bool PushesState => true;
    public IReadOnlyList<MqttLogEntry> History => [.. _history.Reverse()];
    /// <summary>Görülen her topic'in son mesajı.</summary>
    public IReadOnlyList<MqttLogEntry> Topics => [.. _topics.Values.OrderBy(t => t.Topic, StringComparer.Ordinal)];
    public IReadOnlyCollection<string> Subscriptions => [.. _subscriptions.Keys.Order()];
    private IntegrationConfig Config => IntegrationConfig.Of(Record);

    protected override async Task OpenAsync(CancellationToken ct)
    {
        await CloseAsync(); _closing = false;
        var c = Config; var tls = c.Bool("tls"); CertificateNotTrustedException? untrusted = null; var validate = Net.Validator(c.Fingerprint); var host = c["host"].Trim();
        if (host.Length == 0) throw new IntegrationException(L.T("Sunucu adresi girilmemiş."), LinkState.NotConfigured);
        var options = new MqttClientOptionsBuilder().WithTcpServer(host, c.Int("port", tls ? 8883 : 1883)).WithClientId($"homeguard-{Record.Id}-{Environment.MachineName.GetHashCode():x}").WithCleanSession().WithKeepAlivePeriod(TimeSpan.FromSeconds(30)).WithTimeout(TimeSpan.FromSeconds(8));
        if (c["username"].Length > 0) options.WithCredentials(c["username"], vault.Get(Record.SecretKey("password")) ?? "");
        if (tls) options.WithTlsOptions(o => o.UseTls().WithTargetHost(host).WithCertificateValidationHandler(a =>
        {
            try { return validate(this, a.Certificate, a.Chain, a.SslPolicyErrors); } catch (CertificateNotTrustedException e) { untrusted = new(host, e.Subject, e.Fingerprint, e.Reason); return false; }
        }));
        var client = new MqttClientFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e => { Receive(e.ApplicationMessage); return Task.CompletedTask; };
        client.DisconnectedAsync += e => { if (!_closing && ReferenceEquals(client, _client)) { log.Warn("MQTT bağlantısı koptu"); SetState(LinkState.Disconnected, L.T("MQTT sunucusuyla bağlantı koptu.")); } return Task.CompletedTask; };
        try
        {
            var r = await client.ConnectAsync(options.Build(), ct);
            if (r.ResultCode != MqttClientConnectResultCode.Success) throw Refused(r.ResultCode);
        }
        catch
        {
            client.Dispose();
            if (untrusted is not null) throw untrusted;
            throw;
        }
        _client = client; _subscriptions.Clear();
        foreach (var t in c["topics"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) await SubscribeAsync(t, ct);
        foreach (var d in store.MqttDevices(Record.Id)) if (d.StateTopic.Length > 0) await SubscribeAsync(d.StateTopic, ct);

        static IntegrationException Refused(MqttClientConnectResultCode code) => code is MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized
            ? new(L.T("MQTT sunucusu kullanıcı adını veya parolayı kabul etmedi."), LinkState.AuthenticationFailed) : new(L.T("MQTT sunucusu bağlantıyı reddetti: {0}", code));
    }

    private IMqttClient Client => _client is { IsConnected: true } c ? c : throw new IntegrationException(L.T("MQTT sunucusuna bağlı değil."));

    public async Task SubscribeAsync(string topic, CancellationToken ct = default)
    {
        if (MqttTopics.ValidateFilter(topic) is { } error) throw new IntegrationException(error, LinkState.Connected);
        var r = await Client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topic, MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        if (r.Items.Any(i => (int)i.ResultCode >= 128)) throw new IntegrationException(L.T("Sunucu “{0}” aboneliğine izin vermedi.", topic), LinkState.Connected);
        _subscriptions[topic] = 0;
    }
    public async Task UnsubscribeAsync(string topic, CancellationToken ct = default) { await Client.UnsubscribeAsync(topic, ct); _subscriptions.TryRemove(topic, out _); }

    public async Task PublishAsync(string topic, string payload, bool requireJson = false, bool retain = false, CancellationToken ct = default)
    {
        if (MqttTopics.ValidateName(topic) is { } error) throw new IntegrationException(error, LinkState.Connected);
        if (requireJson && MqttTopics.ValidateJson(payload) is { } bad) throw new IntegrationException(bad, LinkState.Connected);
        var r = await Client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).WithRetainFlag(retain).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), ct);
        if (!r.IsSuccess) throw new IntegrationException(L.T("Sunucu mesajı kabul etmedi: {0}", r.ReasonCode), LinkState.Connected);
        Remember(new(DateTime.UtcNow, true, topic, payload, 1, retain));
    }

    private void Receive(MqttApplicationMessage m)
    {
        var bytes = m.Payload.ToArray(); var text = bytes.Length > 64_000 ? L.T("({0} bayt)", bytes.Length) : Encoding.UTF8.GetString(bytes);
        var entry = new MqttLogEntry(DateTime.UtcNow, false, m.Topic, text, (int)m.QualityOfServiceLevel, m.Retain);
        if (_topics.Count < TopicLimit || _topics.ContainsKey(m.Topic)) _topics[m.Topic] = entry;
        Remember(entry);
        foreach (var d in store.MqttDevices(Record.Id).Where(d => d.StateTopic.Length > 0 && MqttTopics.Matches(d.StateTopic, m.Topic)))
            if (MqttTopics.Interpret(d, text, _states.GetValueOrDefault(d.Id)) is { } state) { _states[d.Id] = state; Push(Key(d), state); }
    }
    private void Remember(MqttLogEntry e) { _history.Enqueue(e); while (_history.Count > HistoryLimit) _history.TryDequeue(out _); Message?.Invoke(e); }

    private static string Key(MqttDeviceDefinition d) => $"mqtt:{d.Id}";
    public override Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RemoteEntity>>([.. store.MqttDevices(Record.Id).Select(d => new RemoteEntity(Key(d), d.Name, d.Kind, MqttTopics.CapabilitiesOf(d), _states.GetValueOrDefault(d.Id) ?? EntityState.Unavailable(L.T("Henüz durum mesajı gelmedi"))))]);
    public override Task<EntityState?> ReadAsync(string externalId, CancellationToken ct) => Task.FromResult(long.TryParse(externalId.AsSpan(5), out var id) ? _states.GetValueOrDefault(id) : null);

    public override async Task SendAsync(string externalId, DeviceCommand command, CancellationToken ct)
    {
        var d = store.MqttDevices(Record.Id).FirstOrDefault(x => Key(x) == externalId) ?? throw new IntegrationException(L.T("Cihaz tanımı bulunamadı."), LinkState.Connected);
        var on = _states.GetValueOrDefault(d.Id)?.On;
        var payload = command.Kind switch
        {
            CommandKind.TurnOn or CommandKind.Open or CommandKind.Lock => d.PayloadOn, CommandKind.TurnOff or CommandKind.Close or CommandKind.Unlock => d.PayloadOff,
            CommandKind.Toggle => on is null ? throw new IntegrationException(L.T("Cihazın şu anki durumu bilinmiyor; aç veya kapat komutunu kullanın."), LinkState.Connected) : on.Value ? d.PayloadOff : d.PayloadOn,
            CommandKind.SetBrightness when d.BrightnessTemplate.Length > 0 => d.BrightnessTemplate.Replace("{value}", Math.Round((command.Number ?? 0) / 100 * d.BrightnessMax).ToString(CultureInfo.InvariantCulture)),
            _ => throw new IntegrationException(L.T("Bu cihaz için bu komutun mesaj şeması tanımlı değil."), LinkState.Connected)
        };
        if (d.CommandTopic.Length == 0) throw new IntegrationException(L.T("Bu cihazın komut topic'i yok; yalnızca izlenebilir."), LinkState.Connected);
        await PublishAsync(d.CommandTopic, payload, payload.TrimStart().StartsWith('{'), ct: ct);
    }

    private async Task CloseAsync()
    {
        _closing = true; var c = _client; _client = null; if (c is null) return;
        try { if (c.IsConnected) await c.DisconnectAsync(); } catch (Exception e) when (e is MQTTnet.Exceptions.MqttCommunicationException or OperationCanceledException) { }
        c.Dispose();
    }
    public override async ValueTask DisposeAsync() { await CloseAsync(); await base.DisposeAsync(); }
}

public static class MqttTopics
{
    public static string? ValidateName(string topic) => string.IsNullOrWhiteSpace(topic) ? L.T("Topic boş olamaz.") : topic.IndexOfAny(['+', '#', '\0']) >= 0 ? L.T("Yayın yapılan topic'te + veya # kullanılamaz.") : Encoding.UTF8.GetByteCount(topic) > 65535 ? L.T("Topic çok uzun.") : null;
    public static string? ValidateFilter(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return L.T("Topic boş olamaz.");
        var parts = filter.Split('/');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Contains('#') && (parts[i] != "#" || i != parts.Length - 1)) return L.T("# yalnızca topic'in en sonunda tek başına kullanılabilir.");
            if (parts[i].Contains('+') && parts[i] != "+") return L.T("+ bir düzeyin tamamının yerine geçer; başka karakterle birleşemez.");
        }
        return null;
    }
    public static string? ValidateJson(string payload) { try { using var _ = JsonDocument.Parse(payload); return null; } catch (JsonException) { return L.T("Mesaj geçerli bir JSON değil."); } }

    public static bool Matches(string filter, string topic)
    {
        var f = filter.Split('/'); var t = topic.Split('/');
        if (t[0].StartsWith('$') && (f[0] is "+" or "#")) return false; // $SYS topics are never matched by a leading wildcard
        for (var i = 0; i < f.Length; i++) { if (f[i] == "#") return true; if (i >= t.Length || (f[i] != "+" && f[i] != t[i])) return false; }
        return f.Length == t.Length;
    }

    public static Capability CapabilitiesOf(MqttDeviceDefinition d)
    {
        if (d.Kind == DeviceKind.Sensor) return Capability.ReadValue;
        if (d.Kind == DeviceKind.BinarySensor || d.CommandTopic.Length == 0) return Capability.ReadBinary;
        return d.Kind switch { DeviceKind.Cover => Capability.OpenClose, DeviceKind.Lock => Capability.Lock, _ => Capability.OnOff | (d.BrightnessTemplate.Length > 0 ? Capability.Brightness : 0) };
    }

    /// <summary>Tanım hatalarını kaydetmeden önce bildirir.</summary>
    public static string? Validate(MqttDeviceDefinition d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) return L.T("Cihaza bir ad verin.");
        if (d.StateTopic.Length == 0) return L.T("Durum topic'i gerekli: HomeGuard komutun gerçekten uygulandığını bu topic'ten doğrular.");
        if (ValidateFilter(d.StateTopic) is { } s) return s;
        if (d.CommandTopic.Length > 0 && ValidateName(d.CommandTopic) is { } c) return c;
        if (d.Kind is not (DeviceKind.Sensor or DeviceKind.BinarySensor) && d.CommandTopic.Length == 0) return L.T("Kontrol edilecek cihaz için komut topic'i gerekli.");
        foreach (var p in new[] { d.PayloadOn, d.PayloadOff, d.BrightnessTemplate.Replace("{value}", "1") }) if (p.TrimStart().StartsWith('{') && ValidateJson(p) is { } j) return $"{j} ({p})";
        if (d.BrightnessTemplate.Length > 0 && !d.BrightnessTemplate.Contains("{value}")) return L.T("Parlaklık şablonunda {value} yer tutucusu olmalı.");
        return null;
    }

    /// <summary>Durum mesajını cihaz tanımına göre yorumlar. Beklenen alan yoksa null (mesaj bu cihazın durumunu anlatmıyor).</summary>
    public static EntityState? Interpret(MqttDeviceDefinition d, string payload, EntityState? previous)
    {
        string? text = payload.Trim(); double? brightness = null; double? power = null;
        JsonElement? root = null;
        if (text.StartsWith('{')) try { using var doc = JsonDocument.Parse(text); root = doc.RootElement.Clone(); } catch (JsonException) { return null; }
        if (d.StatePath.Length > 0) { if (root is null) return null; text = root.Value.Path(d.StatePath).Str(); }
        if (root is { } r) { if (d.BrightnessPath.Length > 0 && r.Path(d.BrightnessPath).Num() is { } b) brightness = Math.Round(b / d.BrightnessMax * 100); power = r.Path("power").Num() ?? r.Path("ENERGY.Power").Num(); }
        if (text is null && brightness is null && power is null) return null;
        var state = (previous ?? new EntityState()) with { Available = true, Raw = text ?? previous?.Raw ?? "", At = DateTime.UtcNow, Brightness = brightness ?? previous?.Brightness, PowerWatts = power ?? previous?.PowerWatts, Unit = d.Unit.Length > 0 ? d.Unit : null };
        if (text is null) return state;
        if (d.Kind == DeviceKind.Sensor) return state with { Value = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null };
        bool? on = Same(text, Plain(d.PayloadOn, d.StatePath)) || text is "true" or "1" || Same(text, "on") ? true : Same(text, Plain(d.PayloadOff, d.StatePath)) || text is "false" or "0" || Same(text, "off") ? false : null;
        return on is null ? null : state with { On = on };
        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static string Plain(string p, string path) { if (!p.TrimStart().StartsWith('{')) return p; try { using var j = JsonDocument.Parse(p); return j.RootElement.Path(path.Length > 0 ? path : "state").Str() ?? p; } catch (JsonException) { return p; } }
    }
}
