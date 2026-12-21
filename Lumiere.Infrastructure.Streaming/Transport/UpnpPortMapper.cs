using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Lumiere.Infrastructure.Streaming.Transport;

/// <summary>
/// Zero-dependency UPnP IGD automatic UDP port mapper for residential routers.
/// Converts strict home NATs into direct P2P endpoints at $0 operational cost.
/// </summary>
public sealed class UpnpPortMapper : IAsyncDisposable
{
    private static readonly HttpClient SharedHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly Regex SafeServiceTypeRegex = new(
        @"^urn:schemas-upnp-org:service:WAN(?:IP|PPP)Connection:\d+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private string? _controlUrl;
    private string? _serviceType;
    private int _mappedExternalPort;
    private bool _hasMapping;

    public int? MappedExternalPort => _hasMapping ? _mappedExternalPort : null;

    public async Task<int?> TryMapUdpPortAsync(int internalPort, int leaseSeconds = 3600, CancellationToken ct = default)
    {
        try
        {
            string? location = await DiscoverIgdLocationAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(location))
            {
                return null;
            }

            var (controlUrl, serviceType) = await FetchControlEndpointAsync(location, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(controlUrl) || string.IsNullOrWhiteSpace(serviceType))
            {
                return null;
            }

            string localIp = GetPrimaryLocalIpv4() ?? "0.0.0.0";
            if (localIp == "0.0.0.0")
            {
                return null;
            }

            string safeServiceType = SecurityElement.Escape(serviceType) ?? string.Empty;
            string soap =
                $"""
                <?xml version="1.0"?>
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
                  <s:Body>
                    <u:AddPortMapping xmlns:u="{safeServiceType}">
                      <NewRemoteHost></NewRemoteHost>
                      <NewExternalPort>{internalPort}</NewExternalPort>
                      <NewProtocol>UDP</NewProtocol>
                      <NewInternalPort>{internalPort}</NewInternalPort>
                      <NewInternalClient>{localIp}</NewInternalClient>
                      <NewEnabled>1</NewEnabled>
                      <NewPortMappingDescription>LumexP2P</NewPortMappingDescription>
                      <NewLeaseDuration>{leaseSeconds}</NewLeaseDuration>
                    </u:AddPortMapping>
                  </s:Body>
                </s:Envelope>
                """;

            using var req = new HttpRequestMessage(HttpMethod.Post, controlUrl);
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{serviceType}#AddPortMapping\"");
            req.Content = new StringContent(soap, Encoding.UTF8, "text/xml");

            using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            _controlUrl = controlUrl;
            _serviceType = serviceType;
            _mappedExternalPort = internalPort;
            _hasMapping = true;
            return internalPort;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> DiscoverIgdLocationAsync(CancellationToken ct)
    {
        const string msearch =
            "M-SEARCH * HTTP/1.1\r\n" +
            "HOST: 239.255.255.250:1900\r\n" +
            "MAN: \"ssdp:discover\"\r\n" +
            "MX: 2\r\n" +
            "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";

        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.ReceiveTimeout = 1500;
        byte[] payload = Encoding.ASCII.GetBytes(msearch);
        await udp.SendAsync(payload, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1500);

        try
        {
            var result = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            string text = Encoding.ASCII.GetString(result.Buffer);
            foreach (string line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                {
                    return line["LOCATION:".Length..].Trim();
                }
            }
        }
        catch
        {
            // Router has UPnP disabled or timed out.
        }

        return null;
    }

    private static async Task<(string? ControlUrl, string? ServiceType)> FetchControlEndpointAsync(string locationUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(locationUrl, UriKind.Absolute, out var baseUri) || !IsPrivateHttpEndpoint(baseUri))
        {
            return (null, null);
        }

        string xml = await SharedHttp.GetStringAsync(baseUri, ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);

        foreach (var service in doc.Descendants())
        {
            if (!string.Equals(service.Name.LocalName, "service", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? type = null;
            string? ctrl = null;
            foreach (var child in service.Elements())
            {
                if (string.Equals(child.Name.LocalName, "serviceType", StringComparison.OrdinalIgnoreCase))
                    type = child.Value.Trim();
                else if (string.Equals(child.Name.LocalName, "controlURL", StringComparison.OrdinalIgnoreCase))
                    ctrl = child.Value.Trim();
            }

            if (type != null && ctrl != null && SafeServiceTypeRegex.IsMatch(type))
            {
                if (Uri.TryCreate(baseUri, ctrl, out var ctrlUri) &&
                    IsPrivateHttpEndpoint(ctrlUri) &&
                    string.Equals(ctrlUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase))
                {
                    return (ctrlUri.ToString(), type);
                }
            }
        }

        return (null, null);
    }

    private static bool IsPrivateHttpEndpoint(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IPAddress.TryParse(uri.Host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        byte[] b = ip.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    private static string? GetPrimaryLocalIpv4()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_hasMapping || string.IsNullOrEmpty(_controlUrl) || string.IsNullOrEmpty(_serviceType))
        {
            return;
        }

        _hasMapping = false;
        try
        {
            string safeServiceType = SecurityElement.Escape(_serviceType) ?? string.Empty;
            string soap =
                $"""
                <?xml version="1.0"?>
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
                  <s:Body>
                    <u:DeletePortMapping xmlns:u="{safeServiceType}">
                      <NewRemoteHost></NewRemoteHost>
                      <NewExternalPort>{_mappedExternalPort}</NewExternalPort>
                      <NewProtocol>UDP</NewProtocol>
                    </u:DeletePortMapping>
                  </s:Body>
                </s:Envelope>
                """;

            using var req = new HttpRequestMessage(HttpMethod.Post, _controlUrl);
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{_serviceType}#DeletePortMapping\"");
            req.Content = new StringContent(soap, Encoding.UTF8, "text/xml");
            using var cts = new CancellationTokenSource(250);
            await SharedHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Lease expires automatically if router is unreachable at shutdown.
        }
    }
}
