using System.Text.Json;

namespace HomeGuard.Core;

public enum FieldKind { Text, Secret, Number, Bool }
public sealed record ConfigField(string Key, string Label, FieldKind Kind = FieldKind.Text, string Default = "", string? Hint = null, bool Required = false);
public enum Support { None, Partial, Full }
public enum IntegrationRoute { Direct, ViaHomeAssistant, Camera, Discovery }

/// <summary>Bir entegrasyonun gerçekte ne yapabildiğinin beyanı. Kullanıcıya olduğu gibi gösterilir.</summary>
public sealed record IntegrationDescriptor(string Type, string Name, string Icon, IntegrationRoute Route, Support Discover, Support Monitor, Support Control, string Method, string Requirements, string[] Features, string Limits, ConfigField[] Fields)
{
    /// <summary>Ağ keşfindeki üretici/ad metninde aranan ipuçları.</summary>
    public string[] BrandHints { get; init; } = [];
    public bool CanAdd => Route == IntegrationRoute.Direct;
}

public static class IntegrationCatalog
{
    private static readonly ConfigField Address = new("url", "Adres", Hint: "Örnek: http://192.168.1.10", Required: true);
    public static readonly IReadOnlyList<IntegrationDescriptor> All =
    [
        new("home_assistant", "Home Assistant", "House", IntegrationRoute.Direct, Support.Full, Support.Full, Support.Full, "Resmî WebSocket ve REST API'si", "Ağınızda çalışan bir Home Assistant ve profil sayfasından oluşturulan uzun ömürlü erişim belirteci.",
            ["Işık, anahtar, sensör, termostat, perde, fan, medya, kilit ve kamera varlıkları", "Anlık durum bildirimi", "Alan (oda) adlarıyla eşleştirme"], "Hangi cihazların görüneceği Home Assistant kurulumunuza bağlıdır.",
            [new("url", "Home Assistant adresi", Default: "http://homeassistant.local:8123", Required: true, Hint: "https kullanıyorsanız https:// ile yazın."), new("token", "Uzun ömürlü erişim belirteci", FieldKind.Secret, Required: true, Hint: "Home Assistant > Profil > Güvenlik > Uzun ömürlü erişim belirteçleri")]) { BrandHints = ["home assistant", "homeassistant", "nabu casa"] },
        new("mqtt", "MQTT", "Radio", IntegrationRoute.Direct, Support.None, Support.Full, Support.Full, "MQTT 3.1.1/5 istemcisi", "Ağınızda bir MQTT sunucusu (ör. Mosquitto) ve gerekiyorsa size ait kullanıcı bilgisi.",
            ["Abone olma, yayınlama ve mesaj geçmişi", "TLS ve sertifika parmak izi onayı", "Sizin tanımladığınız topic ve mesaj şemalarıyla cihaz kontrolü"], "Cihazları kendisi bulmaz: her cihazın durum ve komut topic'ini siz tanımlarsınız.",
            [new("host", "Sunucu (broker) adresi", Required: true), new("port", "Port", FieldKind.Number, "1883"), new("tls", "TLS kullan (genellikle port 8883)", FieldKind.Bool, "false"), new("username", "Kullanıcı adı"), new("password", "Parola", FieldKind.Secret), new("topics", "İzlenecek topic'ler", Default: "", Hint: "Virgülle ayırın. Örnek: zigbee2mqtt/#, tele/+/SENSOR")]),
        new("hue", "Philips Hue", "Lightbulb", IntegrationRoute.Direct, Support.Full, Support.Full, Support.Full, "Hue Bridge yerel API'si (CLIP v2)", "Hue Bridge v2. Eşleştirmek için köprünün üzerindeki düğmeye bir kez basmanız gerekir.",
            ["Aç/kapat, parlaklık, renk, renk sıcaklığı", "Hareket ve sıcaklık sensörü okuma", "Yerel çalışır, bulut gerekmez"], "Köprüsüz (Bluetooth) Hue ampulleri desteklenmez.", [new("url", "Köprü adresi", Hint: "Örnek: https://192.168.1.20", Required: true)]) { BrandHints = ["signify", "philips lighting", "hue bridge"] },
        new("shelly", "Shelly", "Plug", IntegrationRoute.Direct, Support.Full, Support.Full, Support.Full, "Shelly yerel HTTP API'si (Gen1 ve Gen2+ RPC)", "Cihazın yerel IP adresi. Cihazda parola tanımlıysa o parola.",
            ["Röle, dimmer/ışık ve perde kontrolü", "Güç ve enerji ölçümü, sıcaklık/nem okuma", "Bulut gerekmez"], "Pille çalışan sensörler uyuduğu için yalnızca uyanıkken yanıt verir.", [Address, new("password", "Cihaz parolası (varsa)", FieldKind.Secret)]) { BrandHints = ["shelly", "allterco"] },
        new("esphome", "ESPHome", "Cpu", IntegrationRoute.Direct, Support.Full, Support.Full, Support.Full, "ESPHome web_server REST/olay API'si", "Cihazın YAML dosyasında web_server bileşeni açık olmalı.",
            ["Anahtar, ışık, fan ve perde kontrolü", "Sensör ve durum sensörü okuma"], "Yalnızca web_server açık cihazlar. Şifreli yerel API (port 6053) için Home Assistant'ı kullanın.", [Address, new("username", "Kullanıcı adı (varsa)"), new("password", "Parola (varsa)", FieldKind.Secret)]) { BrandHints = ["esphome"] },
        new("onvif", "ONVIF / RTSP kameralar", "Camera", IntegrationRoute.Camera, Support.Full, Support.Full, Support.Partial, "ONVIF Profil S servisleri ve RTSP", "Kameranın ONVIF özelliği açık ve size ait kullanıcı bilgisi. Eklemek için Kameralar sayfasını kullanın.",
            ["Kamera keşfi, canlı görüntü ve kullanıcının başlattığı kayıt", "Hareket olayları", "Destekliyorsa kameradaki kayıtlar"], "Kameranın ayarları (ör. gizlilik maskesi) kendi arayüzünden değiştirilir.", []) { BrandHints = ["hikvision", "dahua", "reolink", "axis comm", "ipcam", "amcrest"] },
        new("tapo", "TP-Link Tapo", "PlugZap", IntegrationRoute.ViaHomeAssistant, Support.Partial, Support.Partial, Support.Partial, "Home Assistant'ın TP-Link entegrasyonu", "Home Assistant'ta “TP-Link Smart Home” entegrasyonu.",
            ["HA'ya eklenen Tapo prizleri ve ampulleri HomeGuard'da görünür", "Tapo kameralar ONVIF/RTSP ile doğrudan eklenebilir"], "TP-Link'in yayımlanmış bir yerel API'si yok; HomeGuard özel protokolü çözmeye çalışmaz.", []) { BrandHints = ["tp-link", "tapo"] },
        new("tuya", "Tuya / Smart Life", "Cloud", IntegrationRoute.ViaHomeAssistant, Support.Partial, Support.Partial, Support.Partial, "Home Assistant'ın resmî Tuya entegrasyonu", "Home Assistant'ta “Tuya” entegrasyonu ve Smart Life hesabınız.", ["HA'ya eklenen Tuya cihazları HomeGuard'da görünür"], "Resmî Tuya API'si bulut hesabı ister; HomeGuard doğrudan bağlanmaz.", []) { BrandHints = ["tuya"] },
        new("matter", "Matter", "Hexagon", IntegrationRoute.ViaHomeAssistant, Support.Partial, Support.Partial, Support.Partial, "Home Assistant Matter Server", "Home Assistant + Matter Server; Thread cihazlar için sınır yönlendirici.", ["Matter duyuruları (mDNS) ağ keşfinde tanınır", "Kontrol Home Assistant üzerinden"], "Matter cihazı eşleştirme (commissioning) HomeGuard içinde yapılmaz.", []),
        new("zigbee", "Zigbee", "Share2", IntegrationRoute.ViaHomeAssistant, Support.None, Support.Partial, Support.Partial, "Home Assistant (ZHA) veya Zigbee2MQTT → MQTT", "Zigbee USB koordinatörü ve ZHA ya da Zigbee2MQTT.", ["ZHA cihazları Home Assistant ile", "Zigbee2MQTT cihazları MQTT şablonuyla"], "Zigbee radyosuna Windows'tan doğrudan bağlanılmaz.", []),
        new("zwave", "Z-Wave", "Waves", IntegrationRoute.ViaHomeAssistant, Support.None, Support.Partial, Support.Partial, "Home Assistant Z-Wave JS", "Z-Wave USB denetleyicisi ve Z-Wave JS.", ["Z-Wave JS cihazları Home Assistant ile"], "Z-Wave radyosuna Windows'tan doğrudan bağlanılmaz.", []),
        new("bluetooth", "Bluetooth", "Bluetooth", IntegrationRoute.ViaHomeAssistant, Support.None, Support.Partial, Support.None, "Home Assistant Bluetooth", "Home Assistant'ta Bluetooth bağdaştırıcısı veya ESPHome Bluetooth köprüsü.", ["HA'nın okuduğu Bluetooth sensörleri"], "HomeGuard Bluetooth cihazlarını doğrudan taramaz.", []),
        new("discovery", "mDNS, SSDP ve UPnP", "Radar", IntegrationRoute.Discovery, Support.Full, Support.Partial, Support.None, "Standart yerel keşif protokolleri", "Ek kurulum gerekmez. Ağ taraması sırasında kullanılır.", ["Cihazların duyurduğu ad, marka, model ve servisler", "Router UPnP bilgileri"], "Yalnızca keşif ve bilgi içindir; cihaz kontrolü sağlamaz.", [])
    ];
    public static IntegrationDescriptor? Find(string type) => All.FirstOrDefault(d => d.Type == type);

