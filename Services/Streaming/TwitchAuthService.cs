using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

internal sealed class SecureStorageTwitchTokenStore : ITwitchTokenStore
{
    private const string AccessTokenKey = "TwitchAccessToken";
    private const string RefreshTokenKey = "TwitchRefreshToken";
    private const string MetadataKey = "TwitchTokenMeta";

    public (string AccessToken, string RefreshToken, string MetadataJson) Load()
    {
        var secrets = SecureStorageHelper.GetSecrets(AccessTokenKey, RefreshTokenKey, MetadataKey);
        secrets.TryGetValue(AccessTokenKey, out string? access);
        secrets.TryGetValue(RefreshTokenKey, out string? refresh);
        secrets.TryGetValue(MetadataKey, out string? meta);
        return (access ?? string.Empty, refresh ?? string.Empty, meta ?? string.Empty);
    }

    public void Save(string accessToken, string refreshToken, string metadataJson)
    {
        SecureStorageHelper.SaveSecret(AccessTokenKey, accessToken);
        SecureStorageHelper.SaveSecret(RefreshTokenKey, refreshToken);
        SecureStorageHelper.SaveSecret(MetadataKey, metadataJson);
    }

    public void Clear()
    {
        SecureStorageHelper.DeleteSecret(AccessTokenKey);
        SecureStorageHelper.DeleteSecret(RefreshTokenKey);
        SecureStorageHelper.DeleteSecret(MetadataKey);
    }
}

public sealed class TwitchAuthService : ITwitchAuthService, IDisposable
{
    private const string DeviceUrl = "https://id.twitch.tv/oauth2/device";
    private const string TokenUrl = "https://id.twitch.tv/oauth2/token";
    private const string ValidateUrl = "https://id.twitch.tv/oauth2/validate";
    private const string RevokeUrl = "https://id.twitch.tv/oauth2/revoke";
    private const string UsersUrl = "https://api.twitch.tv/helix/users";
    private const string DefaultScopes = "user:read:follows user:read:chat user:write:chat user:read:emotes user:read:subscriptions user:read:moderated_channels user:read:blocked_users";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly IConfigService _configService;
    private readonly ISettingsService _settingsService;
    private readonly ITwitchTokenStore _tokenStore;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _stateLock = new();

    private string _accessToken = string.Empty;
    private string _refreshToken = string.Empty;
    private TwitchTokenMetadata _metadata = new();
    private TwitchAuthState _authState = TwitchAuthState.SignedOut;
    private TwitchUserProfile? _currentUser;
    private string _lastError = string.Empty;
    private string _initializedClientId = string.Empty;
    private bool _initialized;
    private volatile bool _disposed;

    public event EventHandler<TwitchAuthState>? AuthStateChanged;

    public TwitchAuthState AuthState
    {
        get { lock (_stateLock) return _authState; }
    }

    public TwitchUserProfile? CurrentUser
    {
        get { lock (_stateLock) return _currentUser; }
    }

    public bool IsSignedIn
    {
        get
        {
            lock (_stateLock)
            {
                return _authState == TwitchAuthState.SignedIn && !string.IsNullOrEmpty(_accessToken);
            }
        }
    }

    public bool HasClientId => !string.IsNullOrWhiteSpace(GetEffectiveClientId());

    public string LastError
    {
        get { lock (_stateLock) return _lastError; }
    }

    public IReadOnlyCollection<string> GrantedScopes
    {
        get
        {
            lock (_stateLock)
            {
                return _metadata.Scopes is { Count: > 0 }
                    ? _metadata.Scopes.ToArray()
                    : [];
            }
        }
    }

