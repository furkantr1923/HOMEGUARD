using System.Net;
using HomeGuard.DeviceRegistry;
using Microsoft.Data.Sqlite;

namespace HomeGuard.Tests;

public sealed class HomeAndDeviceTests
{
    [Fact(DisplayName = "03-05 Ev, kat ve oda oluşturma; silince alt kayıtlar da gider")]
    public async Task Homes()
    {
        await using var k = new Kit(); var h = k.Host.CreateHome("Yazlık Ğüşiöç", [("Üst kat", 1, ["Yatak odası"]), ("Zemin", 0, ["Salon", "Mutfak"])]); k.Host.CreateHome("İkinci ev");
        Assert.Equal(2, k.Host.Store.Homes().Count); Assert.Equal(["Üst kat", "Zemin"], k.Host.Store.Floors(h.Id).Select(f => f.Name)); Assert.Equal(3, k.Host.Store.Rooms(h.Id).Count); Assert.Equal("Sofa", k.Host.Store.Rooms(h.Id).First(r => r.Name == "Salon").Icon);
        k.Host.Store.DeleteHome(h.Id); Assert.Empty(k.Host.Store.Rooms(h.Id)); Assert.Null(k.Host.Database.CheckIntegrity()); Assert.Throws<SqliteException>(() => k.Host.Store.Save(new Home { Name = "  " }));
    }

    [Fact(DisplayName = "06-08 Cihaz ekleme, düzenleme, odaya taşıma, gruplama, silme")]
    public async Task DeviceEdit()
    {
        await using var k = new Kit(); var h = k.Home(); var room = k.Host.Store.Rooms(h.Id)[0]; var r = k.Host.Registry; var d = new Device { HomeId = h.Id, Name = "Yazıcı", Mac = "A4:C1:38:00:00:01" }; r.Save(d); d.CustomName = "Çalışma yazıcısı"; d.Favorite = true; d.Tags = "ofis, önemli"; r.Save(d); r.MoveToRoom(d.Id, room.Id);
        await k.RestartAsync(); d = k.Host.Registry.Find(d.Id)!; Assert.Equal(("Çalışma yazıcısı", true, room.Id), (d.DisplayName, d.Favorite, d.RoomId)); Assert.Equal(["ofis", "önemli"], d.TagList);
        k.Host.Store.Save(new DeviceGroup { HomeId = h.Id, Name = "Ofis" }, [d.Id, d.Id]); Assert.Single(k.Host.Store.GroupMembers()); Assert.Throws<InvalidOperationException>(() => k.Host.Registry.Save(new Device { HomeId = h.Id, Name = "Kopya", Mac = "A4:C1:38:00:00:01" }));
        k.Host.Registry.Delete(d.Id); Assert.Empty(k.Host.Registry.All); Assert.Empty(k.Host.Store.GroupMembers());
    }

    [Fact(DisplayName = "Kimlik: MAC'li cihaz IP değişince aynı kalır, geçmişe yazılır")]
    public async Task IpChange()
    {
        await using var k = new Kit(); var h = k.Home(); var r = k.Host.Registry; r.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:01", "telefon")]); var s = r.Apply(h.Id, [k.Seen("192.168.50.77", "A4:C1:38:00:00:01", "telefon")]);
        Assert.Equal(0, s.Added); var d = Assert.Single(r.All); Assert.Equal("192.168.50.77", d.Ip); Assert.Contains(k.Host.Store.History(d.Id), x => x is { Kind: "IP değişti", OldValue: "192.168.50.10", NewValue: "192.168.50.77" });
    }

    [Fact(DisplayName = "Kimlik: yalnızca IP ile görülen cihaz kesin sayılmaz; MAC gelince aynı kayıt tamamlanır")]
    public async Task Provisional()
    {
        await using var k = new Kit(); var h = k.Home(); var r = k.Host.Registry; r.Apply(h.Id, [k.Seen("192.168.50.10")]); var d = Assert.Single(r.All); Assert.False(d.IdentityIsCertain); r.Apply(h.Id, [k.Seen("192.168.50.10")]); Assert.Single(r.All);
        r.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:01")]); d = Assert.Single(r.All); Assert.True(d.IdentityIsCertain);
        r.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:02")]); Assert.Equal(2, r.All.Count); Assert.Null(r.Find(d.Id)!.Ip); // same address, different MAC = different device
    }

    [Fact(DisplayName = "Kimlik: kayıt birleştirme iki farklı MAC'i reddeder")]
    public async Task Merge()
    {
        await using var k = new Kit(); var h = k.Home(); var r = k.Host.Registry; r.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:01"), k.Seen("192.168.50.11", "A4:C1:38:00:00:02"), k.Seen("192.168.50.12")]); var a = r.All;
        Assert.Throws<InvalidOperationException>(() => r.MergeInto(a[0].Id, a[1].Id)); a[2].Notes = "not"; r.MergeInto(a[2].Id, a[0].Id); Assert.Equal(2, r.All.Count); Assert.Equal("not", r.Find(a[0].Id)!.Notes);
    }

