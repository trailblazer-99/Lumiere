using System;

namespace LumiereMediaPlayer.Models
{
    public class AppConfig
    {
        // Serverless Proxy Configurations
        public bool UseProxy { get; set; } = true;
        public string ProxyBaseUrl { get; set; } = "https://lumiereproxy-fna5acesf0f4a4cu.centralindia-01.azurewebsites.net/api";
        public string ProxyAppToken { get; set; } = string.Empty;

        // Spotify API Credentials (Optional)
        public string? SpotifyClientId { get; set; }
        public string? SpotifyClientSecret { get; set; }

        // TMDB API Credentials (Optional)
        public string? TmdbApiKey { get; set; }

        // Twitch Public Client Configuration (Device Code Grant — NO client secret)
        public string? TwitchClientId { get; set; }
        public string TwitchEmbedHostUrl { get; set; } = "https://trailblazer-99.github.io/Lumiere/embed/twitch.html";

        // YouTube Public Embed Shim Configuration (NO client secret / API key committed)
        public string YouTubeEmbedHostUrl { get; set; } = "https://trailblazer-99.github.io/Lumiere/embed/youtube.html";
    }
}
