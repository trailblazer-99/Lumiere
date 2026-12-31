using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Infrastructure.Streaming.Signaling;

/// <summary>
/// Zero-cost HTTP mailbox signaling adapter calling LumiereProxy's free Azure Functions /lumex endpoints.
/// </summary>
public sealed class LumiereProxySignalingClient : ISignalingChannel
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record EndpointConfig(string BaseUrl, string AppToken);

    private readonly HttpClient _http;
    private volatile EndpointConfig _endpoint;
    private volatile DeviceIdentity? _identity;

    public LumiereProxySignalingClient(HttpClient httpClient, string baseUrl, string appToken)
    {
        _http = httpClient;
        _endpoint = new EndpointConfig(NormalizeAndValidateBaseUrl(baseUrl), appToken);
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_endpoint.BaseUrl);

    public void BindIdentity(DeviceIdentity identity)
    {
        _identity = identity;
    }

    public void UpdateEndpoint(string baseUrl, string appToken)
    {
        _endpoint = new EndpointConfig(NormalizeAndValidateBaseUrl(baseUrl), appToken);
    }

    private static string NormalizeAndValidateBaseUrl(string baseUrl)
    {
        string trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("Signaling base URL is not a valid absolute URI.", nameof(baseUrl));
        }

        bool isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
        {
            throw new ArgumentException("Signaling base URL must use HTTPS (HTTP is allowed only for loopback testing).", nameof(baseUrl));
        }

        return trimmed;
    }

    public async Task PublishPairingAsync(PairingMailboxRecord record, CancellationToken ct)
    {
        if (!IsConfigured) return;

        using var req = CreateRequest(HttpMethod.Post, "lumex/pair", record);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<PairingMailboxRecord?> AcceptPairingAsync(
        string inviteCode,
        PeerId joinerId,
        string joinerName,
        string joinerPubKeyBase64,
        string joinerSignalJson,
        CancellationToken ct)
    {
        if (!IsConfigured) return null;

        var body = new
        {
            inviteCode,
            joinerPeerId = joinerId.Value,
            joinerDisplayName = joinerName,
            joinerPublicKeyBase64 = joinerPubKeyBase64,
            joinerSignalAddressJson = joinerSignalJson
        };

        using var req = CreateRequest(HttpMethod.Post, $"lumex/pair/accept/{Uri.EscapeDataString(inviteCode)}", body);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<PairingMailboxRecord>(JsonOptions, ct).ConfigureAwait(false);
    }

    public async Task<PairingMailboxRecord?> PollPairingAsync(string inviteCode, CancellationToken ct)
    {
        if (!IsConfigured) return null;

        using var req = CreateRequest(HttpMethod.Get, $"lumex/pair/{Uri.EscapeDataString(inviteCode)}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        return await resp.Content.ReadFromJsonAsync<PairingMailboxRecord>(JsonOptions, ct).ConfigureAwait(false);
    }

    public async Task PostSignalAsync(SignalingEnvelope envelope, CancellationToken ct)
    {
        if (!IsConfigured) return;

        var dto = new
        {
            envelope.MessageId,
            fromPeerId = envelope.FromPeerId.Value,
            toPeerId = envelope.ToPeerId.Value,
            envelope.Kind,
            envelope.CiphertextBase64,
            envelope.CreatedAtUtc
        };

        using var req = CreateRequest(HttpMethod.Post, $"lumex/signal/{Uri.EscapeDataString(envelope.ToPeerId.Value)}", dto);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<SignalingEnvelope>> PollSignalsAsync(PeerId recipientId, CancellationToken ct)
    {
        if (!IsConfigured) return Array.Empty<SignalingEnvelope>();

        using var req = CreateRequest(HttpMethod.Get, $"lumex/signal/{Uri.EscapeDataString(recipientId.Value)}");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return Array.Empty<SignalingEnvelope>();
        }

        var raw = await resp.Content.ReadFromJsonAsync<List<RawSignalDto>>(JsonOptions, ct).ConfigureAwait(false);
        if (raw == null || raw.Count == 0)
        {
            return Array.Empty<SignalingEnvelope>();
        }

        var list = new List<SignalingEnvelope>(raw.Count);
        foreach (var r in raw)
        {
            list.Add(new SignalingEnvelope(
                r.MessageId,
                new PeerId(r.FromPeerId),
                new PeerId(r.ToPeerId),
                r.Kind,
                r.CiphertextBase64,
                r.CreatedAtUtc));
        }
        return list;
    }

    public async Task<IceServerConfigResponse?> FetchIceServersAsync(CancellationToken ct)
    {
        if (!IsConfigured) return null;

        try
        {
            using var req = CreateRequest(HttpMethod.Get, "lumex/ice-servers");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var dto = await resp.Content.ReadFromJsonAsync<RawIceConfigDto>(JsonOptions, ct).ConfigureAwait(false);
            if (dto == null || dto.IceServers == null)
            {
                return new IceServerConfigResponse(Array.Empty<IceServerDescriptor>(), dto?.TtlSeconds ?? 0, dto?.Configured ?? false, dto?.QuotaExceeded ?? false);
            }

            var list = new List<IceServerDescriptor>(dto.IceServers.Count);
            foreach (var item in dto.IceServers)
            {
                if (item.Urls is { Count: > 0 })
                {
                    list.Add(new IceServerDescriptor(item.Urls, item.Username, item.Credential));
                }
            }

            return new IceServerConfigResponse(list, dto.TtlSeconds, dto.Configured, dto.QuotaExceeded);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private sealed record RawIceServerDto(
        IReadOnlyList<string>? Urls,
        string? Username,
        string? Credential);

    private sealed record RawIceConfigDto(
        IReadOnlyList<RawIceServerDto>? IceServers,
        int TtlSeconds,
        bool Configured,
        bool QuotaExceeded);

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeRoute, object? body = null)
    {
        var ep = _endpoint;
        string normalizedRoute = relativeRoute.TrimStart('/');
        var req = new HttpRequestMessage(method, $"{ep.BaseUrl}/{normalizedRoute}");
        if (!string.IsNullOrWhiteSpace(ep.AppToken))
        {
            req.Headers.TryAddWithoutValidation("X-Lumiere-App-Token", ep.AppToken);
        }

        byte[] bodyBytes = Array.Empty<byte>();
        if (body != null)
        {
            bodyBytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
            var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            req.Content = content;
        }

        var id = _identity;
        if (id != null &&
            (normalizedRoute.StartsWith("lumex/pair", StringComparison.OrdinalIgnoreCase) ||
             normalizedRoute.StartsWith("lumex/signal", StringComparison.OrdinalIgnoreCase)))
        {
            AttachPeerSignatureHeaders(req, id, method.Method, normalizedRoute, bodyBytes);
        }

        return req;
    }

    private static void AttachPeerSignatureHeaders(
        HttpRequestMessage req,
        DeviceIdentity identity,
        string httpMethod,
        string normalizedRoute,
        byte[] bodyBytes)
    {
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string bodyHashHex = Convert.ToHexString(SHA256.HashData(bodyBytes)).ToLowerInvariant();
        string routeLower = normalizedRoute.Trim('/').ToLowerInvariant();
        string canonical = $"{httpMethod.ToUpperInvariant()}\n{routeLower}\n{timestamp}\n{bodyHashHex}";

        byte[] privBytes = Convert.FromBase64String(identity.PrivateKeyPkcs8Base64);
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(privBytes, out _);
            byte[] sig = ecdsa.SignData(Encoding.UTF8.GetBytes(canonical), HashAlgorithmName.SHA256);

            req.Headers.TryAddWithoutValidation("X-Lumex-Peer-Id", identity.Id.Value);
            req.Headers.TryAddWithoutValidation("X-Lumex-Timestamp", timestamp);
            req.Headers.TryAddWithoutValidation("X-Lumex-PubKey", identity.PublicKeyBase64);
            req.Headers.TryAddWithoutValidation("X-Lumex-Signature", Convert.ToBase64String(sig));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privBytes);
        }
    }

    private sealed record RawSignalDto(
        string MessageId,
        string FromPeerId,
        string ToPeerId,
        string Kind,
        string CiphertextBase64,
        DateTimeOffset CreatedAtUtc);
}