    public bool HasScope(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope)) return false;
        lock (_stateLock)
        {
            return _metadata.Scopes != null &&
                   _metadata.Scopes.Exists(s => string.Equals(s, scope.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    public TwitchAuthService(
        IHttpClientFactory httpClientFactory,
        IConfigService configService,
        ISettingsService settingsService,
        ITwitchTokenStore? tokenStore = null)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereTwitchAuth");
        _configService = configService;
        _settingsService = settingsService;
        _tokenStore = tokenStore ?? new SecureStorageTwitchTokenStore();
    }

    public string GetEffectiveClientId()
    {
        string? userOverride = _settingsService.Current?.TwitchUserClientId;
        if (!string.IsNullOrWhiteSpace(userOverride))
        {
            return userOverride.Trim();
        }

        string? configId = _configService.Config?.TwitchClientId;
        return string.IsNullOrWhiteSpace(configId) ? string.Empty : configId.Trim();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string currentClientId = GetEffectiveClientId();
            if (_disposed)
            {
                return;
            }

            if (_initialized && string.Equals(_initializedClientId, currentClientId, StringComparison.Ordinal))
            {
                return;
            }

            _initialized = true;
            _initializedClientId = currentClientId;
            var (access, refresh, metaJson) = _tokenStore.Load();
            if (string.IsNullOrWhiteSpace(access) && string.IsNullOrWhiteSpace(refresh))
            {
                SetState(TwitchAuthState.SignedOut, null, string.Empty);
                return;
            }

            _accessToken = access;
            _refreshToken = refresh;
            if (!string.IsNullOrWhiteSpace(metaJson))
            {
                try
                {
                    _metadata = JsonSerializer.Deserialize<TwitchTokenMetadata>(metaJson, JsonOptions) ?? new TwitchTokenMetadata();
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                    _metadata = new TwitchTokenMetadata();
                }
            }

            string clientId = GetEffectiveClientId();
            if (!string.IsNullOrWhiteSpace(clientId) &&
                !string.IsNullOrWhiteSpace(_metadata.ClientId) &&
                !string.Equals(_metadata.ClientId, clientId, StringComparison.Ordinal))
            {
                ClearTokensInternal();
                SetState(TwitchAuthState.SignedOut, null, string.Empty);
                return;
            }
            if (string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(_metadata.ClientId))
            {
                clientId = _metadata.ClientId;
            }

            if (string.IsNullOrWhiteSpace(clientId))
            {
                SetState(TwitchAuthState.SignedOut, null, "Add your Twitch Client ID in Settings to activate your account.");
                return;
            }

            // Fast path: cached non-expired token with user metadata restores SignedIn immediately (~5 ms),
            // while token validation and profile refresh continue in the background.
            bool canRestoreOptimistically =
                !string.IsNullOrWhiteSpace(_accessToken) &&
                !string.IsNullOrWhiteSpace(_metadata.UserId) &&
                _metadata.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5);
            if (canRestoreOptimistically)
            {
                TwitchUserProfile cachedProfile = BuildFallbackProfile(_metadata);
                SetState(TwitchAuthState.SignedIn, cachedProfile, string.Empty);
                string tokenSnapshot = _accessToken;
                _ = ValidateAndRefreshProfileInBackgroundAsync(clientId, tokenSnapshot);
                return;
            }

            bool valid = !string.IsNullOrWhiteSpace(_accessToken) &&
                         await ValidateTokenCoreAsync(_accessToken, cancellationToken).ConfigureAwait(false);

            if (!valid && !string.IsNullOrWhiteSpace(_refreshToken))
            {
                valid = await RefreshTokenCoreAsync(clientId, cancellationToken).ConfigureAwait(false);
            }

            if (!valid)
            {
                ClearTokensInternal();
                SetState(TwitchAuthState.SignedOut, null, string.Empty);
                return;
            }

            TwitchUserProfile? profile = await FetchUserProfileCoreAsync(clientId, _accessToken, cancellationToken).ConfigureAwait(false);
            profile ??= BuildFallbackProfile(_metadata);
            if (!string.IsNullOrWhiteSpace(profile.Id))
            {
                _metadata.UserId = profile.Id;
                _metadata.Login = profile.Login;
                _metadata.DisplayName = profile.DisplayName;
                _metadata.ProfileImageUrl = profile.ProfileImageUrl;
                PersistTokensInternal();
            }

            SetState(TwitchAuthState.SignedIn, profile, string.Empty);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task ValidateAndRefreshProfileInBackgroundAsync(string clientId, string expectedAccessToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            await _tokenLock.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                if (_disposed || !string.Equals(_accessToken, expectedAccessToken, StringComparison.Ordinal))
                {
                    return;
                }

                bool valid = await ValidateTokenCoreAsync(_accessToken, linked.Token).ConfigureAwait(false);
                if (!valid && !string.IsNullOrWhiteSpace(_refreshToken))
                {
                    valid = await RefreshTokenCoreAsync(clientId, linked.Token).ConfigureAwait(false);
                }

                if (_disposed || !string.Equals(_accessToken, expectedAccessToken, StringComparison.Ordinal) && !valid)
                {
                    if (_disposed) return;
                }

                if (!valid)
                {
                    ClearTokensInternal();
                    SetState(TwitchAuthState.SignedOut, null, string.Empty);
                    return;
                }

                TwitchUserProfile? profile = await FetchUserProfileCoreAsync(clientId, _accessToken, linked.Token).ConfigureAwait(false);
                if (_disposed) return;
                if (profile != null && !string.IsNullOrWhiteSpace(profile.Id))
                {
                    _metadata.UserId = profile.Id;
                    _metadata.Login = profile.Login;
                    _metadata.DisplayName = profile.DisplayName;
                    _metadata.ProfileImageUrl = profile.ProfileImageUrl;
                    PersistTokensInternal();
                    SetState(TwitchAuthState.SignedIn, profile, string.Empty);
                }
                else
                {
                    PersistTokensInternal();
                }
            }
            finally
            {
                _tokenLock.Release();
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
            // Normal shutdown
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public async Task<TwitchDeviceCodeResponse> StartDeviceCodeFlowAsync(CancellationToken cancellationToken = default)
    {
        string clientId = GetEffectiveClientId();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            const string msg = "Configure your Twitch Public Client ID first (Settings → Streaming & Region → Twitch).";
            SetState(TwitchAuthState.Error, null, msg);
            throw new InvalidOperationException(msg);
        }

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["scopes"] = DefaultScopes
        });

        using HttpResponseMessage response = await _httpClient.PostAsync(DeviceUrl, content, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string msg = ExtractErrorMessage(body, $"Twitch device sign-in failed ({(int)response.StatusCode}).");
            SetState(TwitchAuthState.Error, null, msg);
            throw new HttpRequestException(msg);
        }

        TwitchDeviceCodeResponse? deviceCode = JsonSerializer.Deserialize<TwitchDeviceCodeResponse>(body, JsonOptions);
        if (deviceCode == null || string.IsNullOrWhiteSpace(deviceCode.DeviceCode) || string.IsNullOrWhiteSpace(deviceCode.UserCode))
        {
            const string msg = "Twitch returned an invalid device activation response.";
            SetState(TwitchAuthState.Error, null, msg);
            throw new InvalidOperationException(msg);
        }

        SetState(TwitchAuthState.AwaitingActivation, null, string.Empty);
        return deviceCode;
    }

    public async Task<bool> CompleteDeviceCodeFlowAsync(
        TwitchDeviceCodeResponse deviceCode,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deviceCode);
        string clientId = GetEffectiveClientId();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            SetState(TwitchAuthState.Error, null, "Twitch Client ID is missing.");
            return false;
        }

        int intervalSeconds = Math.Clamp(deviceCode.Interval, 2, 30);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, deviceCode.ExpiresIn));

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), cancellationToken).ConfigureAwait(false);

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["scopes"] = DefaultScopes,
                ["device_code"] = deviceCode.DeviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            });

            using HttpResponseMessage response = await _httpClient.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                TwitchTokenResponse? token = JsonSerializer.Deserialize<TwitchTokenResponse>(body, JsonOptions);
                if (token == null || string.IsNullOrWhiteSpace(token.AccessToken))
                {
                    SetState(TwitchAuthState.Error, null, "Twitch returned an empty access token.");
                    return false;
                }

                await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    _initialized = true;
                    _initializedClientId = clientId;
                    _accessToken = token.AccessToken;
                    _refreshToken = token.RefreshToken ?? string.Empty;
                    _metadata = new TwitchTokenMetadata
                    {
                        ClientId = clientId,
                        ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn)),
                        Scopes = token.Scope is { Count: > 0 } ? [.. token.Scope] : []
                    };

                    TwitchUserProfile? profile = await FetchUserProfileCoreAsync(clientId, _accessToken, cancellationToken).ConfigureAwait(false);
                    if (profile != null)
                    {
                        _metadata.UserId = profile.Id;
                        _metadata.Login = profile.Login;
                        _metadata.DisplayName = profile.DisplayName;
                        _metadata.ProfileImageUrl = profile.ProfileImageUrl;
                    }

                    PersistTokensInternal();
                    SetState(TwitchAuthState.SignedIn, profile ?? BuildFallbackProfile(_metadata), string.Empty);
                }
                finally
                {
                    _tokenLock.Release();
                }

                statusProgress?.Report("Signed in to Twitch.");
                return true;
            }

            string message = ExtractErrorMessage(body, string.Empty);
            if (message.Contains("authorization_pending", StringComparison.OrdinalIgnoreCase))
            {
                statusProgress?.Report($"Waiting for activation on twitch.tv/activate (code: {deviceCode.UserCode})...");
                continue;
            }

            if (message.Contains("slow_down", StringComparison.OrdinalIgnoreCase))
            {
                intervalSeconds = Math.Min(intervalSeconds + 5, 30);
                continue;
            }

            if (message.Contains("expired_token", StringComparison.OrdinalIgnoreCase))
            {
                SetState(TwitchAuthState.Error, null, "Activation code expired. Please try signing in again.");
                return false;
            }

            SetState(TwitchAuthState.Error, null, string.IsNullOrWhiteSpace(message)
                ? $"Sign-in was declined or failed ({(int)response.StatusCode})."
                : message);
            return false;
        }

        SetState(TwitchAuthState.Error, null, "Activation code expired. Please try signing in again.");
        return false;
    }

    public async Task<string?> GetValidAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh)
        {
            string fastClientId = GetEffectiveClientId();
            lock (_stateLock)
            {
                if (_initialized &&
                    string.Equals(_initializedClientId, fastClientId, StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(_accessToken) &&
                    _metadata.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
                {
                    return _accessToken;
                }
            }
        }

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string currentClientId = GetEffectiveClientId();
            if (!_initialized || !string.Equals(_initializedClientId, currentClientId, StringComparison.Ordinal))
            {
                _initialized = true;
                _initializedClientId = currentClientId;
                var (access, refresh, metaJson) = _tokenStore.Load();
                _accessToken = access;
                _refreshToken = refresh;
                _metadata = new TwitchTokenMetadata();
                if (!string.IsNullOrWhiteSpace(metaJson))
                {
                    try
                    {
                        _metadata = JsonSerializer.Deserialize<TwitchTokenMetadata>(metaJson, JsonOptions) ?? new TwitchTokenMetadata();
                    }
                    catch (Exception ex)
                    {
                        ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                    }
                }

                if (!string.IsNullOrWhiteSpace(currentClientId) &&
                    !string.IsNullOrWhiteSpace(_metadata.ClientId) &&
                    !string.Equals(_metadata.ClientId, currentClientId, StringComparison.Ordinal))
                {
                    ClearTokensInternal();
                    SetState(TwitchAuthState.SignedOut, null, string.Empty);
                    return null;
                }
            }

            if (string.IsNullOrWhiteSpace(_accessToken) && string.IsNullOrWhiteSpace(_refreshToken))
            {
                return null;
            }

            bool needsRefresh = forceRefresh ||
                                string.IsNullOrWhiteSpace(_accessToken) ||
                                (_metadata.ExpiresAtUtc != default &&
                                 _metadata.ExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(5));

            if (!needsRefresh)
            {
                return _accessToken;
            }

            if (string.IsNullOrWhiteSpace(_refreshToken))
            {
                ClearTokensInternal();
                SetState(TwitchAuthState.SignedOut, null, "Session expired. Please sign in to Twitch again.");
                return null;
            }

            string clientId = GetEffectiveClientId();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                clientId = _metadata.ClientId;
            }

            if (string.IsNullOrWhiteSpace(clientId))
            {
                return null;
            }

            bool refreshed = await RefreshTokenCoreAsync(clientId, cancellationToken).ConfigureAwait(false);
            if (!refreshed)
            {
                ClearTokensInternal();
                SetState(TwitchAuthState.SignedOut, null, "Session expired. Please sign in to Twitch again.");
                return null;
            }

            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        string accessToRevoke;
        string refreshToRevoke;
        string clientId;

        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            accessToRevoke = _accessToken;
            refreshToRevoke = _refreshToken;
            clientId = string.IsNullOrWhiteSpace(GetEffectiveClientId()) ? _metadata.ClientId : GetEffectiveClientId();
            ClearTokensInternal();
            SetState(TwitchAuthState.SignedOut, null, string.Empty);
        }
        finally
        {
            _tokenLock.Release();
        }

        if (!string.IsNullOrWhiteSpace(clientId))
        {
            foreach (string token in new[] { accessToRevoke, refreshToRevoke })
            {
                if (string.IsNullOrWhiteSpace(token)) continue;
                try
                {
                    using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = clientId,
                        ["token"] = token
                    });
                    using var _ = await _httpClient.PostAsync(RevokeUrl, content, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        // Intentionally avoid disposing _tokenLock/_disposeCts while in-flight async callers may still await/release them.
    }

    private async Task<bool> ValidateTokenCoreAsync(string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ValidateUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
            using HttpResponseMessage res = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return false;
            }

            string body = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            TwitchValidateTokenResponse? info = JsonSerializer.Deserialize<TwitchValidateTokenResponse>(body, JsonOptions);
            if (info == null)
            {
                return false;
            }

            _metadata.UserId = string.IsNullOrWhiteSpace(info.UserId) ? _metadata.UserId : info.UserId;
            _metadata.Login = string.IsNullOrWhiteSpace(info.Login) ? _metadata.Login : info.Login;
            _metadata.ClientId = string.IsNullOrWhiteSpace(info.ClientId) ? _metadata.ClientId : info.ClientId;
            if (info.ExpiresIn > 0)
            {
                _metadata.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(info.ExpiresIn);
            }
            if (info.Scopes is { Count: > 0 })
            {
                lock (_stateLock)
                {
                    _metadata.Scopes = [.. info.Scopes];
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    private async Task<bool> RefreshTokenCoreAsync(string clientId, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = _refreshToken,
                ["client_id"] = clientId
            });

            using HttpResponseMessage res = await _httpClient.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return false;
            }

            string body = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            TwitchTokenResponse? token = JsonSerializer.Deserialize<TwitchTokenResponse>(body, JsonOptions);
            if (token == null || string.IsNullOrWhiteSpace(token.AccessToken))
            {
                return false;
            }

            _accessToken = token.AccessToken;
            if (!string.IsNullOrWhiteSpace(token.RefreshToken))
            {
                _refreshToken = token.RefreshToken;
            }

            _metadata.ClientId = clientId;
            _metadata.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn));
            if (token.Scope is { Count: > 0 })
            {
                lock (_stateLock)
                {
                    _metadata.Scopes = [.. token.Scope];
                }
            }
            PersistTokensInternal();
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    private async Task<TwitchUserProfile?> FetchUserProfileCoreAsync(
        string clientId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UsersUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Headers.TryAddWithoutValidation("Client-Id", clientId);
            using HttpResponseMessage res = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            string body = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            TwitchHelixResponse<TwitchUserProfile>? payload = JsonSerializer.Deserialize<TwitchHelixResponse<TwitchUserProfile>>(body, JsonOptions);
            return payload?.Data.Count > 0 ? payload.Data[0] : null;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    private void PersistTokensInternal()
    {
        string metaJson = JsonSerializer.Serialize(_metadata, JsonOptions);
        _tokenStore.Save(_accessToken, _refreshToken, metaJson);
    }

    private void ClearTokensInternal()
    {
        _accessToken = string.Empty;
        _refreshToken = string.Empty;
        lock (_stateLock)
        {
            _metadata = new TwitchTokenMetadata();
        }
        _tokenStore.Clear();
    }

    private void SetState(TwitchAuthState state, TwitchUserProfile? user, string error)
    {
        lock (_stateLock)
        {
            _authState = state;
            _currentUser = user;
            _lastError = error;
        }

        AuthStateChanged?.Invoke(this, state);
    }

    private static TwitchUserProfile BuildFallbackProfile(TwitchTokenMetadata meta) => new()
    {
        Id = meta.UserId,
        Login = meta.Login,
        DisplayName = string.IsNullOrWhiteSpace(meta.DisplayName) ? meta.Login : meta.DisplayName,
        ProfileImageUrl = meta.ProfileImageUrl
    };

    private static string ExtractErrorMessage(string json, string fallback)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return fallback;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out JsonElement msg) && msg.ValueKind == JsonValueKind.String)
            {
                return msg.GetString() ?? fallback;
            }
            if (doc.RootElement.TryGetProperty("error", out JsonElement err) && err.ValueKind == JsonValueKind.String)
            {
                return err.GetString() ?? fallback;
            }
        }
        catch
        {
            // Ignore malformed error body
        }

        return fallback;
    }
}
