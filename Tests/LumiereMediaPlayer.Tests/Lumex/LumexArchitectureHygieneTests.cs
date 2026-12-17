using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexArchitectureHygieneTests
{
    [TestMethod]
    public void LumexNavigation_PlacedBelowStreaming_AndNotPartOfStreamingSection()
    {
        string root = GetProjectRoot();
        string mainXaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));

        int streamingCloseIdx = mainXaml.IndexOf("x:Name=\"StreamingNavItem\"", StringComparison.Ordinal);
        int lumexIdx = mainXaml.IndexOf("x:Name=\"NavLumexItem\"", StringComparison.Ordinal);
        int footerIdx = mainXaml.IndexOf("<NavigationView.FooterMenuItems>", StringComparison.Ordinal);

        Assert.IsTrue(streamingCloseIdx > 0, "StreamingNavItem must exist in MainWindow.xaml");
        Assert.IsTrue(lumexIdx > streamingCloseIdx, "NavLumexItem must appear below StreamingNavItem.");
        Assert.IsTrue(footerIdx > lumexIdx, "NavLumexItem must remain inside NavigationView.MenuItems before FooterMenuItems.");

        // Ensure NavLumexItem is outside StreamingNavItem.MenuItems
        int streamingEndIdx = mainXaml.IndexOf("</NavigationViewItem.MenuItems>", streamingCloseIdx, StringComparison.Ordinal);
        Assert.IsTrue(lumexIdx > streamingEndIdx, "NavLumexItem must NOT be nested inside StreamingNavItem.MenuItems.");

        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(LumexPage)), "LumexPage must NOT be treated as a Streaming section.");
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Lumex), "PageKeys.Lumex must NOT be treated as a Streaming section.");
    }

    [TestMethod]
    public void LumexViewModels_ImplementIDisposable_AndManifestDeclaresP2pNetworkCapabilities()
    {
        Assert.IsTrue(typeof(IDisposable).IsAssignableFrom(typeof(LumexViewModel)));
        Assert.IsTrue(typeof(IDisposable).IsAssignableFrom(typeof(LumexTelemetryOverlayViewModel)));

        string root = GetProjectRoot();
        string manifest = File.ReadAllText(Path.Combine(root, "Package.appxmanifest"));
        Assert.IsTrue(manifest.Contains("Name=\"internetClientServer\""), "Package.appxmanifest must declare internetClientServer.");
        Assert.IsTrue(manifest.Contains("Name=\"privateNetworkClientServer\""), "Package.appxmanifest must declare privateNetworkClientServer.");

        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.IsTrue(mainCs.Contains("HasActiveConnectionsOrStreams") && mainCs.Contains("PromptCloseWithActivePeersAsync"),
            "MainWindow.OnWindowClosing must prompt before closing when Lumex peers/streams are active.");

        string lumexXaml = File.ReadAllText(Path.Combine(root, "Pages", "LumexPage.xaml"));
        Assert.IsFalse(lumexXaml.Contains("<RadioButton") && lumexXaml.Contains("DefaultButtonStyle"),
            "LumexPage.xaml must never apply Button-targeted styles to RadioButton controls.");
        Assert.IsTrue(lumexXaml.Contains("Text=\"Peer-to-peer media Server\""),
            "LumexPage.xaml must display 'Peer-to-peer media Server' subtitle under Lumex.");
        Assert.IsFalse(lumexXaml.Contains("HardwareEncoderLabel"),
            "LumexPage.xaml must not show the 'Native MF...' hardware encoder banner text.");
        Assert.IsTrue(lumexXaml.Contains("PillAutoSuggestBoxStyle"),
            "LumexPage.xaml must style search using Lumiere's PillAutoSuggestBoxStyle.");
        Assert.IsFalse(lumexXaml.Contains("ShowOnlineOnly") || lumexXaml.Contains("ShowHdrOnly"),
            "LumexPage.xaml must keep search clean without ShowOnlineOnly/ShowHdrOnly chips beside it.");
        Assert.IsTrue(lumexXaml.Contains("<controls:MediaCard")
            && lumexXaml.Contains("PosterUrl=\"{x:Bind PosterUrl, Mode=OneWay}\"")
            && lumexXaml.Contains("BackdropUrl=\"{x:Bind BackdropUrl, Mode=OneWay}\"")
            && lumexXaml.Contains("LogoUrl=\"{x:Bind LogoUrl, Mode=OneWay}\""),
            "LumexPage.xaml pooled library must use MediaCard with poster, backdrop, and title logo parity.");
        Assert.IsTrue(lumexXaml.Contains("x:Name=\"HostPerformanceButton\"") && lumexXaml.Contains("x:Name=\"HostPerformanceFlyout\""),
            "LumexPage.xaml must include the host live stream performance button and telemetry flyout.");
        Assert.IsTrue(lumexXaml.Contains("Click=\"OnRemovePooledItemClick\""),
            "LumexPage.xaml must let users remove videos directly from the Lumex home page.");

        string lumexPageCs = File.ReadAllText(Path.Combine(root, "Pages", "LumexPage.xaml.cs"));
        Assert.IsTrue(lumexPageCs.Contains("UpdateCardOrientationLayout") && lumexPageCs.Contains("OnPooledCardRightTapped"),
            "LumexPage.xaml.cs must mirror Home/Video card orientation sizing and right-click context actions.");

        string transportBarXaml = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml"));
        int lumexBtnIdx = transportBarXaml.IndexOf("x:Name=\"LumexStreamButton\"", StringComparison.Ordinal);
        Assert.IsTrue(lumexBtnIdx > 0, "LumexStreamButton must exist in TransportBar.xaml.");
        int lumexBtnEndIdx = transportBarXaml.IndexOf(">", lumexBtnIdx, StringComparison.Ordinal);
        string lumexBtnTag = transportBarXaml[lumexBtnIdx..lumexBtnEndIdx];
        Assert.IsTrue(lumexBtnTag.Contains("TransportIconButtonStyle"),
            "LumexStreamButton must use TransportIconButtonStyle to match all sibling transport controls.");

        string playbackSessionCs = File.ReadAllText(Path.Combine(root, "Services", "PlaybackSession.cs"));
        Assert.IsTrue(playbackSessionCs.Contains("AdaptiveMediaSource.CreateFromUriAsync"),
            "PlaybackSession must load Lumex .m3u8 variable/hybrid streams via AdaptiveMediaSource so WMF does not fail with 0xC00D36CB.");

        string lumexSettingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "LumexSettingsPage.xaml"));
        Assert.IsTrue(lumexSettingsXaml.Contains("HardwareEncoderLabel"),
            "LumexSettingsPage.xaml (+1 settings page) must host hardware encoder diagnostics.");
        Assert.IsTrue(lumexSettingsXaml.Contains("HorizontalContentAlignment=\"Stretch\""),
            "LumexSettingsPage.xaml ScrollViewer must stretch content cleanly without offset or clipping.");
        Assert.IsFalse(lumexSettingsXaml.Contains("MaxWidth=\"1040\""),
            "LumexSettingsPage.xaml PageContent must stretch full width without artificial MaxWidth side gap.");
        Assert.IsTrue(lumexXaml.Contains("HorizontalContentAlignment=\"Stretch\""),
            "LumexPage.xaml ScrollViewer must stretch content cleanly across the viewport.");

        string videoPageXaml = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml"));
        Assert.IsTrue(videoPageXaml.Contains("x:Name=\"LumexPlayerHudBar\"") && videoPageXaml.Contains("x:Name=\"LumexPoolQueueListView\""),
            "VideoPage.xaml must wire LumexPlayerHudBar and LumexPoolQueueListView for peer playback.");
        Assert.IsTrue(videoPageXaml.Contains("helpers:ImageBindHelper.SafeUrl=\"{x:Bind PosterUrl}\""),
            "VideoPage.xaml LumexPoolQueueListView must display peer video posters.");

        string mediaCardXaml = File.ReadAllText(Path.Combine(root, "Controls", "MediaCard.xaml"));
        Assert.IsTrue(mediaCardXaml.Contains("LumexBadgeBorder") && mediaCardXaml.Contains("Text=\"Lumex\""),
            "MediaCard.xaml must display a 'Lumex' badge for Lumex P2P posters.");

        string hoverXaml = File.ReadAllText(Path.Combine(root, "Controls", "VideoHoverPreviewHost.xaml"));
        Assert.IsTrue(hoverXaml.Contains("LumexBadgeBorder") && hoverXaml.Contains("Text=\"Lumex\""),
            "VideoHoverPreviewHost.xaml must display the matching 'Lumex' badge.");
    }

    [TestMethod]
    public void MediaItem_LumexIdentityKey_MatchesAcrossQualitiesAndPorts()
    {
        var mediaGuid = Guid.NewGuid();
        const string peerId = "peer1234abcd";

        var item4k = new MediaItem
        {
            Id = $"lumex:{peerId}:{mediaGuid:N}",
            Title = "Dune Part Two",
            Artist = "Lumex • HostPC",
            Album = "Lumex P2P",
            SourcePath = "http://127.0.0.1:51001/lumex/stream?token=aaa",
            Kind = MediaKind.Video,
            Resolution = "3840x2160",
            FileSize = 15_000_000_000,
            LumexPeerId = peerId,
            LumexVirtualMediaId = mediaGuid
        };

        var item1080p = new MediaItem
        {
            Id = $"lumex:{peerId}:{mediaGuid:N}",
            Title = "Dune Part Two",
            Artist = "Lumex • HostPC",
            Album = "Lumex P2P",
            SourcePath = "http://127.0.0.1:51002/lumex/stream?token=bbb",
            Kind = MediaKind.Video,
            Resolution = "1920x1080",
            FileSize = 15_000_000_000,
            LumexPeerId = peerId,
            LumexVirtualMediaId = mediaGuid
        };

        Assert.IsTrue(item4k.IsLumexStream);
        Assert.AreEqual(item4k, item1080p);
        Assert.AreEqual(item4k.GetHashCode(), item1080p.GetHashCode());
    }

    [TestMethod]
    public async Task HistoryService_DeduplicatesLumexQualitySwitches_PreservesPoster_AndCollapsesLegacyDuplicates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_hist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string historyPath = Path.Combine(tempDir, "playback_history.json");

        try
        {
            var svc = new HistoryService(historyPath);
            var mediaGuid = Guid.NewGuid();
            const string peerId = "hostpeer9999";

            // 1. Initial direct 4K stream gets TMDB artwork
            var initialItem = new MediaItem
            {
                Id = $"lumex:{peerId}:{mediaGuid:N}",
                Title = "Blade Runner 2049",
                Artist = "Lumex • HostPC",
                Album = "Lumex P2P",
                SourcePath = "http://127.0.0.1:50001/lumex/stream?token=session1",
                Kind = MediaKind.Video,
                Resolution = "3840x2160",
                PosterUrl = "https://image.tmdb.org/t/p/w500/poster.jpg",
                ReleaseYear = "2017",
                LumexPeerId = peerId,
                LumexVirtualMediaId = mediaGuid
            };
            await svc.AddToHistoryAsync(initialItem);

            // 2. Viewer switches to 1080p Balanced (new ephemeral session URI)
            var switch1080 = new MediaItem
            {
                Id = $"lumex:{peerId}:{mediaGuid:N}",
                Title = "Blade Runner 2049",
                Artist = "Lumex • HostPC",
                Album = "Lumex P2P",
                SourcePath = "http://127.0.0.1:50001/lumex/stream?token=session2",
                Kind = MediaKind.Video,
                Resolution = "1920x1080",
                LumexPeerId = peerId,
                LumexVirtualMediaId = mediaGuid
            };
            await svc.AddToHistoryAsync(switch1080);

            // 3. Viewer ABR drops to 720p (new port + token)
            var switch720 = new MediaItem
            {
                Id = $"lumex:{peerId}:{mediaGuid:N}",
                Title = "Blade Runner 2049",
                Artist = "Lumex • HostPC",
                Album = "Lumex P2P",
                SourcePath = "http://127.0.0.1:50099/lumex/stream?token=session3",
                Kind = MediaKind.Video,
                Resolution = "1280x720",
                LumexPeerId = peerId,
                LumexVirtualMediaId = mediaGuid
            };
            await svc.AddToHistoryAsync(switch720);

            Assert.AreEqual(1, svc.RecentlyPlayed.Count, "Switching stream qualities must leave exactly ONE Home poster.");
            Assert.IsTrue(svc.RecentlyPlayed[0].IsLumexStream);
            Assert.AreEqual("https://image.tmdb.org/t/p/w500/poster.jpg", svc.RecentlyPlayed[0].PosterUrl, "TMDB poster artwork must be preserved across quality switches.");
            Assert.AreEqual("2017", svc.RecentlyPlayed[0].ReleaseYear);

            // 4. Verify legacy pre-fix duplicate entries collapse on LoadHistoryAsync
            var legacyDuplicates = new[]
            {
                new MediaItem
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = "Interstellar",
                    Artist = "Lumex • HostPC • 1080p High",
                    Album = "Lumex P2P",
                    SourcePath = "http://127.0.0.1:41001/lumex/stream?token=old1",
                    Kind = MediaKind.Video,
                    FileSize = 9_000_000_000
                },
                new MediaItem
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = "Interstellar",
                    Artist = "Lumex • HostPC • 720p",
                    Album = "Lumex P2P",
                    SourcePath = "http://127.0.0.1:41002/lumex/stream?token=old2",
                    Kind = MediaKind.Video,
                    FileSize = 9_000_000_000,
                    PosterUrl = "https://image.tmdb.org/t/p/w500/interstellar.jpg"
                }
            };
            await File.WriteAllTextAsync(historyPath, System.Text.Json.JsonSerializer.Serialize(legacyDuplicates));

            var reloadedSvc = new HistoryService(historyPath);
            await reloadedSvc.LoadHistoryAsync();
            Assert.AreEqual(1, reloadedSvc.RecentlyPlayed.Count, "Legacy duplicate Lumex quality posters must collapse to one item on load.");
            Assert.AreEqual("https://image.tmdb.org/t/p/w500/interstellar.jpg", reloadedSvc.RecentlyPlayed[0].PosterUrl);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task LumexLocalShareProvider_OnlyPoolsExplicitlyAddedVideos()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_shares_{Guid.NewGuid():N}");
        string storeDir = Path.Combine(tempDir, "store");
        string mediaDir = Path.Combine(tempDir, "media");
        Directory.CreateDirectory(storeDir);
        Directory.CreateDirectory(mediaDir);

        string videoPath = Path.Combine(mediaDir, "shared_movie.mkv");
        string audioPath = Path.Combine(mediaDir, "ignored_song.mp3");
        await File.WriteAllBytesAsync(videoPath, new byte[1024]);
        await File.WriteAllBytesAsync(audioPath, new byte[1024]);

        try
        {
            var guard = new Lumiere.Infrastructure.Streaming.Storage.CanonicalShareGuard();
            var provider = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guard, storeDir);
            await provider.LoadAndIndexSharesAsync();

            // Initially empty — never sweeps unrelated local library videos
            Assert.AreEqual(0, provider.GetLocalPoolableLibraryItems().Count);

            await provider.AddSharedFolderAsync(mediaDir);
            var pooled = provider.GetLocalPoolableLibraryItems();
            Assert.AreEqual(1, pooled.Count);
            Assert.AreEqual("shared_movie", pooled[0].Title);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async System.Threading.Tasks.Task LumexLocalShareProvider_RemovesSingleVideoFromFilesAndFolders()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_rm_{Guid.NewGuid():N}");
        string storeDir = Path.Combine(tempDir, "store");
        string folderA = Path.Combine(tempDir, "FolderA");
        string looseDir = Path.Combine(tempDir, "Loose");
        Directory.CreateDirectory(storeDir);
        Directory.CreateDirectory(folderA);
        Directory.CreateDirectory(looseDir);

        string folderVid1 = Path.Combine(folderA, "movie_one.mkv");
        string folderVid2 = Path.Combine(folderA, "movie_two.mp4");
        string looseVid1 = Path.Combine(looseDir, "clip_a.mp4");
        string looseVid2 = Path.Combine(looseDir, "clip_b.mp4");
        await File.WriteAllBytesAsync(folderVid1, new byte[2048]);
        await File.WriteAllBytesAsync(folderVid2, new byte[2048]);
        await File.WriteAllBytesAsync(looseVid1, new byte[2048]);
        await File.WriteAllBytesAsync(looseVid2, new byte[2048]);

        try
        {
            var guard = new Lumiere.Infrastructure.Streaming.Storage.CanonicalShareGuard();
            var provider = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guard, storeDir);
            await provider.LoadAndIndexSharesAsync();

            await provider.AddSharedFolderAsync(folderA);
            await provider.AddSharedFilesAsync([
                new LumiereMediaPlayer.Services.PickedMediaFile(looseVid1, "clip_a", ".mp4", 2048, DateTimeOffset.UtcNow),
                new LumiereMediaPlayer.Services.PickedMediaFile(looseVid2, "clip_b", ".mp4", 2048, DateTimeOffset.UtcNow)
            ]);

            var all = provider.GetLocalPoolableLibraryItems();
            Assert.AreEqual(4, all.Count);

            var looseToRemove = all.Single(i => i.Title == "clip_a");
            var folderToRemove = all.Single(i => i.Title == "movie_one");

            Assert.IsTrue(await provider.RemoveLocalMediaAsync(looseToRemove.VirtualMediaId));
            Assert.IsTrue(await provider.RemoveLocalMediaAsync(folderToRemove.VirtualMediaId));

            var remaining = provider.GetLocalPoolableLibraryItems().Select(i => i.Title).ToHashSet();
            Assert.AreEqual(2, remaining.Count);
            Assert.IsTrue(remaining.Contains("movie_two"));
            Assert.IsTrue(remaining.Contains("clip_b"));
            Assert.IsFalse(remaining.Contains("clip_a"));
            Assert.IsFalse(remaining.Contains("movie_one"));

            // Reload from disk to confirm single-video removal & folder exclusion persist across restarts.
            var guardReloaded = new Lumiere.Infrastructure.Streaming.Storage.CanonicalShareGuard();
            var reloaded = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guardReloaded, storeDir);
            await reloaded.LoadAndIndexSharesAsync();

            var reloadedTitles = reloaded.GetLocalPoolableLibraryItems().Select(i => i.Title).ToHashSet();
            Assert.AreEqual(2, reloadedTitles.Count);
            Assert.IsTrue(reloadedTitles.Contains("movie_two"));
            Assert.IsTrue(reloadedTitles.Contains("clip_b"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void PooledItemCardModel_ConstructsWithUrlsWithoutNullRef_AndSyncsDisplayMedia()
    {
        var item = new Lumiere.Domain.Streaming.Models.VirtualMediaItem(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Inception",
            null,
            null,
            null,
            2_500_000_000,
            TimeSpan.FromMinutes(148),
            ".mkv",
            "hevc",
            "aac",
            12_000_000,
            1920,
            1080,
            23.976,
            "HDR10",
            null,
            [],
            [],
            DateTimeOffset.UtcNow,
            BackdropUrl: "https://image.tmdb.org/t/p/w1280/backdrop.jpg",
            LogoUrl: "https://image.tmdb.org/t/p/w500/logo.png",
            ReleaseYear: "2010");

        var source = new Lumiere.Domain.Streaming.Policies.PooledMediaSource(
            new Lumiere.Domain.Streaming.Models.PeerId("aaaa"),
            "HostPC",
            IsLocal: true,
            IsOnline: true,
            Lumiere.Domain.Streaming.Models.TransportLinkType.LocalHost,
            item);

        var entry = new Lumiere.Domain.Streaming.Policies.PooledMediaEntry("inception-2010", item, [source]);

        var card = new PooledItemCardModel(
            entry,
            item.Title,
            "2010 • 1080p • 2.33 GB",
            "Your Share",
            "1080p",
            "HDR10",
            "Local",
            "2.33 GB",
            isOnline: true,
            isLocalOnly: true,
            canRemoveLocal: true,
            item.VirtualMediaId,
            posterUrl: "https://image.tmdb.org/t/p/w500/poster.jpg",
            backdropUrl: item.BackdropUrl,
            logoUrl: item.LogoUrl,
            releaseYear: item.ReleaseYear);

        Assert.IsNotNull(card.DisplayMedia);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/poster.jpg", card.DisplayMedia.PosterUrl);
        Assert.AreEqual("https://image.tmdb.org/t/p/w1280/backdrop.jpg", card.DisplayMedia.BackdropUrl);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/logo.png", card.DisplayMedia.LogoUrl);

        card.PosterUrl = "C:\\cache\\poster.jpg";
        Assert.AreEqual("C:\\cache\\poster.jpg", card.DisplayMedia.PosterUrl);
    }

    [TestMethod]
    public void LumexPages_CacheAndDetachRepeaters_AndViewModelReconcilesInPlaceWithoutReset()
    {
        string root = GetProjectRoot();

        string lumexPageCs = File.ReadAllText(Path.Combine(root, "Pages", "LumexPage.xaml.cs"));
        Assert.IsTrue(lumexPageCs.Contains("NavigationCacheMode") && lumexPageCs.Contains("DetachRepeaters"),
            "LumexPage must cache navigation state and detach ItemsRepeaters on unload so background updates never hit detached repeaters.");

        string lumexSettingsCs = File.ReadAllText(Path.Combine(root, "Pages", "LumexSettingsPage.xaml.cs"));
        Assert.IsTrue(lumexSettingsCs.Contains("NavigationCacheMode") && lumexSettingsCs.Contains("DetachRepeaters"),
            "LumexSettingsPage must cache navigation state and detach ItemsRepeaters on unload.");

        string dispatcherCs = File.ReadAllText(Path.Combine(root, "Services", "UiDispatcherQueue.cs"));
        Assert.IsTrue(dispatcherCs.Contains("ExecuteSafe"),
            "UiDispatcherQueue.TryEnqueue must guard against unhandled UI exceptions reaching CoreMessagingXP fail-fast.");

        string vmCs = File.ReadAllText(Path.Combine(root, "ViewModels", "Lumex", "LumexViewModel.cs"));
        Assert.IsFalse(vmCs.Contains("FilteredPooledItems.Clear(")
            || vmCs.Contains("ShareRoots.Clear(")
            || vmCs.Contains("TrustedPeers.Clear(")
            || vmCs.Contains("ActiveViewers.Clear("),
            "LumexViewModel must reconcile UI collections in place without destructive .Clear() resets.");
        Assert.IsTrue(vmCs.Contains("UpdateInPlace(") && vmCs.Contains("ReconcileCollectionByEquality"),
            "LumexViewModel must reconcile pooled cards and record lists in place.");
    }

    [TestMethod]
    public void PooledItemCardModel_UpdateFrom_PreservesReferenceAndUpdatesFieldsAndDisplayMedia()
    {
        var mediaGuid = Guid.NewGuid();
        var item = new Lumiere.Domain.Streaming.Models.VirtualMediaItem(
            mediaGuid,
            Guid.NewGuid(),
            "The Odyssey",
            null,
            null,
            null,
            30_000_000_000,
            TimeSpan.FromMinutes(150),
            ".mkv",
            "hevc",
            "eac3",
            18_000_000,
            3840,
            2160,
            23.976,
            "HDR10",
            null,
            [],
            [],
            DateTimeOffset.UtcNow);

        var offlineSource = new Lumiere.Domain.Streaming.Policies.PooledMediaSource(
            new Lumiere.Domain.Streaming.Models.PeerId("peer1"),
            "GOURAV-HP",
            IsLocal: false,
            IsOnline: false,
            Lumiere.Domain.Streaming.Models.TransportLinkType.Offline,
            item);

        var entryOffline = new Lumiere.Domain.Streaming.Policies.PooledMediaEntry("odyssey-2026", item, [offlineSource]);
        var card = new PooledItemCardModel(
            entryOffline,
            "The Odyssey",
            "Offline • 4K UHD",
            "GOURAV-HP",
            "4K UHD",
            "HDR10",
            "Offline",
            "27.94 GB",
            isOnline: false,
            isLocalOnly: false,
            canRemoveLocal: false,
            Guid.Empty,
            posterUrl: null);

        var displayRef = card.DisplayMedia;

        var onlineSource = offlineSource with
        {
            IsOnline = true,
            LinkType = Lumiere.Domain.Streaming.Models.TransportLinkType.LanDirect
        };
        var entryOnline = new Lumiere.Domain.Streaming.Policies.PooledMediaEntry("odyssey-2026", item, [onlineSource]);

        card.UpdateFrom(
            entryOnline,
            "The Odyssey",
            "2026 • 4K UHD",
            "GOURAV-HP",
            "4K UHD",
            "HDR10",
            "LAN Direct",
            "27.94 GB",
            isOnline: true,
            isLocalOnly: false,
            canRemoveLocal: true,
            mediaGuid,
            posterUrl: "C:\\posters\\odyssey.jpg",
            backdropUrl: "C:\\backdrops\\odyssey.jpg",
            logoUrl: "C:\\logos\\odyssey.png",
            releaseYear: "2026");

        Assert.AreSame(displayRef, card.DisplayMedia);
        Assert.IsTrue(card.IsOnline);
        Assert.IsTrue(card.CanRemoveLocal);
        Assert.AreEqual("2026 • 4K UHD", card.Subtitle);
        Assert.AreEqual("LAN Direct", card.LinkBadge);
        Assert.AreEqual("C:\\posters\\odyssey.jpg", card.DisplayMedia.PosterUrl);
        Assert.AreEqual("2026", card.DisplayMedia.ReleaseYear);
    }

    private static string GetProjectRoot()
    {
        var currentDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (currentDir != null)
        {
            if (File.Exists(Path.Combine(currentDir.FullName, "LumiereMediaPlayer.csproj")))
            {
                return currentDir.FullName;
            }
            currentDir = currentDir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate LumiereMediaPlayer.csproj directory.");
    }
}
