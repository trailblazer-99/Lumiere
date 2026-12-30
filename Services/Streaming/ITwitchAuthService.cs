using System;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public interface ITwitchTokenStore
{
    (string AccessToken, string RefreshToken, string MetadataJson) Load();
    void Save(string accessToken, string refreshToken, string metadataJson);
    void Clear();
}

public interface ITwitchAuthService
{
    event EventHandler<TwitchAuthState>? AuthStateChanged;

    TwitchAuthState AuthState { get; }
    TwitchUserProfile? CurrentUser { get; }
    bool IsSignedIn { get; }
    bool HasClientId { get; }
    string LastError { get; }
    IReadOnlyCollection<string> GrantedScopes { get; }

    bool HasScope(string scope);
    string GetEffectiveClientId();
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<TwitchDeviceCodeResponse> StartDeviceCodeFlowAsync(CancellationToken cancellationToken = default);
    Task<bool> CompleteDeviceCodeFlowAsync(
        TwitchDeviceCodeResponse deviceCode,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default);
    Task<string?> GetValidAccessTokenAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task SignOutAsync(CancellationToken cancellationToken = default);
}
