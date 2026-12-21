using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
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
    private const int MaxSignalsPerPeerInMemory = 64;
    private const int MaxMemoryPeers = 2048;
    private const int MaxMemoryPairs = 1024;
    private static readonly Regex SafeTurnKeyIdRegex = new(@"^[a-zA-Z0-9_\-]+$", RegexOptions.Compiled);
    private static readonly Regex SafeInviteCodeRegex = new(@"^[A-Z0-9]{4,32}$", RegexOptions.Compiled);
    private static readonly Regex SafePeerIdRegex = new(@"^[a-f0-9]{1,64}$", RegexOptions.Compiled);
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
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
        using var ownedDoc = doc;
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
        // Fail closed by default so analytics misconfiguration or outages cannot silently bypass the 1 TB free-tier cap.
        bool failClosed = !string.Equals(Environment.GetEnvironmentVariable("CLOUDFLARE_TURN_FAIL_CLOSED"), "false", StringComparison.OrdinalIgnoreCase);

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
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException)
            {
                var parseErrSnapshot = new CachedQuotaSnapshot(now.AddMinutes(1), snapshot.EgressBytes, "analytics_error:invalid_json");
                Volatile.Write(ref _cachedQuota, parseErrSnapshot);
                return EvaluateQuotaSnapshot(parseErrSnapshot, limitBytes, nearLimitBytes, failClosed, limitGb);
            }
            using var ownedDoc = doc;
            if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
            {
                var errSnapshot = new CachedQuotaSnapshot(now.AddMinutes(1), snapshot.EgressBytes, "analytics_error:graphql");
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
        string routeLower = $"lumex/{string.Join('/', segments).ToLowerInvariant()}";

        // POST /api/lumex/pair
        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && segments.Length == 1)
        {
            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            if (!TryVerifyPeerSignature(req, routeLower, body, out string authPeerId, out string authPubKey))
            {
                return new UnauthorizedObjectResult("Valid per-peer signature required.");
            }

            PairRecordDto? dto;
            try
            {
                dto = JsonSerializer.Deserialize<PairRecordDto>(body, JsonOptions);
            }
            catch (JsonException)
            {
                return new BadRequestObjectResult("Invalid JSON pairing record.");
            }
            if (dto == null || string.IsNullOrWhiteSpace(dto.InviteCode) || string.IsNullOrWhiteSpace(dto.HostPeerId) || string.IsNullOrWhiteSpace(dto.HostPublicKeyBase64))
            {
                return new BadRequestObjectResult("Invalid pairing record.");
            }

            string code = dto.InviteCode.Trim().ToUpperInvariant();
            string hostPeerId = dto.HostPeerId.Trim().ToLowerInvariant();
            if (!SafeInviteCodeRegex.IsMatch(code) || !SafePeerIdRegex.IsMatch(hostPeerId))
            {
                return new BadRequestObjectResult("Invalid invite code or host peer ID format.");
            }

            if (!string.Equals(hostPeerId, authPeerId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(dto.HostPublicKeyBase64.Trim(), authPubKey, StringComparison.Ordinal))
            {
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            dto.InviteCode = code;
            dto.HostPeerId = hostPeerId;
            dto.ExpiresAtUtc = DateTimeOffset.UtcNow.Add(InviteTtl);
            bool created = await TryCreatePairAsync(code, dto, ct).ConfigureAwait(false);
            if (!created)
            {
                return new ConflictObjectResult("An active pairing invite already exists for that code.");
            }
            return new OkObjectResult(dto);
        }

        // POST /api/lumex/pair/accept/{code}
        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
            segments.Length == 3 &&
            segments[1].Equals("accept", StringComparison.OrdinalIgnoreCase))
        {
            string code = segments[2].Trim().ToUpperInvariant();
            if (!SafeInviteCodeRegex.IsMatch(code))
            {
                return new BadRequestObjectResult("Invalid invite code format.");
            }

            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            if (!TryVerifyPeerSignature(req, routeLower, body, out string authPeerId, out string authPubKey))
            {
                return new UnauthorizedObjectResult("Valid per-peer signature required.");
            }

            var (existing, etag) = await GetPairWithETagAsync(code, ct).ConfigureAwait(false);
            if (existing == null || existing.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return new NotFoundObjectResult("Invite expired or not found.");
            }

            PairRecordDto? acceptDto;
            try
            {
                acceptDto = JsonSerializer.Deserialize<PairRecordDto>(body, JsonOptions);
            }
            catch (JsonException)
            {
                return new BadRequestObjectResult("Invalid JSON joiner pairing payload.");
            }
            if (acceptDto == null || string.IsNullOrWhiteSpace(acceptDto.JoinerPeerId) || string.IsNullOrWhiteSpace(acceptDto.JoinerPublicKeyBase64))
            {
                return new BadRequestObjectResult("Invalid joiner pairing payload.");
            }

            string joinerId = acceptDto.JoinerPeerId.Trim().ToLowerInvariant();
            if (!SafePeerIdRegex.IsMatch(joinerId) || string.Equals(joinerId, existing.HostPeerId, StringComparison.OrdinalIgnoreCase))
            {
                return new BadRequestObjectResult("Invalid joiner peer ID.");
            }

            if (!string.Equals(joinerId, authPeerId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(acceptDto.JoinerPublicKeyBase64.Trim(), authPubKey, StringComparison.Ordinal))
            {
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            // Once claimed, never allow overwriting joiner identity/public key (even with the same JoinerPeerId).
            if (!string.IsNullOrWhiteSpace(existing.JoinerPeerId))
            {
                return new ConflictObjectResult("Pairing invite was already claimed.");
            }

            existing.JoinerPeerId = joinerId;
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
            if (!TryVerifyPeerSignature(req, routeLower, string.Empty, out string authPeerId, out _))
            {
                return new UnauthorizedObjectResult("Valid per-peer signature required.");
            }

            string code = segments[1].Trim().ToUpperInvariant();
            if (!SafeInviteCodeRegex.IsMatch(code))
            {
                return new BadRequestObjectResult("Invalid invite code format.");
            }

            var (existing, _) = await GetPairWithETagAsync(code, ct).ConfigureAwait(false);
            if (existing == null || existing.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                return new NotFoundObjectResult("Invite expired or not found.");
            }

            bool isHost = string.Equals(authPeerId, existing.HostPeerId, StringComparison.OrdinalIgnoreCase);
            bool isJoiner = !string.IsNullOrWhiteSpace(existing.JoinerPeerId) &&
                            string.Equals(authPeerId, existing.JoinerPeerId, StringComparison.OrdinalIgnoreCase);
            if (!isHost && !isJoiner)
            {
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

            if (isHost && !string.IsNullOrWhiteSpace(existing.JoinerPeerId))
            {
                // Single-use invite cleanup once host retrieves the claimed pairing record.
                await DeletePairAsync(code, ct).ConfigureAwait(false);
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
        if (!SafePeerIdRegex.IsMatch(peerId))
        {
            return new BadRequestObjectResult("Invalid peerId.");
        }

        string routeLower = $"lumex/signal/{peerId}";

        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            string? body = await ReadBoundedAsync(req, MaxEnvelopeBytes, ct).ConfigureAwait(false);
            if (body == null) return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);

            if (!TryVerifyPeerSignature(req, routeLower, body, out string authPeerId, out _))
            {
                return new UnauthorizedObjectResult("Valid per-peer signature required.");
            }

            try
            {
                using var parsed = JsonDocument.Parse(body);
                if (parsed.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return new BadRequestObjectResult("Signal payload must be a JSON object.");
                }

                if (parsed.RootElement.TryGetProperty("fromPeerId", out var fromProp) &&
                    fromProp.ValueKind == JsonValueKind.String &&
                    !string.Equals(fromProp.GetString()?.Trim(), authPeerId, StringComparison.OrdinalIgnoreCase))
                {
                    return new StatusCodeResult(StatusCodes.Status403Forbidden);
                }
            }
            catch (JsonException)
            {
                return new BadRequestObjectResult("Invalid JSON signal payload.");
            }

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
                SweepExpiredMemoryState(DateTimeOffset.UtcNow);
                if (!_memorySignals.ContainsKey(peerId) && _memorySignals.Count >= MaxMemoryPeers)
                {
                    return new StatusCodeResult(StatusCodes.Status429TooManyRequests);
                }

                var queue = _memorySignals.GetOrAdd(peerId, _ => new ConcurrentQueue<MemoryEntity>());
                queue.Enqueue(new MemoryEntity(peerId, rowKey, body, expiresAt));
                while (queue.Count > MaxSignalsPerPeerInMemory && queue.TryDequeue(out _)) { }
            }

            return new OkResult();
        }

        if (req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryVerifyPeerSignature(req, routeLower, string.Empty, out string authPeerId, out _))
            {
                return new UnauthorizedObjectResult("Valid per-peer signature required.");
            }

            if (!string.Equals(authPeerId, peerId, StringComparison.OrdinalIgnoreCase))
            {
                return new StatusCodeResult(StatusCodes.Status403Forbidden);
            }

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
                        try
                        {
                            using var doc = JsonDocument.Parse(raw);
                            envelopes.Add(doc.RootElement.Clone());
                        }
                        catch (JsonException)
                        {
                            // Skip malformed/poisoned signal entries while still deleting them.
                        }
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
                        try
                        {
                            using var doc = JsonDocument.Parse(item.JsonPayload);
                            envelopes.Add(doc.RootElement.Clone());
                        }
                        catch (JsonException)
                        {
                        }
                    }
                }

                if (queue.IsEmpty)
                {
                    _memorySignals.TryRemove(peerId, out _);
                }
            }

            return new OkObjectResult(envelopes);
        }

        return new BadRequestObjectResult("Unsupported signal HTTP method.");
    }

    private static async Task<bool> TryCreatePairAsync(string code, PairRecordDto dto, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(dto, JsonOptions);
        if (_pairTable != null)
        {
            var existingResp = await _pairTable.GetEntityIfExistsAsync<TableEntity>("PAIR", code, cancellationToken: ct).ConfigureAwait(false);
            if (existingResp.HasValue && existingResp.Value != null)
            {
                var exp = existingResp.Value.GetDateTimeOffset("ExpiresAt") ?? DateTimeOffset.MaxValue;
                if (exp > DateTimeOffset.UtcNow)
                {
                    return false;
                }

                try { await _pairTable.DeleteEntityAsync("PAIR", code, ETag.All, ct).ConfigureAwait(false); } catch { }
            }

            var entity = new TableEntity("PAIR", code)
            {
                ["Payload"] = json,
                ["ExpiresAt"] = dto.ExpiresAtUtc
            };
            try
            {
                await _pairTable.AddEntityAsync(entity, ct).ConfigureAwait(false);
                return true;
            }
            catch (RequestFailedException ex) when (ex.Status == 409)
            {
                return false;
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        SweepExpiredMemoryState(now);
        if (_memoryPairs.TryGetValue(code, out var mem))
        {
            if (mem.ExpiresAtUtc > now)
            {
                return false;
            }

            _memoryPairs.TryRemove(code, out _);
        }

        if (_memoryPairs.Count >= MaxMemoryPairs)
        {
            return false;
        }

        return _memoryPairs.TryAdd(code, new MemoryEntity("PAIR", code, json, dto.ExpiresAtUtc));
    }

    private static bool TryVerifyPeerSignature(
        HttpRequest req,
        string routeLower,
        string body,
        out string authenticatedPeerId,
        out string authenticatedPubKeyBase64)
    {
        authenticatedPeerId = string.Empty;
        authenticatedPubKeyBase64 = string.Empty;

        if (!req.Headers.TryGetValue("X-Lumex-Peer-Id", out var peerIdHdr) ||
            !req.Headers.TryGetValue("X-Lumex-Timestamp", out var tsHdr) ||
            !req.Headers.TryGetValue("X-Lumex-PubKey", out var pubHdr) ||
            !req.Headers.TryGetValue("X-Lumex-Signature", out var sigHdr))
        {
            return false;
        }

        string peerId = peerIdHdr.ToString().Trim().ToLowerInvariant();
        string pubKeyBase64 = pubHdr.ToString().Trim();
        string sigBase64 = sigHdr.ToString().Trim();
        if (!SafePeerIdRegex.IsMatch(peerId) ||
            !long.TryParse(tsHdr.ToString().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long unixTs))
        {
            return false;
        }

        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(nowUnix - unixTs) > 300)
        {
            return false;
        }

        try
        {
            byte[] spkiBytes = Convert.FromBase64String(pubKeyBase64);
            string derivedPeerId = Convert.ToHexString(SHA256.HashData(spkiBytes)).ToLowerInvariant();
            if (!string.Equals(derivedPeerId, peerId, StringComparison.Ordinal))
            {
                return false;
            }

            byte[] sigBytes = Convert.FromBase64String(sigBase64);
            byte[] bodyBytes = string.IsNullOrEmpty(body) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
            string bodyHashHex = Convert.ToHexString(SHA256.HashData(bodyBytes)).ToLowerInvariant();
            string canonical = $"{req.Method.ToUpperInvariant()}\n{routeLower}\n{unixTs}\n{bodyHashHex}";

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
            if (!ecdsa.VerifyData(Encoding.UTF8.GetBytes(canonical), sigBytes, HashAlgorithmName.SHA256))
            {
                return false;
            }

            authenticatedPeerId = peerId;
            authenticatedPubKeyBase64 = pubKeyBase64;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task DeletePairAsync(string code, CancellationToken ct)
    {
        if (_pairTable != null)
        {
            try { await _pairTable.DeleteEntityAsync("PAIR", code, ETag.All, ct).ConfigureAwait(false); } catch { }
            return;
        }

        _memoryPairs.TryRemove(code, out _);
    }

    private static void SweepExpiredMemoryState(DateTimeOffset now)
    {
        foreach (var kvp in _memoryPairs)
        {
            if (kvp.Value.ExpiresAtUtc <= now)
            {
                _memoryPairs.TryRemove(kvp.Key, out _);
            }
        }

        foreach (var kvp in _memorySignals)
        {
            while (kvp.Value.TryPeek(out var head) && head.ExpiresAtUtc <= now)
            {
                kvp.Value.TryDequeue(out _);
            }

            if (kvp.Value.IsEmpty)
            {
                _memorySignals.TryRemove(kvp.Key, out _);
            }
        }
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