    [Fact(DisplayName = "20 Yeni cihaz bildirimi: ilk taramada tek özet, sonra her yeni cihaz için bir kez")]
    public async Task NewDevice()
    {
        await using var k = new Kit(); k.Home(); var a = k.Adapters.Current!; k.Scanner.Hosts.AddRange([k.Seen("192.168.50.10", "A4:C1:38:00:00:01"), k.Seen("192.168.50.11", "A4:C1:38:00:00:02")]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Host.ScanAsync(a, a.Subnet, null, default)); k.Host.Approve(a, a.Subnet); await k.Host.ScanAsync(a, a.Subnet, null, default); Assert.Equal("İlk tarama tamamlandı", Assert.Single(k.Host.Store.Notifications()).Title);
        k.Scanner.Hosts.Add(k.Seen("192.168.50.12", "A4:C1:38:00:00:03", "yeni-telefon")); var (scan, m) = await k.Host.ScanAsync(a, a.Subnet, null, default); Assert.Equal((3, 1), (scan.DevicesFound, m.Added)); Assert.Contains(k.Host.Store.Notifications(), n => n.Title.Contains("yeni-telefon")); await k.Host.ScanAsync(a, a.Subnet, null, default); Assert.Equal(2, k.Host.Store.Notifications().Count);
    }

    [Fact(DisplayName = "21 Çevrimdışı cihaz bildirimi süre dolunca bir kez gelir, dönünce sıfırlanır")]
    public async Task Offline()
    {
        await using var k = new Kit(); var h = k.Home(); var r = k.Host.Registry; r.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:01", "nas")], false); var id = r.All[0].Id; r.ReportPresence(id, false); Assert.Empty(r.CheckMissing(TimeSpan.FromHours(1))); k.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Single(r.CheckMissing(TimeSpan.FromHours(1))); Assert.Empty(r.CheckMissing(TimeSpan.FromHours(1))); Assert.Single(k.Host.Store.Notifications(), n => n.Kind == NotificationKind.DeviceOffline); r.ReportPresence(id, true); Assert.Equal(DeviceStatus.Online, r.Find(id)!.Status); Assert.False(r.Find(id)!.OfflineNotified);
    }

    [Fact(DisplayName = "48 Büyük cihaz listesi: 1500 cihaz")]
    public async Task Large()
    {
        await using var k = new Kit(); var h = k.Home(); var list = Enumerable.Range(0, 1500).Select(i => new HostObservation(IPAddress.Parse($"10.0.{i / 250}.{i % 250 + 1}")) { Mac = $"A4:C1:38:00:{i / 256:X2}:{i % 256:X2}", Hostname = $"cihaz-{i}" }).ToList(); var sw = System.Diagnostics.Stopwatch.StartNew(); k.Host.Registry.Apply(h.Id, list, false); k.Host.Registry.Apply(h.Id, list, false);
        Assert.Equal(1500, k.Host.Registry.InHome(h.Id).Count); Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), sw.Elapsed.ToString());
    }

    [Fact(DisplayName = "Demo evi gerçek veriden ayrıdır; kaldırınca iz bırakmaz")]
    public async Task Demo()
    {
        await using var k = new Kit(realClock: true); var real = k.Home(); var demo = await k.Host.Demo.CreateAsync(); Assert.All(k.Host.Registry.InHome(demo.Id), d => Assert.True(d.IsDemo)); Assert.Empty(k.Host.Registry.InHome(real.Id)); var a = k.Adapters.Current!; k.Host.Approve(a, a.Subnet); await Assert.ThrowsAsync<InvalidOperationException>(() => k.Host.ScanAsync(a, a.Subnet, null, default));
        var light = k.Host.Registry.All.First(d => d.ExternalId == "mutfak-tezgah"); var r = await k.Host.SmartHome.SendAsync(light.Id, new(CommandKind.TurnOn), "test"); Assert.True(r.Ok, r.Message); Assert.DoesNotContain(k.Host.Reports.Build(HomeGuard.Reporting.ReportKind.DeviceInventory, demo.Id, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow).Tables, t => t.Rows.Count > 0);
        await k.Host.Demo.RemoveAsync(); Assert.Empty(k.Host.Registry.All); Assert.Equal(real.Id, k.Host.ActiveHome!.Id); Assert.Null(k.Host.Database.CheckIntegrity());
    }

    [Fact(DisplayName = "Destek düzeyi: keşfedildi / izlenebiliyor / kontrol / kesildi / yapılandırılmamış ayrıdır")]
    public void SupportLevels()
    {
        Device D(bool smart, Capability c = 0, DeviceStatus s = DeviceStatus.Online) => new() { IntegrationId = smart ? 1 : null, Capabilities = c, Status = s, Ip = "192.168.1.2" };
        Assert.Equal(SupportLevel.Monitorable, DeviceRegistryService.SupportOf(D(false), null, false)); Assert.Equal(SupportLevel.NotConfigured, DeviceRegistryService.SupportOf(D(false), null, true)); Assert.Equal(SupportLevel.Controllable, DeviceRegistryService.SupportOf(D(true, Capability.OnOff), LinkState.Connected, false)); Assert.Equal(SupportLevel.Monitorable, DeviceRegistryService.SupportOf(D(true, Capability.ReadValue), LinkState.Connected, false)); Assert.Equal(SupportLevel.Disconnected, DeviceRegistryService.SupportOf(D(true, Capability.OnOff), LinkState.Disconnected, false));
        var none = D(false); none.Monitor = false; Assert.Equal(SupportLevel.Discovered, DeviceRegistryService.SupportOf(none, null, false));
    }
}
