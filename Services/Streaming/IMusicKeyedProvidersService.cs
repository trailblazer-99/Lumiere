using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    public sealed class GeniusCreditsResult
    {
        public List<MusicCreditPerson> Credits { get; set; } = new();
        public string? GeniusUrl { get; set; }
    }

    public sealed class TidalResolutionResult
    {
        public string? Url { get; set; }
        public string? RecoveredIsrc { get; set; }
    }

    public interface IMusicKeyedProvidersService
    {
        Task<string?> ResolveYouTubeMusicUrlAsync(
            string title,
            string? artist,
            bool isMusicVideo = false,
            CancellationToken cancellationToken = default);

        Task<string?> ResolveTidalUrlAsync(
            string title,
            string resultType,
            string? artist,
            string? isrc,
            string region,
            CancellationToken cancellationToken = default);

        Task<List<MusicCreditPerson>> GetDiscogsCreditsAsync(
            string title,
            string? artist,
            string? album = null,
            CancellationToken cancellationToken = default);

        Task<GeniusCreditsResult> GetGeniusTrackCreditsAsync(
            string title,
            string? artist,
            CancellationToken cancellationToken = default);
    }
}
