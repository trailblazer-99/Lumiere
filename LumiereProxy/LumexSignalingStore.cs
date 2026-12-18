using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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

    private const int DefaultTurnTtlSeconds = 14400; // 4 hours normal, tightened to 1 hour near cap
    private const int NearLimitTurnTtlSeconds = 3600;
    private const long DefaultTurnMonthlyLimitGb = 950; // Leaves 50 GB buffer under 1,000 GB (1 TB) free tier
    private const int MaxDrainSignalsPerPoll = 128;
    private static readonly Regex SafeTurnKeyIdRegex = new(@"^[a-zA-Z0-9_\-]+$", RegexOptions.Compiled);
    private static readonly SemaphoreSlim _quotaCheckLock = new(1, 1);

    private sealed record CachedQuotaSnapshot(DateTimeOffset ExpiresAtUtc, long EgressBytes, string Status);
    private static CachedQuotaSnapshot _cachedQuota = new(DateTimeOffset.MinValue, 0, "ok");

    public static async Task<IActionResult> HandleAsync(HttpRequest req, string endpointPath, HttpClient httpClient, CancellationToken ct)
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

        if (segments[0].Equals("ice-servers", StringComparison.OrdinalIgnoreCase))
        {
            return await HandleIceServersAsync(req, httpClient, ct).ConfigureAwait(false);
        }

        return new NotFoundObjectResult("Unknown Lumex signaling operation.");
    }

    private static async Task<IActionResult> HandleIceServersAsync(HttpRequest req, HttpClient httpClient, CancellationToken ct)
    {
        if (!req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
            !req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            return new BadRequestObjectResult("Unsupported HTTP method for ice-servers.");
        }

        string keyId = (Environment.GetEnvironmentVariable("CLOUDFLARE_TURN_KEY_ID") ?? string.Empty).Trim();
        string apiToken = (Environment.GetEnvironmentVariable("CLOUDFLARE_TURN_API_TOKEN") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(apiToken) || !SafeTurnKeyIdRegex.IsMatch(keyId))
        {
            return new OkObjectResult(new
            {
                iceServers = Array.Empty<object>(),
                ttlSeconds = 0,
                configured = false,
                quotaExceeded = false
            });
        }

        var quota = await CheckMonthlyTurnEgressBudgetAsync(httpClient, keyId, apiToken, ct).ConfigureAwait(false);
        if (quota.QuotaExceeded)
        {
            return new OkObjectResult(new
            {
                iceServers = Array.Empty<object>(),
                ttlSeconds = 0,
                configured = false,
                quotaExceeded = true,
                quotaStatus = quota.Status,
                monthlyEgressBytes = quota.EgressBytes,
                monthlyLimitGb = quota.LimitGb
            });
        }

        int issuedTtlSeconds = quota.NearLimit ? NearLimitTurnTtlSeconds : DefaultTurnTtlSeconds;

        using var cfReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://rtc.live.cloudflare.com/v1/turn/keys/{keyId}/credentials/generate-ice-servers");
        cfReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
        cfReq.Content = new StringContent($"{{\"ttl\":{issuedTtlSeconds}}}", Encoding.UTF8, "application/json");

        using var cfResp = await httpClient.SendAsync(cfReq, ct).ConfigureAwait(false);
        if (!cfResp.IsSuccessStatusCode)
        {
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }

        string body = await cfResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var iceServers = new List<object>();

        if (doc.RootElement.TryGetProperty("iceServers", out var iceProp))
        {
            if (iceProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in iceProp.EnumerateArray())
                {
                    AddNormalizedIceServer(entry, iceServers);
                }
            }
            else if (iceProp.ValueKind == JsonValueKind.Object)
            {
                AddNormalizedIceServer(iceProp, iceServers);
            }
        }

        return new OkObjectResult(new
        {
            iceServers,
            ttlSeconds = issuedTtlSeconds,
            configured = iceServers.Count > 0,
            quotaExceeded = false,
            quotaStatus = quota.Status,
            monthlyEgressBytes = quota.EgressBytes,
            monthlyLimitGb = quota.LimitGb
        });
    }

    private static async Task<(bool QuotaExceeded, bool NearLimit, string Status, long EgressBytes, long LimitGb)> CheckMonthlyTurnEgressBudgetAsync(
        HttpClient httpClient,
        string keyId,
        string turnToken,
        CancellationToken ct)
    {
        long limitGb = long.TryParse(Environment.GetEnvironmentVariable("CLOUDFLARE_TURN_MONTHLY_LIMIT_GB"), out long parsedGb) && parsedGb > 0
            ? parsedGb
            : DefaultTurnMonthlyLimitGb;

        string accountId = (Environment.GetEnvironmentVariable("CLOUDFLARE_ACCOUNT_ID") ?? string.Empty).Trim();
        string analyticsToken = (Environment.GetEnvironmentVariable("CLOUDFLARE_ANALYTICS_API_TOKEN") ?? turnToken).Trim();
        if (string.IsNullOrEmpty(accountId) || string.IsNullOrEmpty(analyticsToken) || !SafeTurnKeyIdRegex.IsMatch(accountId))
        {
            return (false, false, "analytics_not_configured", 0, limitGb);
        }

        long limitBytes = checked(limitGb * 1_000_000_000L);
        long nearLimitBytes = (long)(limitBytes * 0.80);
        bool failClosed = string.Equals(Environment.GetEnvironmentVariable("CLOUDFLARE_TURN_FAIL_CLOSED"), "true", StringComparison.OrdinalIgnoreCase);

        CachedQuotaSnapshot snapshot = Volatile.Read(ref _cachedQuota);
        if (DateTimeOffset.UtcNow < snapshot.ExpiresAtUtc)
        {
            return EvaluateQuotaSnapshot(snapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
        }

        await _quotaCheckLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            snapshot = Volatile.Read(ref _cachedQuota);
            if (DateTimeOffset.UtcNow < snapshot.ExpiresAtUtc)
            {
                return EvaluateQuotaSnapshot(snapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            DateTimeOffset monthStart = new(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);

            const string query = """
                query TurnMonthlyUsage($accountTag: String!, $datetimeStart: Time!, $datetimeEnd: Time!) {
                  viewer {
                    accounts(filter: { accountTag: $accountTag }) {
                      callsTurnUsageAdaptiveGroups(
                        limit: 10000
                        filter: {
                          datetimeMinute_geq: $datetimeStart
                          datetimeMinute_leq: $datetimeEnd
                        }
                      ) {
                        dimensions {
                          keyId
                        }
                        sum {
                          egressBytes
                        }
                      }
                    }
                  }
                }
                """;

            string payload = JsonSerializer.Serialize(new
            {
                query,
                variables = new
                {
                    accountTag = accountId,
                    datetimeStart = monthStart.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    datetimeEnd = now.ToString("yyyy-MM-ddTHH:mm:ssZ")
                }
            });

            using var gqlReq = new HttpRequestMessage(HttpMethod.Post, "https://api.cloudflare.com/client/v4/graphql");
            gqlReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", analyticsToken);
            gqlReq.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var gqlResp = await httpClient.SendAsync(gqlReq, ct).ConfigureAwait(false);
            if (!gqlResp.IsSuccessStatusCode)
            {
                var errSnapshot = new CachedQuotaSnapshot(now.AddMinutes(1), snapshot.EgressBytes, $"analytics_error:http_{(int)gqlResp.StatusCode}");
                Volatile.Write(ref _cachedQuota, errSnapshot);
                return EvaluateQuotaSnapshot(errSnapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
            }

            string json = await gqlResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
            {
                string rawMsg = errs[0].TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? "graphql_error") : "graphql_error";
                string sanitizedMsg = rawMsg.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (sanitizedMsg.Length > 140) sanitizedMsg = sanitizedMsg[..140];
                var errSnapshot = new CachedQuotaSnapshot(now.AddMinutes(1), snapshot.EgressBytes, $"analytics_error:{sanitizedMsg}");
                Volatile.Write(ref _cachedQuota, errSnapshot);
                return EvaluateQuotaSnapshot(errSnapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
            }

            long matchedKeyEgress = 0;
            long accountTotalEgress = 0;
            bool sawMatchedKey = false;
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.TryGetProperty("viewer", out var viewer) &&
                viewer.TryGetProperty("accounts", out var accounts) &&
                accounts.ValueKind == JsonValueKind.Array)
            {
                foreach (var acc in accounts.EnumerateArray())
                {
                    if (!acc.TryGetProperty("callsTurnUsageAdaptiveGroups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }
                    foreach (var grp in groups.EnumerateArray())
                    {
                        if (!grp.TryGetProperty("sum", out var sumEl) ||
                            !sumEl.TryGetProperty("egressBytes", out var egEl) ||
                            !egEl.TryGetInt64(out long bytes))
                        {
                            continue;
                        }

                        accountTotalEgress += bytes;
                        if (grp.TryGetProperty("dimensions", out var dimEl) &&
                            dimEl.TryGetProperty("keyId", out var kEl) &&
                            string.Equals(kEl.GetString(), keyId, StringComparison.OrdinalIgnoreCase))
                        {
                            sawMatchedKey = true;
                            matchedKeyEgress += bytes;
                        }
                    }
                }
            }

            long effectiveEgress = sawMatchedKey ? matchedKeyEgress : accountTotalEgress;
            bool exceeded = effectiveEgress >= limitBytes;
            bool nearLimit = effectiveEgress >= nearLimitBytes;
            string status = exceeded ? "quota_exceeded" : "ok";
            DateTimeOffset nextExpiry = now.AddMinutes(exceeded ? 5 : (nearLimit ? 2 : 5));
            var freshSnapshot = new CachedQuotaSnapshot(nextExpiry, effectiveEgress, status);
            Volatile.Write(ref _cachedQuota, freshSnapshot);
            return EvaluateQuotaSnapshot(freshSnapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
        }
        finally
        {
            _quotaCheckLock.Release();
        }
    }

    private static (bool QuotaExceeded, bool NearLimit, string Status, long EgressBytes, long LimitGb) EvaluateQuotaSnapshot(
        CachedQuotaSnapshot snapshot,
        long limitBytes,
        long nearLimitBytes,
        bool failClosed,
        long limitGb)
    {
        bool isErr = snapshot.Status.StartsWith("analytics_error:", StringComparison.Ordinal);
        bool exceeded = snapshot.EgressBytes >= limitBytes || (failClosed && isErr);
        bool nearLimit = exceeded || snapshot.EgressBytes >= nearLimitBytes;
        return (exceeded, nearLimit, snapshot.Status, snapshot.EgressBytes, limitGb);
    }

    private static void AddNormalizedIceServer(JsonElement element, List<object> target)
    {
        var urls = new List<string>();
        if (element.TryGetProperty("urls", out var urlsProp))
        {
            if (urlsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in urlsProp.EnumerateArray())
                {
                    string? url = item.GetString();
                    if (!string.IsNullOrWhiteSpace(url)) urls.Add(url.Trim());
                }
            }
            else if (urlsProp.ValueKind == JsonValueKind.String)
            {
                string? url = urlsProp.GetString();
                if (!string.IsNullOrWhiteSpace(url)) urls.Add(url.Trim());
            }
        }

        if (urls.Count == 0) return;
        string? username = element.TryGetProperty("username", out var uProp) ? uProp.GetString() : null;
        string? credential = element.TryGetProperty("credential", out var cProp) ? cProp.GetString() : null;
        target.Add(new { urls, username, credential });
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
            var (existing, etag) = await GetPairWithETagAsync(code, ct).ConfigureAwait(false);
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

            if (!string.IsNullOrWhiteSpace(existing.JoinerPeerId) &&
                !string.Equals(existing.JoinerPeerId, acceptDto.JoinerPeerId, StringComparison.OrdinalIgnoreCase))
            {
                return new ConflictObjectResult("Pairing invite was already claimed by another device.");
            }

            existing.JoinerPeerId = acceptDto.JoinerPeerId;
            existing.JoinerDisplayName = acceptDto.JoinerDisplayName;
            existing.JoinerPublicKeyBase64 = acceptDto.JoinerPublicKeyBase64;
            existing.JoinerSignalAddressJson = acceptDto.JoinerSignalAddressJson;

            bool saved = await TryUpdatePairAsync(code, existing, etag, ct).ConfigureAwait(false);
            if (!saved)
            {
                return new ConflictObjectResult("Pairing invite was concurrently claimed.");
            }
            return new OkObjectResult(existing);
        }

        // GET /api/lumex/pair/{code}
        if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && segments.Length == 2)
        {
            string code = segments[1].Trim().ToUpperInvariant();
            var (existing, _) = await GetPairWithETagAsync(code, ct).ConfigureAwait(false);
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
                await foreach (var entity in _signalTable.QueryAsync<TableEntity>(e => e.PartitionKey == peerId, maxPerPage: MaxDrainSignalsPerPoll, cancellationToken: ct))
                {
                    toDelete.Add(entity.RowKey);
                    var exp = entity.GetDateTimeOffset("ExpiresAt") ?? DateTimeOffset.MinValue;
                    string? raw = entity.GetString("Payload");
                    if (exp > now && !string.IsNullOrEmpty(raw))
                    {
                        using var doc = JsonDocument.Parse(raw);
                        envelopes.Add(doc.RootElement.Clone());
                    }
                    if (toDelete.Count >= MaxDrainSignalsPerPoll)
                    {
                        break;
                    }
                }

                if (toDelete.Count > 0)
                {
                    var deleteTasks = toDelete.Select(async rk =>
                    {
                        try { await _signalTable.DeleteEntityAsync(peerId, rk, ETag.All, ct).ConfigureAwait(false); } catch { }
                    });
                    await Task.WhenAll(deleteTasks).ConfigureAwait(false);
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

    private static async Task<(PairRecordDto? Record, ETag ETag)> GetPairWithETagAsync(string code, CancellationToken ct)
    {
        if (_pairTable != null)
        {
            try
            {
                var resp = await _pairTable.GetEntityIfExistsAsync<TableEntity>("PAIR", code, cancellationToken: ct).ConfigureAwait(false);
                if (!resp.HasValue || resp.Value == null) return (null, default);
                var exp = resp.Value.GetDateTimeOffset("ExpiresAt") ?? DateTimeOffset.MaxValue;
                if (exp <= DateTimeOffset.UtcNow)
                {
                    try { await _pairTable.DeleteEntityAsync("PAIR", code, ETag.All, ct).ConfigureAwait(false); } catch { }
                    return (null, default);
                }
                string? raw = resp.Value.GetString("Payload");
                var parsed = string.IsNullOrEmpty(raw) ? null : JsonSerializer.Deserialize<PairRecordDto>(raw, JsonOptions);
                return (parsed, resp.Value.ETag);
            }
            catch
            {
                return (null, default);
            }
        }

        if (_memoryPairs.TryGetValue(code, out var mem))
        {
            if (mem.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                _memoryPairs.TryRemove(code, out _);
                return (null, default);
            }
            return (JsonSerializer.Deserialize<PairRecordDto>(mem.JsonPayload, JsonOptions), new ETag(mem.JsonPayload));
        }

        return (null, default);
    }

    private static async Task<bool> TryUpdatePairAsync(string code, PairRecordDto dto, ETag expectedETag, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(dto, JsonOptions);
        if (_pairTable != null)
        {
            var entity = new TableEntity("PAIR", code)
            {
                ["Payload"] = json,
                ["ExpiresAt"] = dto.ExpiresAtUtc
            };
            try
            {
                await _pairTable.UpdateEntityAsync(entity, expectedETag, TableUpdateMode.Replace, ct).ConfigureAwait(false);
                return true;
            }
            catch (RequestFailedException ex) when (ex.Status is 409 or 412)
            {
                return false;
            }
        }

        if (_memoryPairs.TryGetValue(code, out var current) && string.Equals(current.JsonPayload, expectedETag.ToString(), StringComparison.Ordinal))
        {
            var replacement = new MemoryEntity("PAIR", code, json, dto.ExpiresAtUtc);
            return _memoryPairs.TryUpdate(code, replacement, current);
        }

        return false;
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
