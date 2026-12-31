using System;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace LumiereMediaPlayer.Controls;

public sealed partial class YouTubeSecondaryViewsPanel : UserControl
{
    private YouTubeViewModel? _viewModel;
    private bool _showingSubsChannels;

    public ContentPresenter ShortsSlot => ShortsSlotHost;

    public YouTubeSecondaryViewsPanel()
    {
        InitializeComponent();
    }

    public void Attach(YouTubeViewModel viewModel)
    {
        _viewModel = viewModel;
        SubsVideosRepeater.ItemsSource = viewModel.SubscriptionVideos;
        SubsChannelsRepeater.ItemsSource = viewModel.SubscriptionChannels;
        HistoryRepeater.ItemsSource = viewModel.LocalHistory;
        WatchLaterRepeater.ItemsSource = viewModel.LocalWatchLater;
        MyPlaylistsRepeater.ItemsSource = viewModel.MyPlaylists;
        ChannelVideosRepeater.ItemsSource = viewModel.ChannelVideos;
        ChannelPlaylistsRepeater.ItemsSource = viewModel.ChannelPlaylists;
        PlaylistVideosRepeater.ItemsSource = viewModel.PlaylistVideos;
        SyncActiveView();
    }

    public void Detach()
    {
        SubsVideosRepeater.ItemsSource = null;
        SubsChannelsRepeater.ItemsSource = null;
        HistoryRepeater.ItemsSource = null;
        WatchLaterRepeater.ItemsSource = null;
        MyPlaylistsRepeater.ItemsSource = null;
        ChannelVideosRepeater.ItemsSource = null;
        ChannelPlaylistsRepeater.ItemsSource = null;
        PlaylistVideosRepeater.ItemsSource = null;
        ChannelAvatarImg.Source = null;
        ChannelBannerImg.Source = null;
        _viewModel = null;
    }

    public void SyncActiveView()
    {
        if (_viewModel == null) return;
        YouTubeNativeViewKind view = _viewModel.ActiveView;
        SubscriptionsView.Visibility = view == YouTubeNativeViewKind.Subscriptions ? Visibility.Visible : Visibility.Collapsed;
        LibraryView.Visibility = view == YouTubeNativeViewKind.You ? Visibility.Visible : Visibility.Collapsed;
        ChannelView.Visibility = view == YouTubeNativeViewKind.Channel ? Visibility.Visible : Visibility.Collapsed;
        PlaylistView.Visibility = view == YouTubeNativeViewKind.Playlist ? Visibility.Visible : Visibility.Collapsed;
        ShortsSlotHost.Visibility = view == YouTubeNativeViewKind.Shorts ? Visibility.Visible : Visibility.Collapsed;

        switch (view)
        {
            case YouTubeNativeViewKind.Subscriptions:
                SubsNoticeText.Visibility = !_viewModel.IsSignedIn || _viewModel.SubscriptionChannels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                SubsNoticeText.Text = !_viewModel.IsSignedIn
                    ? "Sign in with Google OAuth inside YouTube Settings to unlock your Subscriptions feed."
                    : "No subscribed channel uploads loaded yet.";
                SyncSubsTabStyles();
                break;
            case YouTubeNativeViewKind.You:
                LikedVideosShortcutBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
                MyPlaylistsSection.Visibility = _viewModel.IsSignedIn && _viewModel.MyPlaylists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case YouTubeNativeViewKind.Channel:
                SyncChannelHeader();
                SyncChannelTabContent();
                break;
            case YouTubeNativeViewKind.Playlist:
                PlaylistTitleText.Text = _viewModel.CurrentPlaylist?.Title ?? "Playlist";
                PlaylistMetaText.Text = _viewModel.CurrentPlaylist?.ItemCountText ?? string.Empty;
                break;
        }
    }

    private void SyncSubsTabStyles()
    {
        SubsVideosRepeater.Visibility = !_showingSubsChannels ? Visibility.Visible : Visibility.Collapsed;
        SubsChannelsRepeater.Visibility = _showingSubsChannels ? Visibility.Visible : Visibility.Collapsed;
        SetChipActive(SubsVideosTabBtn, !_showingSubsChannels);
        SetChipActive(SubsChannelsTabBtn, _showingSubsChannels);
    }

