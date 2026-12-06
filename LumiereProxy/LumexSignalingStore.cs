using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Data.Tables;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Lumiere.Proxy;

/// <summary>
/// Stateless zero-cost E2EE signaling and pairing mailbox backed by AzureWebJobsStorage Table Storage
/// (with automatic in-memory fallback when running locally without Azure Storage).
/// </summary>
internal static class LumexSignalingStore
{
    private const int MaxEnvelopeBytes = 32 * 1024;
    private static readonly TimeSpan InviteTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SignalTtl = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly ConcurrentDictionary<string, MemoryEntity> _memoryPairs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<MemoryEntity>> _memorySignals = new(StringComparer.OrdinalIgnoreCase);

    private static TableClient? _pairTable;
    private static TableClient? _signalTable;
    private static bool _tablesInitialized;
    private static readonly object _initLock = new();

    private sealed record MemoryEntity(string PartitionKey, string RowKey, string JsonPayload, DateTimeOffset ExpiresAtUtc);

    private sealed class PairRecordDto
    {
        public string InviteCode { get; set; } = string.Empty;
        public string HostPeerId { get; set; } = string.Empty;
        public string HostDisplayName { get; set; } = string.Empty;
        public string HostPublicKeyBase64 { get; set; } = string.Empty;
        public string HostSignalAddressJson { get; set; } = string.Empty;
        public string? JoinerPeerId { get; set; }
        public string? JoinerDisplayName { get; set; }
        public string? JoinerPublicKeyBase64 { get; set; }
        public string? JoinerSignalAddressJson { get; set; }
        public DateTimeOffset ExpiresAtUtc { get; set; }
    }

    public static async Task<IActionResult> HandleAsync(HttpRequest req, string endpointPath, CancellationToken ct)
    {
        EnsureTables();
        string[] segments = endpointPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return new BadRequestObjectResult("Invalid Lumex signaling route.");
        }

        if (segments[0].Equals("pair", StringComparison.OrdinalIgnoreCase))
        {
            return await HandlePairingAsync(req, segments, ct).ConfigureAwait(false);
        }

        if (segments[0].Equals("signal", StringComparison.OrdinalIgnoreCase))
        {
            return await HandleSignalAsync(req, segments, ct).ConfigureAwait(false);
        }