    /// <summary>Ağda bulunan cihaz için kullanılabilecek entegrasyon (öneri).</summary>
    public static IntegrationDescriptor? SuggestFor(Device d)
    {
        if (d.IsSmart) return null;
        var text = $"{d.Name} {d.Vendor} {d.Model} {d.Hostname}".ToLowerInvariant();
        return All.FirstOrDefault(x => x.Route is IntegrationRoute.Direct or IntegrationRoute.Camera && x.BrandHints.Any(text.Contains)) ?? (d.Kind == DeviceKind.Camera ? Find("onvif") : null);
    }
}

/// <summary>Entegrasyonun gizli olmayan ayarları.</summary>
public sealed class IntegrationConfig(Dictionary<string, string> values)
{
    public Dictionary<string, string> Values { get; } = values;
    public static IntegrationConfig Of(IntegrationRecord r) => new(JsonSerializer.Deserialize<Dictionary<string, string>>(r.ConfigJson) ?? []);
    public string this[string key] => Values.TryGetValue(key, out var v) ? v : "";
    public int Int(string key, int fallback) => int.TryParse(this[key], out var v) ? v : fallback;
    public bool Bool(string key) => this[key].Equals("true", StringComparison.OrdinalIgnoreCase);
    /// <summary>Kullanıcının onayladığı sertifika parmak izi.</summary>
    public string? Fingerprint => this["fingerprint"] is { Length: > 0 } f ? f : null;
    public string ToJson() => JsonSerializer.Serialize(Values);
}

public static class JsonExtensions
{
    public static JsonElement? Get(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    public static JsonElement? Path(this JsonElement e, string path) { JsonElement? at = e; foreach (var p in path.Split('.')) { at = at?.Get(p); if (at is null) return null; } return at; }
    public static string? Str(this JsonElement? e) => e is not { } v ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ? v.GetRawText() : null;
    public static double? Num(this JsonElement? e) => e is not { } v ? null : v.ValueKind == JsonValueKind.Number ? v.GetDouble() : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    public static bool? Flag(this JsonElement? e) => e?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    public static IEnumerable<JsonElement> Items(this JsonElement? e) => e is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];
}
