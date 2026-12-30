using System.Collections.Concurrent;
using HomeGuard.Core;

namespace HomeGuard.SmartHome;

/// <summary>Demo evindeki sanal cihazlar. Hiçbir ağ trafiği üretmez; bütün kayıtları DEMO olarak işaretlidir.</summary>
public sealed class DemoIntegration(IntegrationRecord record) : SmartIntegrationBase(record)
{
    private readonly ConcurrentDictionary<string, RemoteEntity> _items = new(Seed().ToDictionary(e => e.ExternalId)); private CancellationTokenSource? _stop; private readonly Random _random = new(7);
    public override bool PushesState => true;
    private static IEnumerable<RemoteEntity> Seed()
    {
        const Capability light = Capability.OnOff | Capability.Brightness, color = light | Capability.Color | Capability.ColorTemperature;
        RemoteEntity E(string id, string name, DeviceKind k, Capability c, string area, EntityState s) => new(id, name, k, c, s) { Area = area, Model = "Demo", Vendor = "HomeGuard Demo" };
        yield return E("salon-tavan", "Salon tavan ışığı", DeviceKind.Light, color, "Salon", new() { On = true, Brightness = 72, ColorTemperature = 2900 });
        yield return E("salon-lambader", "Lambader", DeviceKind.Light, color, "Salon", new() { On = true, Brightness = 38, Color = "#FFB36B" });
        yield return E("salon-tv-priz", "TV prizi", DeviceKind.Plug, Capability.OnOff | Capability.Energy, "Salon", new() { On = true, PowerWatts = 84, EnergyKwh = 12.4 });
        yield return E("mutfak-tezgah", "Tezgâh ışığı", DeviceKind.Light, light, "Mutfak", new() { On = false, Brightness = 0 });
        yield return E("mutfak-kahve", "Kahve makinesi prizi", DeviceKind.Plug, Capability.OnOff | Capability.Energy, "Mutfak", new() { On = false, PowerWatts = 0, EnergyKwh = 3.1 });
        yield return E("koridor-isik", "Koridor ışığı", DeviceKind.Light, light, "Koridor", new() { On = false, Brightness = 0 });
        yield return E("koridor-hareket", "Koridor hareket sensörü", DeviceKind.BinarySensor, Capability.ReadBinary, "Koridor", new() { On = false, Battery = 88 });
        yield return E("kapi-sensoru", "Giriş kapısı sensörü", DeviceKind.BinarySensor, Capability.ReadBinary, "Koridor", new() { On = false, Battery = 64 });
        yield return E("yatak-isik", "Başucu lambası", DeviceKind.Light, color, "Yatak odası", new() { On = true, Brightness = 20, Color = "#FF9A5C" });
        yield return E("yatak-perde", "Perde", DeviceKind.Cover, Capability.OpenClose | Capability.Position, "Yatak odası", new() { Position = 40, On = true });
        yield return E("yatak-isi", "Yatak odası sıcaklığı", DeviceKind.Sensor, Capability.ReadValue, "Yatak odası", new() { Value = 21.4, CurrentTemperature = 21.4, Unit = "°C", Battery = 91 });
        yield return E("salon-isi", "Salon sıcaklığı", DeviceKind.Sensor, Capability.ReadValue, "Salon", new() { Value = 22.8, CurrentTemperature = 22.8, Unit = "°C" });
        yield return E("salon-nem", "Salon nemi", DeviceKind.Sensor, Capability.ReadValue, "Salon", new() { Value = 46, Humidity = 46, Unit = "%" });
        yield return E("kombi", "Termostat", DeviceKind.Climate, Capability.TargetTemperature | Capability.Mode | Capability.ReadValue, "Salon", new() { On = true, Mode = "heat", TargetTemperature = 22, CurrentTemperature = 21.8, Unit = "°C" });
        yield return E("calisma-fan", "Masa fanı", DeviceKind.Fan, Capability.OnOff | Capability.FanSpeed, "Çalışma odası", new() { On = false, FanSpeed = 0 });
        yield return E("calisma-isik", "Masa lambası", DeviceKind.Light, light, "Çalışma odası", new() { On = true, Brightness = 85 });
    }
    protected override Task OpenAsync(CancellationToken ct)
    {
        _stop?.Cancel(); _stop = new(); var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(8000, stop); } catch (OperationCanceledException) { break; }
                foreach (var id in new[] { "salon-isi", "yatak-isi", "salon-nem", "salon-tv-priz" })
                {
                    var s = _items[id].State; var step = Math.Round(_random.NextDouble() * .4 - .2, 1);
                    Set(id, id == "salon-tv-priz" ? s with { PowerWatts = s.On == true ? Math.Round(84 + step * 20) : 0 } : s with { Value = Math.Round((s.Value ?? 0) + step, 1), CurrentTemperature = s.CurrentTemperature is null ? null : Math.Round((s.Value ?? 0) + step, 1), Humidity = s.Humidity is null ? null : Math.Round((s.Value ?? 0) + step, 1) });
                }
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }
    private void Set(string id, EntityState s) { s = s with { At = DateTime.UtcNow }; _items[id] = _items[id] with { State = s }; Push(id, s); }
    public override Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RemoteEntity>>([.. _items.Values.OrderBy(i => i.Name)]);
    public override async Task SendAsync(string id, DeviceCommand c, CancellationToken ct)
    {
        await Task.Delay(180, ct); var s = _items[id].State; var n = c.Number ?? 0;
        Set(id, c.Kind switch
        {
            CommandKind.TurnOn => s with { On = true, Brightness = s.Brightness is null ? null : s.Brightness > 0 ? s.Brightness : 60, FanSpeed = s.FanSpeed is null ? null : 50, PowerWatts = s.PowerWatts is null ? null : 45 }, CommandKind.TurnOff => s with { On = false, PowerWatts = s.PowerWatts is null ? null : 0 }, CommandKind.SetBrightness => s with { On = n > 0, Brightness = n }, CommandKind.SetColor => s with { On = true, Color = c.Text, ColorTemperature = null },
            CommandKind.SetColorTemperature => s with { On = true, ColorTemperature = n, Color = null }, CommandKind.SetTemperature => s with { TargetTemperature = n }, CommandKind.SetMode => s with { Mode = c.Text, On = c.Text != "off" }, CommandKind.Open => s with { Position = 100, On = true }, CommandKind.Close => s with { Position = 0, On = false }, CommandKind.SetPosition => s with { Position = n, On = n > 0 },
            CommandKind.SetFanSpeed => s with { FanSpeed = n, On = n > 0 }, _ => s
        });
    }
    /// <summary>Demo hareket sensörünü tetikler (otomasyonları denemek için).</summary>
    public async Task SimulateMotionAsync() { Set("koridor-hareket", _items["koridor-hareket"].State with { On = true }); await Task.Delay(4000); Set("koridor-hareket", _items["koridor-hareket"].State with { On = false }); }
    public override ValueTask DisposeAsync() { _stop?.Cancel(); return base.DisposeAsync(); }
}