        return new NotFoundObjectResult("Unknown Lumex signaling operation.");
    }

    private static async Task<IActionResult> HandlePairingAsync(HttpRequest req, string[] segments, CancellationToken ct)
    {
        // POST /api/lumex/pair
        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && segments.Length == 1)
        {
            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            var dto = JsonSerializer.Deserialize<PairRecordDto>(body, JsonOptions);
            if (dto == null || string.IsNullOrWhiteSpace(dto.InviteCode))
            {
                return new BadRequestObjectResult("Invalid pairing record.");
            }

            string code = dto.InviteCode.Trim().ToUpperInvariant();
            dto.ExpiresAtUtc = DateTimeOffset.UtcNow.Add(InviteTtl);
            await SavePairAsync(code, dto, ct).ConfigureAwait(false);
            return new OkObjectResult(dto);
        }

        // POST /api/lumex/pair/accept/{code}
        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
            segments.Length == 3 &&
            segments[1].Equals("accept", StringComparison.OrdinalIgnoreCase))
        {
            string code = segments[2].Trim().ToUpperInvariant();
            var existing = await GetPairAsync(code, ct).ConfigureAwait(false);
            if (existing == null || existing.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return new NotFoundObjectResult("Invite expired or not found.");
            }

            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            var acceptDto = JsonSerializer.Deserialize<PairRecordDto>(body, JsonOptions);
            if (acceptDto == null || string.IsNullOrWhiteSpace(acceptDto.JoinerPeerId))
            {
                return new BadRequestObjectResult("Invalid joiner pairing payload.");
            }

            existing.JoinerPeerId = acceptDto.JoinerPeerId;
            existing.JoinerDisplayName = acceptDto.JoinerDisplayName;
            existing.JoinerPublicKeyBase64 = acceptDto.JoinerPublicKeyBase64;
            existing.JoinerSignalAddressJson = acceptDto.JoinerSignalAddressJson;

            await SavePairAsync(code, existing, ct).ConfigureAwait(false);
            return new OkObjectResult(existing);
        }

        // GET /api/lumex/pair/{code}
        if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && segments.Length == 2)
        {
            string code = segments[1].Trim().ToUpperInvariant();
            var existing = await GetPairAsync(code, ct).ConfigureAwait(false);
            if (existing == null || existing.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return new NotFoundObjectResult("Invite expired or not found.");
            }

            return new OkObjectResult(existing);
        }

        return new BadRequestObjectResult("Unsupported pairing request.");
    }

    private static async Task<IActionResult> HandleSignalAsync(HttpRequest req, string[] segments, CancellationToken ct)
    {
        if (segments.Length != 2)
        {
            return new BadRequestObjectResult("Expected signal/{peerId}.");
        }

        string peerId = segments[1].Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(peerId) || peerId.Length > 128)
        {
            return new BadRequestObjectResult("Invalid peerId.");
        }

        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            string rowKey = $"{DateTimeOffset.UtcNow.Ticks:D20}_{Guid.NewGuid():N}";
            DateTimeOffset expiresAt = DateTimeOffset.UtcNow.Add(SignalTtl);

            if (_signalTable != null)
            {
                var entity = new TableEntity(peerId, rowKey)
                {
                    ["Payload"] = body,
                    ["ExpiresAt"] = expiresAt
                };
                await _signalTable.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct).ConfigureAwait(false);
            }
            else
            {
                var queue = _memorySignals.GetOrAdd(peerId, _ => new ConcurrentQueue<MemoryEntity>());
                queue.Enqueue(new MemoryEntity(peerId, rowKey, body, expiresAt));
            }

            return new OkResult();
        }

        if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            var envelopes = new List<JsonElement>();
            var now = DateTimeOffset.UtcNow;

            if (_signalTable != null)
            {
                var toDelete = new List<string>();
                await foreach (var entity in _signalTable.QueryAsync<TableEntity>(e => e.PartitionKey == peerId, cancellationToken: ct))
                {
                    toDelete.Add(entity.RowKey);
                    var exp = entity.GetDateTimeOffset("ExpiresAt") ?? DateTimeOffset.MinValue;
                    string? raw = entity.GetString("Payload");
                    if (exp > now && !string.IsNullOrEmpty(raw))
                    {
                        using var doc = JsonDocument.Parse(raw);
                        envelopes.Add(doc.RootElement.Clone());
                    }
                }

                foreach (string rk in toDelete)
                {
                    try { await _signalTable.DeleteEntityAsync(peerId, rk, ETag.All, ct).ConfigureAwait(false); } catch { }
                }
            }
            else if (_memorySignals.TryGetValue(peerId, out var queue))
            {
                while (queue.TryDequeue(out var item))
                {
                    if (item.ExpiresAtUtc > now)
                    {
                        using var doc = JsonDocument.Parse(item.JsonPayload);
                        envelopes.Add(doc.RootElement.Clone());
                    }
                }
            }

            return new OkObjectResult(envelopes);
        }

        return new BadRequestObjectResult("Unsupported signal HTTP method.");
    }

    private static async Task SavePairAsync(string code, PairRecordDto dto, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(dto, JsonOptions);
        if (_pairTable != null)
        {
            var entity = new TableEntity("PAIR", code)
            {
                ["Payload"] = json,
                ["ExpiresAt"] = dto.ExpiresAtUtc
            };
            await _pairTable.UpsertEntityAsync(entity, TableUpdateMode.Replace, ct).ConfigureAwait(false);
            return;
        }

        _memoryPairs[code] = new MemoryEntity("PAIR", code, json, dto.ExpiresAtUtc);
    }

    private static async Task<PairRecordDto?> GetPairAsync(string code, CancellationToken ct)
    {
        if (_pairTable != null)
        {
            try
            {
                var resp = await _pairTable.GetEntityIfExistsAsync<TableEntity>("PAIR", code, cancellationToken: ct).ConfigureAwait(false);
                if (!resp.HasValue || resp.Value == null) return null;
                string? raw = resp.Value.GetString("Payload");
                return string.IsNullOrEmpty(raw) ? null : JsonSerializer.Deserialize<PairRecordDto>(raw, JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        if (_memoryPairs.TryGetValue(code, out var mem))
        {
            if (mem.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                _memoryPairs.TryRemove(code, out _);
                return null;
            }
            return JsonSerializer.Deserialize<PairRecordDto>(mem.JsonPayload, JsonOptions);
        }

        return null;
    }

    private static void EnsureTables()
    {
        if (_tablesInitialized) return;
        lock (_initLock)
        {
            if (_tablesInitialized) return;
            try
            {
                string? connStr = Environment.GetEnvironmentVariable("AzureWebJobsStorage");
                if (!string.IsNullOrWhiteSpace(connStr) && !connStr.Contains("UseDevelopmentStorage=true", StringComparison.OrdinalIgnoreCase))
                {
                    var svc = new TableServiceClient(connStr);
                    _pairTable = svc.GetTableClient("LumexPairs");
                    _signalTable = svc.GetTableClient("LumexSignals");
                    _pairTable.CreateIfNotExists();
                    _signalTable.CreateIfNotExists();
                }
            }
            catch
            {
                _pairTable = null;
                _signalTable = null;
            }
            _tablesInitialized = true;
        }
    }

    private static async Task<string?> ReadBoundedAsync(HttpRequest req, int maxBytes, CancellationToken ct)
    {
        if (req.ContentLength.HasValue && req.ContentLength.Value > maxBytes)
        {
            return null;
        }

        using var ms = new MemoryStream();
        byte[] buf = new byte[4096];
        int total = 0;
        int read;
        while ((read = await req.Body.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes) return null;
            ms.Write(buf, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
