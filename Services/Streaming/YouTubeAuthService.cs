using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

internal sealed class SecureStorageYouTubeTokenStore : IYouTubeTokenStore
{
    private const string AccessKey = "YouTubeAccessToken";
    private const string RefreshKey = "YouTubeRefreshToken";
    private const string MetaKey = "YouTubeTokenMeta";

    public (string AccessToken, string RefreshToken, string MetadataJson) Load()
    {
        var map = SecureStorageHelper.GetSecrets(AccessKey, RefreshKey, MetaKey);
        map.TryGetValue(AccessKey, out string? access);
        map.TryGetValue(RefreshKey, out string? refresh);
        map.TryGetValue(MetaKey, out string? meta);
        return (access ?? string.Empty, refresh ?? string.Empty, meta ?? string.Empty);
    }

    public void Save(string accessToken, string refreshToken, string metadataJson)
    {
        SecureStorageHelper.SaveSecret(AccessKey, accessToken);
        SecureStorageHelper.SaveSecret(RefreshKey, refreshToken);
        SecureStorageHelper.SaveSecret(MetaKey, metadataJson);
    }

    public void Clear()
    {
        SecureStorageHelper.DeleteSecret(AccessKey);
        SecureStorageHelper.DeleteSecret(RefreshKey);
        SecureStorageHelper.DeleteSecret(MetaKey);
    }
}

/// <summary>
/// Google OAuth 2.0 installed Desktop app authentication using loopback IP (<c>127.0.0.1</c>)
/// over <see cref="TcpListener"/> (no Windows URLACL issues inside MSIX) + PKCE (<c>S256</c>).
/// Implements optimistic cached-token restore and a lock-free fast path in <see cref="GetValidAccessTokenAsync"/>.
/// </summary>
public sealed class YouTubeAuthService : IYouTubeAuthService, IDisposable
{
    public const string ReadOnlyScope = "https://www.googleapis.com/auth/youtube.readonly";
    public const string WriteScope = "https://www.googleapis.com/auth/youtube.force-ssl";

    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private const string MyChannelUrl = "https://www.googleapis.com/youtube/v3/channels?part=snippet,statistics&mine=true";
    private const string UserApiKeySecretName = "YouTubeApiKey";
    private const string UserClientSecretName = "YouTubeOAuthClientSecret";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ISettingsService _settingsService;
    private readonly IYouTubeTokenStore _tokenStore;
    private readonly IYouTubeQuotaTracker? _quotaTracker;
    private readonly Func<string, Task> _openBrowserAsync;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly Lock _stateLock = new();

    private string _accessToken = string.Empty;
    private string _refreshToken = string.Empty;
    private YouTubeTokenMetadata _metadata = new();
    private YouTubeAuthState _authState = YouTubeAuthState.SignedOut;
    private YouTubeUserProfile? _currentUser;
    private string _lastError = string.Empty;
    private long _sessionEpoch;
    private bool _initialized;
    private volatile bool _disposed;

    public event EventHandler<YouTubeAuthState>? AuthStateChanged;

    public YouTubeAuthState AuthState { get { lock (_stateLock) return _authState; } }
    public YouTubeUserProfile? CurrentUser { get { lock (_stateLock) return _currentUser; } }
    public bool IsSignedIn { get { lock (_stateLock) return _authState == YouTubeAuthState.SignedIn && !string.IsNullOrEmpty(_accessToken); } }
    public bool HasOAuthClientConfigured => !string.IsNullOrWhiteSpace(GetEffectiveClientId()) && !string.IsNullOrWhiteSpace(GetClientSecret());
    public bool HasUserApiKey => !string.IsNullOrWhiteSpace(GetUserApiKey());
    public string LastError { get { lock (_stateLock) return _lastError; } }

    public IReadOnlyCollection<string> GrantedScopes
    {
        get { lock (_stateLock) return _metadata.Scopes.ToArray(); }
    }

