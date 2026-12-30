using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HomeGuard.Core;

namespace HomeGuard.NetworkDiscovery;

public sealed record SsdpAnswer(IPAddress From) { public HashSet<string> Types { get; } = []; public HashSet<string> Locations { get; } = []; public string? Server { get; set; } }
public sealed record UpnpDescription(Uri Location, string DeviceType, string? FriendlyName, string? Manufacturer, string? ModelName, string? ModelNumber, string? Serial, string? PresentationUrl, IReadOnlyList<UpnpService> Services);
public sealed record UpnpService(string Type, Uri ControlUrl);

public static class Ssdp
{
    public static async Task<Dictionary<IPAddress, SsdpAnswer>> SearchAsync(IPAddress local, TimeSpan duration, CancellationToken ct, string target = "ssdp:all")
    {
        var found = new Dictionary<IPAddress, SsdpAnswer>();
        using var udp = new UdpClient(new IPEndPoint(local, 0));
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
        try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); } catch (SocketException) { }
        var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        var message = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {target}\r\n\r\n");
        await udp.SendAsync(message, group, ct); await udp.SendAsync(message, group, ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(duration);
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(stop.Token); } catch (OperationCanceledException) { break; } catch (SocketException) { continue; }
            var from = r.RemoteEndPoint.Address;
            if (!found.TryGetValue(from, out var a)) found[from] = a = new(from);
            foreach (var line in Encoding.UTF8.GetString(r.Buffer).Split("\r\n"))
            {
                var i = line.IndexOf(':'); if (i <= 0) continue;
                var value = line[(i + 1)..].Trim();
                switch (line[..i].Trim().ToUpperInvariant())
                {
                    case "ST" or "NT": a.Types.Add(value); break;
                    case "SERVER": a.Server ??= value; break;
                    case "LOCATION" when Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == "http" && u.Host == from.ToString(): a.Locations.Add(value); break; // an answer may only describe itself
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        return found;
    }

    public static async Task<UpnpDescription?> DescribeAsync(HttpClient http, string location, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(3000);
            using var response = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 512_000) return null;
            var xml = await response.Content.ReadAsStringAsync(limit.Token);
            return xml.Length > 512_000 ? null : ParseDescription(xml, new Uri(location));
        }
        catch (Exception e) when (e is HttpRequestException or XmlException or UriFormatException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { return null; }
    }

    public static UpnpDescription? ParseDescription(string xml, Uri location)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root;
        var device = root?.Elements().FirstOrDefault(e => e.Name.LocalName == "device");
        if (device is null) return null;
        string? V(string name) => device.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } s ? s : null;
        var baseText = root!.Elements().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        var baseUri = Uri.TryCreate(baseText, UriKind.Absolute, out var b) && b.Host == location.Host ? b : location;
        var services = root.Descendants().Where(e => e.Name.LocalName == "service").Select(e => (Type: e.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value.Trim(), Url: e.Elements().FirstOrDefault(x => x.Name.LocalName == "controlURL")?.Value.Trim()))
            .Where(s => s.Type is not null && s.Url is not null && Uri.TryCreate(baseUri, s.Url, out var u) && u.Host == location.Host).Select(s => new UpnpService(s.Type!, new Uri(baseUri, s.Url))).ToList();
        return new(location, V("deviceType") ?? "", V("friendlyName"), V("manufacturer"), V("modelName"), V("modelNumber"), V("serialNumber"), V("presentationURL"), services);
    }
}
