using System.Net;
using System.Net.Sockets;
using HomeGuard.Simulators;

// Sanal ev ağı: her rol ayrı bir ağ ad alanında (samples/sanal-ag.sh) kendi IP ve MAC adresiyle çalışır.
// Kullanım: HomeGuard.Simulators <rol> <ip>
if (args.Length < 2) { Console.WriteLine("Kullanım: HomeGuard.Simulators <router|tv|yazici|hue|shelly|esphome|homeassistant|kamera|nas|sessiz> <ip>"); return 1; }
var ip = args[1]; var address = IPAddress.Parse(ip); using var lan = new DiscoverySim(address); var servers = new List<SimServer>();
async Task<T> Run<T>(T s, int port, bool https = false) where T : SimServer { await s.StartAsync(ip, port, https); servers.Add(s); return s; }
void Listen(int port) { var l = new TcpListener(address, port); l.Start(); _ = Task.Run(async () => { while (true) using (await l.AcceptTcpClientAsync()) { } }); }
switch (args[0])
{
    case "router": { var s = await Run(new UpnpSim("InternetGatewayDevice", "Sim Router", "SimNet", "AX-3000", "203.0.113.7"), 5080); await Run(new OpenWrtSim(), 80); lan.Ssdp($"{s.Url}/desc.xml", s.Type); Listen(53); break; }
    case "tv": { var s = await Run(new UpnpSim("MediaRenderer", "Salon TV", "SimVision", "SmartTV 55"), 8080); lan.Ssdp($"{s.Url}/desc.xml", s.Type); lan.Mdns("_googlecast._tcp", "Salon-TV-1", "salon-tv", 8009, "fn=Salon TV", "md=SmartTV 55"); break; }
    case "yazici": Listen(9100); Listen(631); lan.Mdns("_ipp._tcp", "Lazer Yazıcı", "yazici", 631, "ty=SimPrint LaserJet 200"); break;
    case "hue": await Run(new HueSim { ButtonPressed = true }, 443, true); lan.Mdns("_hue._tcp", "Hue Bridge - 0A1B2C", "hue-bridge", 443, "modelid=BSB002"); break;
    case "shelly": await Run(new ShellySim(), 80); lan.Mdns("_shelly._tcp", "shellyplus1pm-a8032ab12345", "shellyplus1pm-a8032ab12345", 80, "gen=2", "app=Plus1PM"); break;
    case "esphome": await Run(new EspHomeSim(), 80); lan.Mdns("_esphomelib._tcp", "balkon-dugumu", "balkon-dugumu", 6053, "board=esp32dev"); break;
    case "homeassistant": await Run(new HomeAssistantSim(), 8123); lan.Mdns("_home-assistant._tcp", "Ev", "homeassistant", 8123, "version=2026.12.1"); Listen(1883); break;
    case "kamera": { var c = new CameraSim { ExternalStream = args.ElementAtOrDefault(2) }; await Run(c, 80); if (args.Length < 3) Listen(554); lan.Onvif(c.OnvifUrl, "Bahçe Kamerası"); break; }
    case "nas": Listen(445); Listen(5000); Listen(21); break;
    case "sessiz": break;
    default: return 1;
}
Console.WriteLine($"SİMÜLATÖR {args[0]} {ip} hazır"); await Task.Delay(-1); return 0;
