using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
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

    private readonly HttpClient _http;
    private string _baseUrl;
    private string _appToken;

    public LumiereProxySignalingClient(HttpClient httpClient, string baseUrl, string appToken)
    {
        _http = httpClient;
        _baseUrl = baseUrl.TrimEnd('/');
        _appToken = appToken;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_baseUrl);

    public void UpdateEndpoint(string baseUrl, string appToken)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _appToken = appToken;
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
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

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

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeRoute, object? body = null)
    {
        var req = new HttpRequestMessage(method, $"{_baseUrl}/{relativeRoute}");
        if (!string.IsNullOrWhiteSpace(_appToken))
        {
            req.Headers.TryAddWithoutValidation("X-Lumiere-App-Token", _appToken);
        }

        if (body != null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private sealed record RawSignalDto(
        string MessageId,
        string FromPeerId,
        string ToPeerId,
        string Kind,
        string CiphertextBase64,
        DateTimeOffset CreatedAtUtc);
}
