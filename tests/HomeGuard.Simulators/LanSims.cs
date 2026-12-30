using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HomeGuard.Simulators;

/// <summary>SİMÜLATÖR: SSDP, mDNS ve WS-Discovery sorularını yanıtlayan sanal ağ cihazı.</summary>
public sealed class DiscoverySim(IPAddress ip) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private UdpClient Join(string group, int port) { var u = new UdpClient(AddressFamily.InterNetwork); u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); u.Client.Bind(new IPEndPoint(IPAddress.Any, port)); u.JoinMulticastGroup(IPAddress.Parse(group), ip); return u; }
    private void Serve(UdpClient u, Func<byte[], byte[]?> answer) => _ = Task.Run(async () => { using var reply = new UdpClient(new IPEndPoint(ip, 0)); while (!_stop.IsCancellationRequested) try { var r = await u.ReceiveAsync(_stop.Token); if (answer(r.Buffer) is { } a) await reply.SendAsync(a, r.RemoteEndPoint); } catch (OperationCanceledException) { u.Dispose(); return; } catch (SocketException) { } });

    public void Ssdp(string location, string type) => Serve(Join("239.255.255.250", 1900), q => { var t = Encoding.ASCII.GetString(q); return t.StartsWith("M-SEARCH") && (t.Contains("ssdp:all") || t.Contains(type)) ? Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nEXT:\r\nLOCATION: {location}\r\nSERVER: Sim/1.0 UPnP/1.1\r\nST: {type}\r\nUSN: uuid:sim::{type}\r\n\r\n") : null; });
    public void Onvif(string url, string name) => Serve(Join("239.255.255.250", 3702), q => Encoding.UTF8.GetString(q).Contains("Probe") ? Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\"><e:Body><ProbeMatches><ProbeMatch><Scopes>onvif://www.onvif.org/name/{Uri.EscapeDataString(name)} onvif://www.onvif.org/hardware/SC-200</Scopes><XAddrs>{url}</XAddrs></ProbeMatch></ProbeMatches></e:Body></e:Envelope>") : null);
    public void Mdns(string service, string instance, string host, int port, params string[] txt) => Serve(Join("224.0.0.251", 5353), q => Encoding.ASCII.GetString(q).Contains(service.Split('.')[0]) ? Answer(service, instance, host, port, txt) : null);

    private byte[] Answer(string service, string instance, string host, int port, string[] txt)
    {
        var m = new MemoryStream(); void U16(int v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); } byte[] Name(string n, bool raw = false) { var s = new MemoryStream(); foreach (var l in raw ? [n] : n.Split('.')) { var b = Encoding.UTF8.GetBytes(l); s.WriteByte((byte)b.Length); s.Write(b); } if (!raw) s.WriteByte(0); return s.ToArray(); }
        byte[] full = [.. Name(instance, true), .. Name($"{service}.local")]; void Record(byte[] name, int type, byte[] data) { m.Write(name); U16(type); U16(1); U16(0); U16(120); U16(data.Length); m.Write(data); }
        U16(0); U16(0x8400); U16(0); U16(4); U16(0); U16(0); Record(Name($"{service}.local"), 12, full); Record(full, 33, [0, 0, 0, 0, (byte)(port >> 8), (byte)port, .. Name($"{host}.local")]); Record(full, 16, [.. txt.SelectMany(t => { var b = Encoding.UTF8.GetBytes(t); return new[] { (byte)b.Length }.Concat(b); })]); Record(Name($"{host}.local"), 1, ip.GetAddressBytes()); return m.ToArray();
    }
    public void Dispose() => _stop.Cancel();
}

/// <summary>SİMÜLATÖR: UPnP açıklama dosyası sunan cihaz; istenirse IGD (router) port yönlendirmelerini de yanıtlar.</summary>
public sealed class UpnpSim(string deviceType, string friendly, string maker, string model, string? externalIp = null) : SimServer
{
    public string Type => $"urn:schemas-upnp-org:device:{deviceType}:1";
    protected override void Map(WebApplication app)
    {
        app.MapGet("/", () => "HomeGuard simulator"); app.MapGet("/desc.xml", () => Results.Text($"""<?xml version="1.0"?><root xmlns="urn:schemas-upnp-org:device-1-0"><device><deviceType>{Type}</deviceType><friendlyName>{friendly}</friendlyName><manufacturer>{maker}</manufacturer><modelName>{model}</modelName>{(externalIp is null ? "" : "<serviceList><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/ctl</controlURL></service></serviceList>")}</device></root>""", "text/xml"));
        app.MapPost("/ctl", async (HttpRequest r) =>
        {
            var body = await new StreamReader(r.Body).ReadToEndAsync(); IResult Ok(string x) => Results.Text($"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><u:R xmlns:u=\"x\">{x}</u:R></s:Body></s:Envelope>", "text/xml"); if (body.Contains("GetExternalIPAddress")) return Ok($"<NewExternalIPAddress>{externalIp}</NewExternalIPAddress>");
            return body.Contains("<NewPortMappingIndex>0<") ? Ok("<NewExternalPort>3074</NewExternalPort><NewProtocol>UDP</NewProtocol><NewInternalPort>3074</NewInternalPort><NewInternalClient>192.168.50.30</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>Konsol</NewPortMappingDescription>") : Results.StatusCode(500);
        });
    }
}