    public bool HasWriteScope
    {
        get
        {
            lock (_stateLock)
            {
                return _metadata.Scopes.Any(s =>
                    string.Equals(s, WriteScope, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(s, "https://www.googleapis.com/auth/youtube", StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    public YouTubeAuthService(
        IHttpClientFactory httpClientFactory,
        ISettingsService settingsService,
        IYouTubeTokenStore? tokenStore = null,
        Func<string, Task>? openBrowserAsync = null,
        IYouTubeQuotaTracker? quotaTracker = null)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereYouTubeAuth");
        _settingsService = settingsService;
        _tokenStore = tokenStore ?? new SecureStorageYouTubeTokenStore();
        _openBrowserAsync = openBrowserAsync ?? OpenSystemBrowserAsync;
        _quotaTracker = quotaTracker;
    }

    public string GetEffectiveClientId() => (_settingsService.Current?.YouTubeUserClientId ?? string.Empty).Trim();

    public string GetUserApiKey() => (SecureStorageHelper.GetSecret(UserApiKeySecretName) ?? string.Empty).Trim();

    private static string GetClientSecret() => (SecureStorageHelper.GetSecret(UserClientSecretName) ?? string.Empty).Trim();

    public void SaveUserApiKey(string apiKey)
    {
        string trimmed = (apiKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            SecureStorageHelper.DeleteSecret(UserApiKeySecretName);
        }
        else
        {
            SecureStorageHelper.SaveSecret(UserApiKeySecretName, trimmed);
        }
    }

    public void SaveOAuthCredentials(string clientId, string clientSecret)
    {
        if (_settingsService.Current != null)
        {
            _settingsService.Current.YouTubeUserClientId = (clientId ?? string.Empty).Trim();
            _settingsService.Save();
        }

        string secret = (clientSecret ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(secret))
        {
            SecureStorageHelper.SaveSecret(UserClientSecretName, secret);
        }
    }

    public YouTubeOAuthClientConfig? ParseClientSecretsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("installed", out JsonElement installed) ||
                installed.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? id = installed.TryGetProperty("client_id", out JsonElement idEl) ? idEl.GetString() : null;
            string? secret = installed.TryGetProperty("client_secret", out JsonElement secEl) ? secEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret)) return null;
            return new YouTubeOAuthClientConfig { ClientId = id.Trim(), ClientSecret = secret.Trim() };
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    public void ClearCredentials()
    {
        SaveUserApiKey(string.Empty);
        SaveOAuthCredentials(string.Empty, string.Empty);
        SecureStorageHelper.DeleteSecret(UserClientSecretName);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || _initialized) return;
            _initialized = true;

            var (access, refresh, metaJson) = _tokenStore.Load();
            if (string.IsNullOrWhiteSpace(access) && string.IsNullOrWhiteSpace(refresh))
            {
                SetState(YouTubeAuthState.SignedOut, null, string.Empty);
                return;
            }

            YouTubeTokenMetadata meta = new();
            if (!string.IsNullOrWhiteSpace(metaJson))
            {
                try
                {
                    meta = JsonSerializer.Deserialize<YouTubeTokenMetadata>(metaJson, JsonOptions) ?? new YouTubeTokenMetadata();
                }
                catch (JsonException ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }
            }

            string currentClientId = GetEffectiveClientId();
            if (!string.IsNullOrWhiteSpace(currentClientId) &&
                !string.IsNullOrWhiteSpace(meta.ClientId) &&
                !string.Equals(meta.ClientId, currentClientId, StringComparison.Ordinal))
            {
                _tokenStore.Clear();
                lock (_stateLock)
                {
                    _accessToken = string.Empty;
                    _refreshToken = string.Empty;
                    _metadata = new YouTubeTokenMetadata();
                }
                SetState(YouTubeAuthState.SignedOut, null, string.Empty);
                return;
            }

            long epoch;
            lock (_stateLock)
            {
                _accessToken = access;
                _refreshToken = refresh;
                _metadata = meta;
                epoch = ++_sessionEpoch;
            }

            if (!string.IsNullOrWhiteSpace(access) && meta.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                SetState(YouTubeAuthState.SignedIn, meta.CachedProfile, string.Empty);
                _ = RefreshProfileInBackgroundAsync(access, epoch);
                return;
            }

            if (!string.IsNullOrWhiteSpace(refresh) && HasOAuthClientConfigured)
            {
                bool refreshed = await RefreshTokenLockedAsync(cancellationToken).ConfigureAwait(false);
                if (!refreshed)
                {
                    SetState(YouTubeAuthState.SignedOut, null, "Session expired. Please sign in again.");
                }
                return;
            }

            SetState(YouTubeAuthState.SignedOut, null, string.Empty);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task<bool> SignInWithLoopbackPkceAsync(bool requestWriteScope, CancellationToken cancellationToken = default)
    {
        YouTubeAuthState previousState = AuthState;
        YouTubeUserProfile? previousUser = CurrentUser;
        bool hadSignedInSession = previousState == YouTubeAuthState.SignedIn && previousUser != null;

        void SetFailureOrRestore(YouTubeAuthState fallbackState, string errorMessage)
        {
            if (hadSignedInSession)
            {
                SetState(YouTubeAuthState.SignedIn, previousUser, errorMessage);
            }
            else
            {
                SetState(fallbackState, null, errorMessage);
            }
        }

        string clientId = GetEffectiveClientId();
        string clientSecret = GetClientSecret();
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            SetFailureOrRestore(YouTubeAuthState.Error, "Import your Google Cloud Desktop OAuth JSON (or enter Client ID + Secret) in YouTube Settings.");
            return false;
        }

        SetState(YouTubeAuthState.Authorizing, hadSignedInSession ? previousUser : null, "Complete Google sign-in in your browser...");

        string codeVerifier = GenerateBase64UrlRandom(32);
        string codeChallenge = ComputeS256Challenge(codeVerifier);
        string state = GenerateBase64UrlRandom(16);
        string scope = requestWriteScope ? $"{ReadOnlyScope} {WriteScope}" : ReadOnlyScope;

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string redirectUri = $"http://127.0.0.1:{port}/callback";

        string authUrl =
            $"{AuthEndpoint}?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            "&response_type=code" +
            $"&scope={Uri.EscapeDataString(scope)}" +
            $"&state={Uri.EscapeDataString(state)}" +
            $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
            "&code_challenge_method=S256" +
            "&access_type=offline&prompt=select_account%20consent";

        try
        {
            await _openBrowserAsync(authUrl).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

            (string? code, string? returnedState, string? error) = await WaitForLoopbackCallbackAsync(listener, timeoutCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(error) || string.IsNullOrWhiteSpace(code))
            {
                SetFailureOrRestore(YouTubeAuthState.Error, string.IsNullOrWhiteSpace(error) ? "Sign-in was cancelled." : $"Google sign-in failed: {error}");
                return false;
            }

            if (string.IsNullOrEmpty(returnedState) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(returnedState)))
            {
                SetFailureOrRestore(YouTubeAuthState.Error, "Sign-in state verification failed.");
                return false;
            }

            await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = code,
                    ["client_id"] = clientId,
                    ["client_secret"] = clientSecret,
                    ["redirect_uri"] = redirectUri,
                    ["grant_type"] = "authorization_code",
                    ["code_verifier"] = codeVerifier
                });

                using HttpResponseMessage resp = await _httpClient.PostAsync(TokenEndpoint, form, cancellationToken).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    SetFailureOrRestore(YouTubeAuthState.Error, $"Token exchange failed (HTTP {(int)resp.StatusCode}).");
                    return false;
                }