    private void SyncChannelHeader()
    {
        YouTubeChannelItem? ch = _viewModel?.CurrentChannel;
        if (ch == null)
        {
            ChannelTitleText.Text = string.Empty;
            ChannelStatsText.Text = string.Empty;
            ChannelAboutText.Text = string.Empty;
            ChannelAvatarImg.Source = null;
            ChannelBannerImg.Source = null;
            ChannelBannerBorder.Visibility = Visibility.Collapsed;
            return;
        }
        ChannelTitleText.Text = ch.Title;
        ChannelStatsText.Text = string.Join(" · ", new[] { ch.Handle, ch.SubscriberCountText, ch.VideoCountText }.Where(s => !string.IsNullOrWhiteSpace(s)));
        ChannelSubscribeBtn.Content = ch.IsSubscribed ? "Subscribed" : "Subscribe";
        ChannelPinBtn.Content = _viewModel?.IsChannelPinned(ch.Id) == true ? "Pinned" : "Pin";
        ChannelAboutText.Text = string.IsNullOrWhiteSpace(ch.Description) ? "No channel description." : ch.Description;

        ChannelAvatarImg.Source = TwitchDecodedImageConverter.SharedYouTube.GetOrCreate(ch.AvatarUrl, 128, 128);

        var bannerBmp = TwitchDecodedImageConverter.SharedYouTube.GetOrCreate(ch.BannerUrl, 960, 0);
        ChannelBannerImg.Source = bannerBmp;
        ChannelBannerBorder.Visibility = bannerBmp != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncChannelTabContent()
    {
        YouTubeChannelTab tab = _viewModel?.ActiveChannelTab ?? YouTubeChannelTab.Videos;
        bool isVideoTab = tab is YouTubeChannelTab.Videos or YouTubeChannelTab.Shorts or YouTubeChannelTab.Live;
        ChannelVideosRepeater.Visibility = isVideoTab ? Visibility.Visible : Visibility.Collapsed;
        ChannelPlaylistsRepeater.Visibility = tab == YouTubeChannelTab.Playlists ? Visibility.Visible : Visibility.Collapsed;
        ChannelAboutCard.Visibility = tab == YouTubeChannelTab.About ? Visibility.Visible : Visibility.Collapsed;
        SyncChannelPaging();

        SetChipActive(ChTabVideos, tab == YouTubeChannelTab.Videos);
        SetChipActive(ChTabShorts, tab == YouTubeChannelTab.Shorts);
        SetChipActive(ChTabLive, tab == YouTubeChannelTab.Live);
        SetChipActive(ChTabPlaylists, tab == YouTubeChannelTab.Playlists);
        SetChipActive(ChTabAbout, tab == YouTubeChannelTab.About);
    }

    public void SyncChannelPaging()
    {
        if (_viewModel == null)
        {
            LoadMoreChannelBtn.Visibility = Visibility.Collapsed;
            return;
        }
        bool isVideoTab = _viewModel.ActiveChannelTab is YouTubeChannelTab.Videos or YouTubeChannelTab.Shorts or YouTubeChannelTab.Live;
        LoadMoreChannelBtn.Visibility = isVideoTab && _viewModel.HasMoreChannel ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnLoadMoreChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null) await _viewModel.LoadMoreChannelVideosAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    public void UpdateTheme(bool isDark)
    {
        RequestedTheme = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive
            ? ElementTheme.Default
            : (isDark ? ElementTheme.Dark : ElementTheme.Light);
        SyncSubsTabStyles();
        if (_viewModel != null)
        {
            SyncChannelTabContent();
        }
    }

    private void SetChipActive(Microsoft.UI.Xaml.Controls.Primitives.ToggleButton btn, bool active)
    {
        btn.IsChecked = active;
        string label = btn.Content?.ToString() ?? string.Empty;
        if (!string.IsNullOrEmpty(label))
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, active ? $"{label}, selected" : label);
        }
    }

    private void OnSubsVideosTabClick(object sender, RoutedEventArgs e) { _showingSubsChannels = false; SyncSubsTabStyles(); }
    private void OnSubsChannelsTabClick(object sender, RoutedEventArgs e) { _showingSubsChannels = true; SyncSubsTabStyles(); }

    private async void OnVideoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Button b && b.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                await _viewModel.OpenVideoAsync(id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnPlaylistVideoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Button b && b.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                await _viewModel.OpenVideoAsync(id, playlistId: _viewModel.CurrentPlaylist?.Id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnPlaylistPlayAllClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && _viewModel.PlaylistVideos.Count > 0)
            {
                await _viewModel.OpenVideoAsync(_viewModel.PlaylistVideos[0].Id, playlistId: _viewModel.CurrentPlaylist?.Id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Button b && b.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                await _viewModel.OpenChannelAsync(id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Button b && b.Tag is string id && !string.IsNullOrWhiteSpace(id))
            {
                await _viewModel.OpenPlaylistAsync(id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnLikedVideosClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null) await _viewModel.OpenPlaylistAsync("LL");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e) => _viewModel?.ClearLocalHistory();

    private async void OnChannelTabClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton b && b.Tag is string tag &&
                Enum.TryParse<YouTubeChannelTab>(tag, out var tab))
            {
                await _viewModel.LoadChannelTabAsync(tab);
                SyncChannelTabContent();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnChannelPinClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.CurrentChannel == null) return;
        bool pinned = _viewModel.TogglePinChannel(_viewModel.CurrentChannel.Id);
        ChannelPinBtn.Content = pinned ? "Pinned" : "Pin";
    }

    private async void OnRemovePlaylistItemClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null && sender is Button { Tag: YouTubeVideoItem item })
            {
                bool ok = await _viewModel.RemoveItemFromCurrentPlaylistAsync(item);
                if (!ok)
                {
                    _viewModel.AuthStatusText = "Sign in with Write scope on a playlist you own to remove items.";
                }
                else
                {
                    PlaylistMetaText.Text = _viewModel.CurrentPlaylist?.ItemCountText ?? string.Empty;
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async void OnChannelSubscribeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel != null)
            {
                await _viewModel.ToggleSubscribeCurrentChannelAsync();
                SyncChannelHeader();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnChannelOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.CurrentChannel != null &&
            Uri.TryCreate(_viewModel.CurrentChannel.ChannelUrl, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }
}
