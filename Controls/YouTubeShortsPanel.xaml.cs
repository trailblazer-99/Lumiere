using System;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace LumiereMediaPlayer.Controls;

public sealed partial class YouTubeShortsPanel : UserControl
{
    private YouTubeViewModel? _viewModel;
    private IntPtr _hostHwnd;
    private string? _loadedShortVideoId;
    private int _syncGen;
    private DateTimeOffset _lastWheelUtc = DateTimeOffset.MinValue;

    public event EventHandler? OpenInWebRequested;

    public YouTubeShortsPanel()
    {
        InitializeComponent();
        ShortsEmbedPlayer.SetCornerRadius(new CornerRadius(13));
    }

    public void SetHostWindowHandle(IntPtr hwnd)
    {
        _hostHwnd = hwnd;
        ShortsEmbedPlayer.SetHostWindowHandle(hwnd);
    }

    public void Attach(YouTubeViewModel viewModel)
    {
        _viewModel = viewModel;
        SyncCurrentShort();
    }

    public void Detach()
    {
        System.Threading.Interlocked.Increment(ref _syncGen);
        _loadedShortVideoId = null;
        ShortsEmbedPlayer.DisposePlayer();
        _viewModel = null;
    }

    public void SyncCurrentShort() => _ = SyncCurrentShortAsync();

    public async System.Threading.Tasks.Task SyncCurrentShortAsync()
    {
        try
        {
            YouTubeVideoItem? v = _viewModel?.CurrentShortVideo;
            if (v == null)
            {
                ShortTitleText.Text = "No Shorts loaded";
                ShortChannelText.Text = string.Empty;
                ShortStatsText.Text = string.Empty;
                ShortCounterText.Text = "0 / 0";
                ShortRateRow.Visibility = Visibility.Collapsed;
                return;
            }

            ShortTitleText.Text = v.Title;
            ShortChannelText.Text = v.ChannelTitle;
            ShortStatsText.Text = v.MetaLine;
            string source = _viewModel?.ShortsSourceLabel ?? string.Empty;
            ShortSourceText.Text = source;
            ShortSourceBadge.Visibility = string.IsNullOrWhiteSpace(source) ? Visibility.Collapsed : Visibility.Visible;
            ShortCounterText.Text = _viewModel != null && _viewModel.ShortsCount > 0
                ? $"{_viewModel.CurrentShortPosition} / {_viewModel.ShortsCount}"
                : "0 / 0";
            SyncShortSaveText(v);
            SyncShortRatingUi();
            if (_hostHwnd != IntPtr.Zero) ShortsEmbedPlayer.SetHostWindowHandle(_hostHwnd);

            if (_viewModel?.ActiveView == YouTubeNativeViewKind.Shorts && _viewModel.CurrentMode == Models.YouTubeViewMode.Native)
            {
                if (!string.Equals(_loadedShortVideoId, v.Id, StringComparison.Ordinal))
                {
                    int gen = System.Threading.Interlocked.Increment(ref _syncGen);
                    _loadedShortVideoId = v.Id;
                    if (ShortsEmbedPlayer.IsPlayerReady &&
                        await ShortsEmbedPlayer.TryLoadVideoInPlaceAsync(v.Id, 0, null))
                    {
                        return;
                    }
                    if (gen != System.Threading.Volatile.Read(ref _syncGen) ||
                        _viewModel == null ||
                        _viewModel.ActiveView != YouTubeNativeViewKind.Shorts ||
                        _viewModel.CurrentMode != Models.YouTubeViewMode.Native)
                    {
                        return;
                    }
                    await ShortsEmbedPlayer.LoadVideoAsync(
                        v.Id,
                        playlistId: null,
                        startSeconds: 0,
                        loop: true,
                        isDark: StreamingWebViewHelper.IsDarkTheme(),
                        ccForce: _viewModel.AlwaysShowCaptions,
                        ccLang: _viewModel.PreferredCaptionLang,
                        playbackRate: _viewModel.DefaultPlaybackRate);
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public void UpdateTheme(bool isDark)
    {
        RequestedTheme = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive
            ? ElementTheme.Default
            : (isDark ? ElementTheme.Dark : ElementTheme.Light);
        ShortsEmbedPlayer.UpdateTheme(isDark);
        SyncShortRatingUi();
    }

    public void Pause() => _ = ShortsEmbedPlayer.PauseAsync();

    public System.Threading.Tasks.Task PauseAndOccludeAsync() => ShortsEmbedPlayer.PauseAndOccludeAsync();

    public void PauseAndOcclude() => _ = ShortsEmbedPlayer.PauseAndOccludeAsync();

    public System.Threading.Tasks.Task ResumeFromOccludeAsync(bool occluded = false) => ShortsEmbedPlayer.ResumeFromOccludeAsync(occluded);

    public void ResumeFromOcclude(bool occluded = false) => _ = ShortsEmbedPlayer.ResumeFromOccludeAsync(occluded);

    public void SetOccluded(bool occluded) => ShortsEmbedPlayer.SetOccluded(occluded);

    public void ReleasePlayer()
    {
        System.Threading.Interlocked.Increment(ref _syncGen);
        _loadedShortVideoId = null;
        ShortsEmbedPlayer.DisposePlayer();
    }

    public void DisposePlayer() => Detach();

    public void AdjustHeight(double availableHeight)
    {
        if (availableHeight < 220) return;
        double h = Math.Clamp(availableHeight - 36, 202, 680);
        double w = Math.Clamp(Math.Round(h * 9.0 / 16.0), 202, 390);
        ShortsPlayerBorder.Height = h;
        ShortsPlayerBorder.Width = w;
    }

    private void OnPrevClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.MoveShort(-1);
        SyncCurrentShort();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.MoveShort(1);
        SyncCurrentShort();
    }

    private void OnDeckPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if ((DateTimeOffset.UtcNow - _lastWheelUtc).TotalMilliseconds < 450) return;
        int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (Math.Abs(delta) < 60) return;
        _lastWheelUtc = DateTimeOffset.UtcNow;
        _viewModel?.MoveShort(delta < 0 ? 1 : -1);
        SyncCurrentShort();
        e.Handled = true;
    }

    private void SyncShortSaveText(YouTubeVideoItem v)
    {
        bool saved = _viewModel?.LocalWatchLater.Any(w => string.Equals(w.Id, v.Id, StringComparison.Ordinal)) == true;
        ShortSaveBtn.Content = saved ? "Saved" : "Save to Watch Later";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ShortSaveBtn, saved ? "Saved to Watch Later — remove" : "Save Short to Watch Later");
    }

    public void SyncShortRatingUi()
    {
        bool show = _viewModel != null && _viewModel.IsSignedIn && _viewModel.HasWriteScope && _viewModel.CurrentShortVideo != null;
        ShortRateRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _viewModel == null) return;
        bool liked = string.Equals(_viewModel.CurrentShortRating, "like", StringComparison.OrdinalIgnoreCase);
        bool disliked = string.Equals(_viewModel.CurrentShortRating, "dislike", StringComparison.OrdinalIgnoreCase);
        ApplyRatingButtonState(ShortLikeBtn, liked, "Like Short", "Liked Short — remove like");
        ApplyRatingButtonState(ShortDislikeBtn, disliked, "Dislike Short", "Disliked Short — remove dislike");
    }