                return await ApplyTokenResponseLockedAsync(body, clientId, preserveExistingRefresh: false, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _tokenLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            SetFailureOrRestore(YouTubeAuthState.SignedOut, "Sign-in timed out.");
            return false;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            SetFailureOrRestore(YouTubeAuthState.Error, $"Sign-in error: {ex.Message}");
            return false;
        }
    }

    public async Task<string?> ForceRefreshAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(_refreshToken) || !HasOAuthClientConfigured)
            {
                return null;
            }
            return await RefreshTokenLockedAsync(cancellationToken).ConfigureAwait(false) ? _accessToken : null;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task<string?> GetValidAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        // Lock-free fast path prevents parallel API calls from stalling behind background refreshes.
        lock (_stateLock)
        {
            if (_initialized && !string.IsNullOrEmpty(_accessToken) && _metadata.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
            {
                return _accessToken;
            }
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(_accessToken) && _metadata.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
                {
                    return _accessToken;
                }
            }

            if (string.IsNullOrWhiteSpace(_refreshToken) || !HasOAuthClientConfigured)
            {
                return null;
            }

            return await RefreshTokenLockedAsync(cancellationToken).ConfigureAwait(false) ? _accessToken : null;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task RevokeAndSignOutAsync(CancellationToken cancellationToken = default)
    {
        string tokenToRevoke;
        lock (_stateLock)
        {
            tokenToRevoke = !string.IsNullOrWhiteSpace(_refreshToken) ? _refreshToken : _accessToken;
        }

        if (!string.IsNullOrWhiteSpace(tokenToRevoke))
        {
            try
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = tokenToRevoke });
                using HttpResponseMessage _ = await _httpClient.PostAsync(RevokeEndpoint, form, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateLock)
            {
                _sessionEpoch++;
                _accessToken = string.Empty;
                _refreshToken = string.Empty;
                _metadata = new YouTubeTokenMetadata();
            }
            _tokenStore.Clear();
            SetState(YouTubeAuthState.SignedOut, null, string.Empty);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<bool> RefreshTokenLockedAsync(CancellationToken cancellationToken)
    {
        string clientId = GetEffectiveClientId();
        string clientSecret = GetClientSecret();
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret) || string.IsNullOrWhiteSpace(_refreshToken))
        {
            return false;
        }

        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = _refreshToken,
                ["grant_type"] = "refresh_token"
            });
            using HttpResponseMessage resp = await _httpClient.PostAsync(TokenEndpoint, form, cancellationToken).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                if (body.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
                {
                    // ToS: externally revoked tokens must purge cached authorized data immediately.
                    _tokenStore.Clear();
                    lock (_stateLock)
                    {
                        _accessToken = string.Empty;
                        _refreshToken = string.Empty;
                        _metadata = new YouTubeTokenMetadata();
                    }
                    SetState(YouTubeAuthState.SignedOut, null, "Access was revoked. Signed out and cleared cached session.");
                }
                return false;
            }

            return await ApplyTokenResponseLockedAsync(body, clientId, preserveExistingRefresh: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    private async Task<bool> ApplyTokenResponseLockedAsync(string body, string clientId, bool preserveExistingRefresh, CancellationToken cancellationToken)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        string access = doc.RootElement.TryGetProperty("access_token", out JsonElement a) ? a.GetString() ?? string.Empty : string.Empty;
        string refresh = doc.RootElement.TryGetProperty("refresh_token", out JsonElement r) ? r.GetString() ?? string.Empty : string.Empty;
        int expiresIn = doc.RootElement.TryGetProperty("expires_in", out JsonElement e) && e.TryGetInt32(out int ei) ? ei : 3600;
        string scopeStr = doc.RootElement.TryGetProperty("scope", out JsonElement s) ? s.GetString() ?? string.Empty : string.Empty;

        if (string.IsNullOrWhiteSpace(access)) return false;

        string effectiveRefresh = !string.IsNullOrWhiteSpace(refresh)
            ? refresh
            : (preserveExistingRefresh ? _refreshToken : string.Empty);

        List<string> scopes = !string.IsNullOrWhiteSpace(scopeStr)
            ? scopeStr.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : _metadata.Scopes.ToList();

        YouTubeUserProfile? profile = await FetchMyProfileAsync(access, cancellationToken).ConfigureAwait(false) ?? _metadata.CachedProfile;
        var meta = new YouTubeTokenMetadata
        {
            ClientId = clientId,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn)),
            Scopes = scopes,
            CachedProfile = profile
        };

        string accessSnap;
        string refreshSnap;
        string metaJsonSnap;
        lock (_stateLock)
        {
            _sessionEpoch++;
            _accessToken = access;
            _refreshToken = effectiveRefresh;
            _metadata = meta;
            accessSnap = _accessToken;
            refreshSnap = _refreshToken;
            metaJsonSnap = JsonSerializer.Serialize(_metadata, JsonOptions);
        }

        _tokenStore.Save(accessSnap, refreshSnap, metaJsonSnap);
        SetState(YouTubeAuthState.SignedIn, profile, string.Empty);
        return true;
    }

    private async Task RefreshProfileInBackgroundAsync(string accessToken, long expectedEpoch)
    {
        try
        {
            YouTubeUserProfile? profile = await FetchMyProfileAsync(accessToken, CancellationToken.None).ConfigureAwait(false);
            if (profile == null || _disposed) return;

            string accessSnap;
            string refreshSnap;
            string metaJsonSnap;
            lock (_stateLock)
            {
                if (_disposed || _sessionEpoch != expectedEpoch || string.IsNullOrEmpty(_accessToken))
                {
                    return;
                }
                _metadata.CachedProfile = profile;
                accessSnap = _accessToken;
                refreshSnap = _refreshToken;
                metaJsonSnap = JsonSerializer.Serialize(_metadata, JsonOptions);
            }

            _tokenStore.Save(accessSnap, refreshSnap, metaJsonSnap);
            SetState(YouTubeAuthState.SignedIn, profile, string.Empty);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task<YouTubeUserProfile?> FetchMyProfileAsync(string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, MyChannelUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            _quotaTracker?.RecordDefaultUnits(1);
            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("items", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
            {
                return null;
            }
            JsonElement item = arr[0];
            var profile = new YouTubeUserProfile
            {
                ChannelId = item.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? string.Empty : string.Empty
            };
            if (item.TryGetProperty("snippet", out JsonElement sn) && sn.ValueKind == JsonValueKind.Object)
            {
                profile.DisplayName = sn.TryGetProperty("title", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
                profile.Handle = sn.TryGetProperty("customUrl", out JsonElement h) ? h.GetString() ?? string.Empty : string.Empty;
                if (sn.TryGetProperty("thumbnails", out JsonElement th) && th.ValueKind == JsonValueKind.Object)
                {
                    foreach (string sizeKey in new[] { "high", "medium", "default" })
                    {
                        if (th.TryGetProperty(sizeKey, out JsonElement sz) &&
                            sz.TryGetProperty("url", out JsonElement urlEl) &&
                            !string.IsNullOrWhiteSpace(urlEl.GetString()))
                        {
                            profile.AvatarUrl = urlEl.GetString()!;
                            break;
                        }
                    }
                }
            }
            if (item.TryGetProperty("statistics", out JsonElement st) && st.TryGetProperty("subscriberCount", out JsonElement sc) &&
                long.TryParse(sc.GetString(), out long subCount))
            {
                profile.SubscriberCount = subCount;
            }
            return profile;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    internal static string GenerateBase64UrlRandom(int bytesCount)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(bytesCount);
        return Base64UrlEncode(bytes);
    }

    internal static string ComputeS256Challenge(string verifier)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<(string? Code, string? State, string? Error)> WaitForLoopbackCallbackAsync(TcpListener listener, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            await using NetworkStream stream = client.GetStream();
            byte[] buffer = new byte[4096];
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            string request = Encoding.ASCII.GetString(buffer, 0, Math.Max(0, read));
            string firstLine = request.Split("\r\n", StringSplitOptions.None)[0];
            string[] parts = firstLine.Split(' ');
            string pathAndQuery = parts.Length >= 2 ? parts[1] : "/";
            int qIdx = pathAndQuery.IndexOf('?');
            string pathOnly = qIdx >= 0 ? pathAndQuery[..qIdx] : pathAndQuery;

            if (!string.Equals(pathOnly, "/callback", StringComparison.OrdinalIgnoreCase))
            {
                byte[] emptyResp = Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(emptyResp, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                continue;
            }

            string? code = null;
            string? state = null;
            string? error = null;

            if (qIdx >= 0 && qIdx + 1 < pathAndQuery.Length)
            {
                string qs = pathAndQuery[(qIdx + 1)..];
                foreach (string pair in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    if (eq < 0) continue;
                    string k = Uri.UnescapeDataString(pair[..eq]);
                    string v = Uri.UnescapeDataString(pair[(eq + 1)..]);
                    if (k == "code") code = v;
                    else if (k == "state") state = v;
                    else if (k == "error") error = v;
                }
            }

            string message = string.IsNullOrWhiteSpace(error) && !string.IsNullOrWhiteSpace(code)
                ? "Sign-in complete. You can close this tab and return to Lumière."
                : "Sign-in could not be completed. You can close this tab and return to Lumière.";
            string html = $"<!doctype html><html><body style='font-family:Segoe UI,sans-serif;background:#0f0f0f;color:#fff;display:flex;align-items:center;justify-content:center;height:100vh;margin:0'><div><h2>Lumière Media Player</h2><p>{WebUtility.HtmlEncode(message)}</p></div></body></html>";
            byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
            string header = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            return (code, state, error);
        }

        return (null, null, "No valid OAuth callback received.");
    }

    private static async Task OpenSystemBrowserAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            await Windows.System.Launcher.LaunchUriAsync(uri).AsTask().ConfigureAwait(false);
        }
    }

    private void SetState(YouTubeAuthState state, YouTubeUserProfile? user, string error)
    {
        lock (_stateLock)
        {
            _authState = state;
            _currentUser = user;
            _lastError = error;
        }
        AuthStateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_stateLock)
        {
            _sessionEpoch++;
        }
        // Avoid disposing _tokenLock while an in-flight async caller may still await/release it.
    }
}
