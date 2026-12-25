using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.ViewModels
{
    public partial class StreamingMusicDetailsViewModel : ObservableObject, IDisposable
    {
        private readonly IMusicApiService _musicApiService;
        private readonly IStreamingLibraryService _streamingLibrary;
        private CancellationTokenSource? _loadCts;
        private long _loadRequestVersion;

        [ObservableProperty] public partial MusicApiTrack? Details { get; set; }
        [ObservableProperty] public partial string SelectedRegion { get; set; } = RegionHelper.GetDefaultDetectedRegion();
        [ObservableProperty] public partial bool IsLoading { get; set; }
        [ObservableProperty] public partial string? ErrorMessage { get; set; }

        [ObservableProperty] public partial string BioSummary { get; set; } = string.Empty;
        [ObservableProperty] public partial string GenresText { get; set; } = string.Empty;
        [ObservableProperty] public partial string ReleaseDateText { get; set; } = string.Empty;
        [ObservableProperty] public partial string RecordLabelText { get; set; } = string.Empty;
        [ObservableProperty] public partial string CountryAreaText { get; set; } = string.Empty;
        [ObservableProperty] public partial string IsrcText { get; set; } = string.Empty;
        [ObservableProperty] public partial string CreditSourcesLabel { get; set; } = string.Empty;
        [ObservableProperty] public partial string GeniusUrl { get; set; } = string.Empty;

        [ObservableProperty] public partial MusicLyricsResult? Lyrics { get; set; }
        [ObservableProperty] public partial bool ShowSyncedLyrics { get; set; }

        [ObservableProperty] public partial MediaItem? LocalMatch { get; set; }
        [ObservableProperty] public partial List<MusicStreamingLink> StreamingLinks { get; set; } = new();

        [ObservableProperty] public partial bool IsSaved { get; set; }
        [ObservableProperty] public partial string SavedWatchlistCategory { get; set; } = string.Empty;

        public ObservableCollection<MusicApiTrack> TracklistItems { get; } = new();
        public ObservableCollection<MusicApiTrack> DiscographyAlbums { get; } = new();
        public ObservableCollection<MusicCreditPerson> Credits { get; } = new();
        public ObservableCollection<MusicApiTrack> SimilarArtists { get; } = new();
        public ObservableCollection<MusicApiTrack> MusicVideos { get; } = new();

        public StreamingMusicDetailsViewModel()
            : this(ResolveDefaultMusicApiService(), AppServices.StreamingLibrary)
        {
        }

        [ActivatorUtilitiesConstructor]
        public StreamingMusicDetailsViewModel(IMusicApiService musicApiService, IStreamingLibraryService streamingLibrary)
        {
            _musicApiService = musicApiService;
            _streamingLibrary = streamingLibrary;
        }

        private static IMusicApiService ResolveDefaultMusicApiService()
        {
            try { if (App.Services?.GetService(typeof(IMusicApiService)) is IMusicApiService svc) return svc; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new MusicApiService();
        }

        public async Task LoadDetailsAsync(MusicApiTrack seed, string region = "")
        {
            if (seed == null) return;

            long reqVer = Interlocked.Increment(ref _loadRequestVersion);
            CancelCtsOnly();
            var cts = new CancellationTokenSource();
            _loadCts = cts;

            string targetRegion = !string.IsNullOrWhiteSpace(region)
                ? RegionHelper.NormalizeIsoRegion(region)
                : await RegionHelper.GetCurrentRegionAsync().ConfigureAwait(false);

            if (reqVer != Volatile.Read(ref _loadRequestVersion)) return;

            DispatchUi(() =>
            {
                if (reqVer != Volatile.Read(ref _loadRequestVersion)) return;
                SelectedRegion = targetRegion;
                Details = seed;
                IsLoading = true;
                ErrorMessage = null;
                UpdateLibraryStatus();
            });

            try
            {
                var bundle = await _musicApiService.GetDetailsBundleAsync(seed, targetRegion, cts.Token).ConfigureAwait(false);
                if (reqVer != Volatile.Read(ref _loadRequestVersion) || cts.IsCancellationRequested) return;

                var links = await _musicApiService.GetStreamingLinksAsync(bundle.Item, targetRegion, cts.Token).ConfigureAwait(false);
                if (reqVer != Volatile.Read(ref _loadRequestVersion) || cts.IsCancellationRequested) return;

                DispatchUi(() =>
                {
                    if (reqVer != Volatile.Read(ref _loadRequestVersion) || cts.IsCancellationRequested) return;

                    Details = bundle.Item;
                    BioSummary = bundle.BioSummary ?? string.Empty;
                    GenresText = bundle.Genres.Count > 0 ? string.Join(" \u2022 ", bundle.Genres) : string.Empty;
                    ReleaseDateText = bundle.ReleaseDate ?? string.Empty;
                    RecordLabelText = bundle.RecordLabel ?? string.Empty;
                    CountryAreaText = !string.IsNullOrWhiteSpace(bundle.ActiveYears)
                        ? (!string.IsNullOrWhiteSpace(bundle.CountryArea) ? $"{bundle.CountryArea} \u2022 {bundle.ActiveYears}" : bundle.ActiveYears!)
                        : (bundle.CountryArea ?? string.Empty);
                    IsrcText = bundle.Item.Isrc ?? string.Empty;
                    CreditSourcesLabel = bundle.CreditSourcesLabel ?? string.Empty;
                    GeniusUrl = bundle.GeniusUrl ?? string.Empty;
                    Lyrics = bundle.Lyrics;
                    LocalMatch = bundle.LocalMatch;
                    StreamingLinks = links;

                    TracklistItems.Clear();
                    foreach (var t in bundle.Tracklist) TracklistItems.Add(t);

                    DiscographyAlbums.Clear();
                    foreach (var a in bundle.DiscographyAlbums) DiscographyAlbums.Add(a);

                    Credits.Clear();
                    foreach (var c in bundle.Credits) Credits.Add(c);

                    SimilarArtists.Clear();
                    foreach (var s in bundle.SimilarArtists) SimilarArtists.Add(s);

                    MusicVideos.Clear();
                    foreach (var v in bundle.MusicVideos) MusicVideos.Add(v);

                    UpdateLibraryStatus();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (reqVer == Volatile.Read(ref _loadRequestVersion))
                {
                    DispatchUi(() => ErrorMessage = ex.Message);
                }
            }
            finally
            {
                if (reqVer == Volatile.Read(ref _loadRequestVersion))
                {
                    DispatchUi(() => IsLoading = false);
                }
            }
        }

        private static void DispatchUi(Action action)
        {
            var dispatcher = (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
            if (!dispatcher.HasThreadAccess)
            {
                dispatcher.TryEnqueue(() => action());
            }
            else
            {
                action();
            }
        }

        public async Task ChangeRegionAsync(string newRegion)
        {
            if (Details == null || string.IsNullOrWhiteSpace(newRegion)) return;
            string normalized = RegionHelper.NormalizeIsoRegion(newRegion);
            try
            {
                var links = await _musicApiService.GetStreamingLinksAsync(Details, normalized, CancellationToken.None).ConfigureAwait(false);
                DispatchUi(() =>
                {
                    SelectedRegion = normalized;
                    StreamingLinks = links;
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicDetailsViewModel] ChangeRegionAsync error: {ex.Message}");
            }
        }

        public SavedStreamingItem? FindSavedItem()
        {
            if (Details == null || _streamingLibrary?.SavedItems == null) return null;

            string primaryId = !string.IsNullOrWhiteSpace(Details.Id) ? Details.Id : $"{Details.Name}|{Details.DisplayArtist}";
            return _streamingLibrary.SavedItems.Find(i =>
                i.Type == StreamingItemType.Music &&
                (string.Equals(i.Id, primaryId, StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrWhiteSpace(Details.Isrc) && string.Equals(i.Isrc, Details.Isrc, StringComparison.OrdinalIgnoreCase)) ||
                 (string.Equals(i.Title, Details.Name, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(i.Subtitle, Details.DisplayArtist, StringComparison.OrdinalIgnoreCase))));
        }

        public void UpdateLibraryStatus()
        {
            var saved = FindSavedItem();
            IsSaved = saved != null;
            SavedWatchlistCategory = saved?.Watchlist ?? string.Empty;
        }

        public void SaveToLibrary(string category)
        {
            if (Details == null || _streamingLibrary == null) return;

            var existing = FindSavedItem();
            if (existing != null)
            {
                existing.Watchlist = category;
                _streamingLibrary.Save();
            }
            else
            {
                var item = SavedStreamingItem.FromMusicApiTrack(Details);
                item.Watchlist = string.IsNullOrWhiteSpace(category) ? "Favorites" : category;
                _streamingLibrary.AddItem(item);
            }

            UpdateLibraryStatus();
            try
            {
                (App.Services?.GetService(typeof(StreamingMusicViewModel)) as StreamingMusicViewModel)?.RefreshLibraryTracks();
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        public void RemoveFromLibrary()
        {
            if (Details == null || _streamingLibrary == null) return;
            var existing = FindSavedItem();
            if (existing != null)
            {
                _streamingLibrary.RemoveItem(existing.Id, StreamingItemType.Music);
            }
            else if (!string.IsNullOrWhiteSpace(Details.Id))
            {
                _streamingLibrary.RemoveItem(Details.Id, StreamingItemType.Music);
            }

            UpdateLibraryStatus();
            try
            {
                (App.Services?.GetService(typeof(StreamingMusicViewModel)) as StreamingMusicViewModel)?.RefreshLibraryTracks();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void CancelCtsOnly()
        {
            try
            {
                _loadCts?.Cancel();
                _loadCts?.Dispose();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _loadCts = null;
        }

        public void CancelLoading()
        {
            Interlocked.Increment(ref _loadRequestVersion);
            CancelCtsOnly();
        }

        public void Cleanup()
        {
            CancelLoading();
            TracklistItems.Clear();
            DiscographyAlbums.Clear();
            Credits.Clear();
            SimilarArtists.Clear();
            MusicVideos.Clear();
            StreamingLinks = new List<MusicStreamingLink>();
            LocalMatch = null;
            Lyrics = null;
            CreditSourcesLabel = string.Empty;
            GeniusUrl = string.Empty;
            Details = null;
        }

        public void Dispose()
        {
            CancelLoading();
            GC.SuppressFinalize(this);
        }
    }
}
