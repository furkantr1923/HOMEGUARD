using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HomeGuard.Core;

namespace HomeGuard.Onvif;

public sealed record DiscoveredCamera(string Address, string ServiceUrl, string? Name, string? Hardware);
public sealed record OnvifProfile(string Token, string Name, string? Encoding, int Width, int Height, bool HasAudio);
public sealed record CameraFeatures(bool Events, bool Recording, bool Replay, bool Media2, bool PrivacyMask, bool Ptz);
public sealed record OnvifInfo(string Manufacturer, string Model, string Firmware, string Serial, IReadOnlyList<OnvifProfile> Profiles, CameraFeatures Features);
public sealed record CameraSideRecording(string Token, string Source, DateTime? From, DateTime? To);

/// <summary>WS-Discovery ile ONVIF kameraları bulur.</summary>
public static class OnvifDiscovery
{
    public static async Task<IReadOnlyList<DiscoveredCamera>> FindAsync(IPAddress local, TimeSpan duration, CancellationToken ct)
    {
        using var udp = new UdpClient(new IPEndPoint(local, 0)); udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
        try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); } catch (SocketException) { }
        var probe = Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="UTF-8"?><e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl"><e:Header><w:MessageID>uuid:{Guid.NewGuid()}</w:MessageID><w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To><w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header><e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>
            """);
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702); await udp.SendAsync(probe, target, ct); await udp.SendAsync(probe, target, ct);
        var found = new Dictionary<string, DiscoveredCamera>(); using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(duration);
        while (true)
        {
            UdpReceiveResult r; try { r = await udp.ReceiveAsync(stop.Token); } catch (OperationCanceledException) { break; } catch (SocketException) { continue; }
            if (Parse(Encoding.UTF8.GetString(r.Buffer), r.RemoteEndPoint.Address) is { } c) found[c.Address] = c;
        }
        ct.ThrowIfCancellationRequested();
        return [.. found.Values.OrderBy(c => c.Address)];
    }
    public static DiscoveredCamera? Parse(string xml, IPAddress from)
    {
        try
        {
            var doc = Soap.Load(xml); var ip = from.ToString();
            var url = doc.Descendants().Where(e => e.Name.LocalName == "XAddrs").SelectMany(e => e.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).FirstOrDefault(u => Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Host == ip);
            if (url is null) return null;
            string? Scope(string key) => doc.Descendants().Where(e => e.Name.LocalName == "Scopes").SelectMany(e => e.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(s => s.Contains($"/{key}/", StringComparison.OrdinalIgnoreCase)).Select(s => Uri.UnescapeDataString(s[(s.LastIndexOf('/') + 1)..])).FirstOrDefault();
            return new(ip, url, Scope("name"), Scope("hardware"));
        }
        catch (XmlException) { return null; }
    }
}

internal static class Soap
{
    public static XDocument Load(string xml) { using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }); return XDocument.Load(r); }
    public static XElement? First(this XContainer x, string name) => x.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
    public static string? Text(this XContainer x, string name) => x.First(name)?.Value.Trim() is { Length: > 0 } v ? v : null;
}

/// <summary>ONVIF SOAP istemcisi (Profil S; varsa Profil G kayıtları). Parola WS-Security özetiyle gönderilir, düz metin gitmez.</summary>
public sealed class OnvifClient(string deviceUrl, string? username, string? password) : IDisposable
{
    private readonly HttpClient _http = Net.Http(null, timeout: TimeSpan.FromSeconds(8)); private TimeSpan _clockOffset; private readonly Dictionary<string, string> _services = [];
    private const string Device = "http://www.onvif.org/ver10/device/wsdl", Media = "http://www.onvif.org/ver10/media/wsdl", Media2 = "http://www.onvif.org/ver20/media/wsdl", Events = "http://www.onvif.org/ver10/events/wsdl", Search = "http://www.onvif.org/ver10/search/wsdl", Replay = "http://www.onvif.org/ver10/replay/wsdl", Recording = "http://www.onvif.org/ver10/recording/wsdl", Ptz = "http://www.onvif.org/ver20/ptz/wsdl";

    private async Task<XDocument> CallAsync(string url, string body, string action, CancellationToken ct, bool authenticate = true, string header = "")
    {
        var security = "";
        if (authenticate && !string.IsNullOrEmpty(username))
        {
            var nonce = RandomNumberGenerator.GetBytes(16); var created = (DateTime.UtcNow + _clockOffset).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            var digest = Convert.ToBase64String(SHA1.HashData([.. nonce, .. Encoding.UTF8.GetBytes(created), .. Encoding.UTF8.GetBytes(password ?? "")])); // SHA-1 is mandated by the WS-UsernameToken profile
            security = $"""<Security s:mustUnderstand="1" xmlns="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"><UsernameToken><Username>{SecurityElement.Escape(username)}</Username><Password Type="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest">{digest}</Password><Nonce EncodingType="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary">{Convert.ToBase64String(nonce)}</Nonce><Created xmlns="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">{created}</Created></UsernameToken></Security>""";
        }
        var envelope = $"""<?xml version="1.0" encoding="UTF-8"?><s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing"><s:Header>{security}{header}</s:Header><s:Body>{body}</s:Body></s:Envelope>""";
        try
        {
            using var content = new StringContent(envelope, Encoding.UTF8); content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse($"application/soap+xml; charset=utf-8; action=\"{action}\"");
            using var r = await _http.PostAsync(url, content, ct); var text = await r.Content.ReadAsStringAsync(ct);
            if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new IntegrationException(L.T("Kamera kullanıcı adını veya parolayı kabul etmedi."), LinkState.AuthenticationFailed);
            if (r.StatusCode == HttpStatusCode.NotFound || !text.TrimStart().StartsWith('<')) throw new IntegrationException(L.T("Bu adreste ONVIF servisi yok. Kamerada ONVIF'in açık olduğunu kontrol edin."));
            var doc = Soap.Load(text);
            if (doc.First("Fault") is { } fault)
            {
                var all = fault.ToString(); var reason = fault.Text("Text") ?? fault.Text("faultstring") ?? "?";
                throw all.Contains("NotAuthorized") || all.Contains("FailedAuthentication") ? new IntegrationException(L.T("Kamera kullanıcı adını veya parolayı kabul etmedi."), LinkState.AuthenticationFailed) : new IntegrationException(L.T("Kamera isteği reddetti: {0}", reason), LinkState.Connected);
            }
            await r.EnsureOkAsync(ct); return doc;
        }
        catch (XmlException e) { throw new IntegrationException(L.T("Bu adreste ONVIF servisi yok. Kamerada ONVIF'in açık olduğunu kontrol edin."), LinkState.Disconnected, e); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    /// <summary>Kamera farklı bir ana bilgisayara yönlendiremez: servis adresleri kameranın kendi adresinde kalmalı.</summary>
    private string SameHost(string url) { var d = new Uri(deviceUrl); return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host == d.Host ? url : new UriBuilder(u) { Host = d.Host }.Uri.ToString() : deviceUrl; }

    public async Task<OnvifInfo> ConnectAsync(CancellationToken ct)
    {
        try
        {
            var time = await CallAsync(deviceUrl, $"<GetSystemDateAndTime xmlns=\"{Device}\"/>", Device + "/GetSystemDateAndTime", ct, authenticate: false);
            if (time.First("UTCDateTime") is { } utc) { int N(string n) => int.Parse(utc.Text(n) ?? "0", CultureInfo.InvariantCulture); _clockOffset = new DateTime(N("Year"), N("Month"), N("Day"), N("Hour"), N("Minute"), Math.Min(59, N("Second")), DateTimeKind.Utc) - DateTime.UtcNow; }
        }
        catch (Exception e) when (e is IntegrationException { State: LinkState.Connected } or FormatException or ArgumentOutOfRangeException) { } // optional: only corrects the login timestamp
        var info = await CallAsync(deviceUrl, $"<GetDeviceInformation xmlns=\"{Device}\"/>", Device + "/GetDeviceInformation", ct);
        var mask = false;
        try
        {
            var s = await CallAsync(deviceUrl, $"<GetServices xmlns=\"{Device}\"><IncludeCapability>true</IncludeCapability></GetServices>", Device + "/GetServices", ct);
            foreach (var x in s.Descendants().Where(e => e.Name.LocalName == "Service")) if (x.Text("Namespace") is { } ns && x.Text("XAddr") is { } a) _services[ns] = SameHost(a);
            mask = s.Descendants().Any(e => e.Attributes().Any(a => a.Name.LocalName == "Mask" && a.Value == "true"));
        }
        catch (IntegrationException e) when (e.State == LinkState.Connected)
        {
            var c = await CallAsync(deviceUrl, $"<GetCapabilities xmlns=\"{Device}\"><Category>All</Category></GetCapabilities>", Device + "/GetCapabilities", ct);
            foreach (var (name, ns) in new[] { ("Media", Media), ("Events", Events), ("PTZ", Ptz) }) if (c.First(name)?.Text("XAddr") is { } a) _services[ns] = SameHost(a);
        }
        var profiles = new List<OnvifProfile>();
        if (_services.TryGetValue(Media, out var media))
            foreach (var p in (await CallAsync(media, $"<GetProfiles xmlns=\"{Media}\"/>", Media + "/GetProfiles", ct)).Descendants().Where(e => e.Name.LocalName == "Profiles"))
            {
                var v = p.Elements().FirstOrDefault(e => e.Name.LocalName == "VideoEncoderConfiguration"); int N(string n) => int.TryParse(v?.First("Resolution")?.Text(n), out var i) ? i : 0;
                profiles.Add(new(p.Attributes().FirstOrDefault(a => a.Name.LocalName == "token")?.Value ?? "", p.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value ?? "", v?.Text("Encoding"), N("Width"), N("Height"), p.Elements().Any(e => e.Name.LocalName == "AudioEncoderConfiguration")));
            }
        return new(info.Text("Manufacturer") ?? "?", info.Text("Model") ?? "?", info.Text("FirmwareVersion") ?? "?", info.Text("SerialNumber") ?? "", profiles, new(_services.ContainsKey(Events), _services.ContainsKey(Recording), _services.ContainsKey(Replay) && _services.ContainsKey(Search), _services.ContainsKey(Media2), mask, _services.ContainsKey(Ptz)));
    }

    public async Task<string> StreamUriAsync(string profile, CancellationToken ct)
    {
        var d = await CallAsync(_services.GetValueOrDefault(Media, deviceUrl), $"""<GetStreamUri xmlns="{Media}"><StreamSetup><Stream xmlns="http://www.onvif.org/ver10/schema">RTP-Unicast</Stream><Transport xmlns="http://www.onvif.org/ver10/schema"><Protocol>RTSP</Protocol></Transport></StreamSetup><ProfileToken>{SecurityElement.Escape(profile)}</ProfileToken></GetStreamUri>""", Media + "/GetStreamUri", ct);
        return SameHost(d.Text("Uri") ?? throw new IntegrationException(L.T("Kamera görüntü adresini bildirmedi."), LinkState.Connected));
    }
    public async Task<string?> SnapshotUriAsync(string profile, CancellationToken ct) => (await CallAsync(_services.GetValueOrDefault(Media, deviceUrl), $"<GetSnapshotUri xmlns=\"{Media}\"><ProfileToken>{SecurityElement.Escape(profile)}</ProfileToken></GetSnapshotUri>", Media + "/GetSnapshotUri", ct)).Text("Uri") is { } u ? SameHost(u) : null;

    /// <summary>Kameranın olay kuyruğunu okur; hareket/ihlal değişikliklerini bildirir. İptal edilene kadar sürer.</summary>
    public async Task ReadEventsAsync(Action<string, bool, bool> onEvent, CancellationToken ct)
    {
        if (!_services.TryGetValue(Events, out var url)) throw new IntegrationException(L.T("Kamera olay bildirimi desteklemiyor."), LinkState.Connected);
        var sub = await CallAsync(url, $"<CreatePullPointSubscription xmlns=\"{Events}\"><InitialTerminationTime>PT10M</InitialTerminationTime></CreatePullPointSubscription>", Events + "/EventPortType/CreatePullPointSubscriptionRequest", ct);
        var pull = SameHost(sub.First("SubscriptionReference")?.Text("Address") ?? url); var renew = DateTime.UtcNow.AddMinutes(5);
        while (!ct.IsCancellationRequested)
        {
            var m = await CallAsync(pull, $"<PullMessages xmlns=\"{Events}\"><Timeout>PT5S</Timeout><MessageLimit>20</MessageLimit></PullMessages>", Events + "/PullPointSubscription/PullMessagesRequest", ct);
            foreach (var n in m.Descendants().Where(e => e.Name.LocalName == "NotificationMessage"))
            {
                var topic = n.Text("Topic") ?? ""; var initial = n.Descendants().Any(e => e.Attribute("PropertyOperation")?.Value == "Initialized");
                var kind = topic.Contains("Motion", StringComparison.OrdinalIgnoreCase) ? "Hareket" : topic.Contains("Tamper", StringComparison.OrdinalIgnoreCase) ? "Kurcalama" : topic.Contains("LineDetector", StringComparison.OrdinalIgnoreCase) || topic.Contains("FieldDetector", StringComparison.OrdinalIgnoreCase) ? "Alan ihlali" : null;
                if (kind is null) continue;
                var value = n.Descendants().Where(e => e.Name.LocalName == "SimpleItem" && e.Attribute("Name")?.Value is "IsMotion" or "State" or "IsInside" or "IsTamper").Select(e => e.Attribute("Value")?.Value).FirstOrDefault();
                onEvent(kind, value is null or "true" or "1", initial);
            }
            if (DateTime.UtcNow > renew) { await CallAsync(pull, "<Renew xmlns=\"http://docs.oasis-open.org/wsn/b-2\"><TerminationTime>PT10M</TerminationTime></Renew>", "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/RenewRequest", ct); renew = DateTime.UtcNow.AddMinutes(5); }
        }
    }

    /// <summary>Profil G destekleyen kameraların kendi kartındaki kayıtlar.</summary>
    public async Task<IReadOnlyList<CameraSideRecording>> RecordingsAsync(CancellationToken ct)
    {
        if (!_services.TryGetValue(Search, out var url)) return [];
        var token = (await CallAsync(url, $"<FindRecordings xmlns=\"{Search}\"><Scope/><KeepAliveTime>PT30S</KeepAliveTime></FindRecordings>", Search + "/FindRecordings", ct)).Text("SearchToken"); if (token is null) return [];
        var r = await CallAsync(url, $"<GetRecordingSearchResults xmlns=\"{Search}\"><SearchToken>{SecurityElement.Escape(token)}</SearchToken><WaitTime>PT5S</WaitTime></GetRecordingSearchResults>", Search + "/GetRecordingSearchResults", ct);
        static DateTime? D(string? s) => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        return [.. r.Descendants().Where(e => e.Name.LocalName == "RecordingInformation").Select(x => new CameraSideRecording(x.Text("RecordingToken") ?? "", x.First("Source")?.Text("Name") ?? "", D(x.Text("EarliestRecording")), D(x.Text("LatestRecording"))))];
    }
    public async Task<string> ReplayUriAsync(string recording, CancellationToken ct) => SameHost((await CallAsync(_services.GetValueOrDefault(Replay) ?? throw new IntegrationException(L.T("Kamera kayıt oynatmayı desteklemiyor."), LinkState.Connected), $"""<GetReplayUri xmlns="{Replay}"><StreamSetup><Stream xmlns="http://www.onvif.org/ver10/schema">RTP-Unicast</Stream><Transport xmlns="http://www.onvif.org/ver10/schema"><Protocol>RTSP</Protocol></Transport></StreamSetup><RecordingToken>{SecurityElement.Escape(recording)}</RecordingToken></GetReplayUri>""", Replay + "/GetReplayUri", ct)).Text("Uri") ?? throw new IntegrationException(L.T("Kamera görüntü adresini bildirmedi."), LinkState.Connected));
    public void Dispose() => _http.Dispose();
}