    private void ApplyRatingButtonState(Button btn, bool active, string inactiveName, string activeName)
    {
        if (active)
        {
            btn.Background = ResolveScopedBrush("YouTubeBrandBrush");
            btn.Foreground = ResolveScopedBrush("YouTubeBrandForegroundBrush");
            btn.BorderThickness = new Thickness(0);
        }
        else
        {
            btn.ClearValue(Control.BackgroundProperty);
            btn.ClearValue(Control.ForegroundProperty);
            btn.ClearValue(Control.BorderThicknessProperty);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, active ? activeName : inactiveName);
    }

    private Brush? ResolveScopedBrush(string key)
    {
        string dictKey = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive
            ? "HighContrast"
            : (ActualTheme == ElementTheme.Light ? "Light" : "Default");
        if (Resources.MergedDictionaries.Count > 0 &&
            Resources.MergedDictionaries[0].ThemeDictionaries.TryGetValue(dictKey, out object? dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out object? val) &&
            val is Brush b)
        {
            return b;
        }
        return Resources.TryGetValue(key, out object? fallback) && fallback is Brush fb ? fb : null;
    }

    private async void OnLikeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel == null) return;
            await _viewModel.RateShortAsync("like");
            SyncShortRatingUi();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnDislikeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel == null) return;
            await _viewModel.RateShortAsync("dislike");
            SyncShortRatingUi();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.CurrentShortVideo != null)
        {
            _viewModel.ToggleLocalWatchLater(_viewModel.CurrentShortVideo);
            SyncShortSaveText(_viewModel.CurrentShortVideo);
        }
    }

    private async void OnChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel?.CurrentShortVideo != null)
            {
                _ = ShortsEmbedPlayer.PauseAsync();
                await _viewModel.OpenChannelAsync(_viewModel.CurrentShortVideo.ChannelId);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.CurrentShortVideo != null &&
            Uri.TryCreate($"https://www.youtube.com/shorts/{_viewModel.CurrentShortVideo.Id}", UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnOpenInWebRequested(object? sender, EventArgs e) => OpenInWebRequested?.Invoke(this, EventArgs.Empty);
}
