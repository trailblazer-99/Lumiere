using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Media.Editing;
using Microsoft.UI.Xaml.Media.Imaging;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TransportBar : UserControl
{
    #region Scrubber Fields and State

    private bool _isSeeking;
    private bool _isProgrammaticChange;
    private DispatcherQueueTimer? _scrubThrottleTimer;
    private double _pendingScrubValue;

    private PointerEventHandler? _progressPointerEnteredHandler;
    private PointerEventHandler? _progressPointerMovedHandler;
    private PointerEventHandler? _progressPointerExitedHandler;
    private PointerEventHandler? _progressPointerPressedHandler;
    private PointerEventHandler? _progressPointerReleasedHandler;
    private PointerEventHandler? _progressPointerCaptureLostHandler;
    private PointerEventHandler? _progressPointerCanceledHandler;

    private double? _pendingThumbnailSeconds;
    private double _activeHoverSeconds = -1;
    private bool _isThumbnailWorkerRunning;
    private DateTime _lastThumbnailDecodeUtc = DateTime.MinValue;
    private bool _hoverPopupStyleDirty = true;
    private bool _lastHoverPopupFullscreen;
    private FullscreenControlsScheme _lastHoverPopupScheme;
    private AppThemeBackdrop _lastHoverPopupBackdrop;
    private ElementTheme _lastHoverPopupTheme;
    private double _lastHoverPopupOffsetX = double.NaN;
    private bool _lastHoverThumbnailMode;

    #endregion

    #region Scrubber Initialization and Chapter Markers

    private void InitializeScrubber()
    {
        _scrubThrottleTimer = DispatcherQueue.CreateTimer();
        _scrubThrottleTimer.Interval = TimeSpan.FromMilliseconds(33);
        _scrubThrottleTimer.Tick += (s, e) =>
        {
            _scrubThrottleTimer.Stop();
            if (_isSeeking) ScrubbingPositionChanged?.Invoke(this, _pendingScrubValue);
        };

        RegisterProgressSliderPointerHandlers();
    }

    /// <summary>
    /// Synchronizes chapter marker indicators along the scrubber timeline for the current media item.
    /// </summary>
    public void UpdateChapterMarkers()
    {
        // Reserved for timeline chapter marker synchronization
    }

    #endregion

    private void RegisterProgressSliderPointerHandlers()
    {
        if (ProgressSlider == null || _progressPointerEnteredHandler != null) return;

        _progressPointerEnteredHandler = new PointerEventHandler(OnProgressSliderPointerEntered);
        _progressPointerMovedHandler = new PointerEventHandler(OnProgressSliderPointerMoved);
        _progressPointerExitedHandler = new PointerEventHandler(OnProgressSliderPointerExited);
        _progressPointerPressedHandler = new PointerEventHandler(OnProgressPointerCapture);
        _progressPointerReleasedHandler = new PointerEventHandler(OnProgressPointerReleased);
        _progressPointerCaptureLostHandler = new PointerEventHandler(OnProgressPointerReleased);
        _progressPointerCanceledHandler = new PointerEventHandler(OnProgressPointerReleased);

        ProgressSlider.AddHandler(UIElement.PointerEnteredEvent, _progressPointerEnteredHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerMovedEvent, _progressPointerMovedHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerExitedEvent, _progressPointerExitedHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerPressedEvent, _progressPointerPressedHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerReleasedEvent, _progressPointerReleasedHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerCaptureLostEvent, _progressPointerCaptureLostHandler, true);
        ProgressSlider.AddHandler(UIElement.PointerCanceledEvent, _progressPointerCanceledHandler, true);
    }

    private void UnregisterProgressSliderPointerHandlers()
    {
        if (ProgressSlider == null) return;

        if (_progressPointerEnteredHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerEnteredEvent, _progressPointerEnteredHandler);
            _progressPointerEnteredHandler = null;
        }
        if (_progressPointerMovedHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerMovedEvent, _progressPointerMovedHandler);
            _progressPointerMovedHandler = null;
        }
        if (_progressPointerExitedHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerExitedEvent, _progressPointerExitedHandler);
            _progressPointerExitedHandler = null;
        }
        if (_progressPointerPressedHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerPressedEvent, _progressPointerPressedHandler);
            _progressPointerPressedHandler = null;
        }
        if (_progressPointerReleasedHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerReleasedEvent, _progressPointerReleasedHandler);
            _progressPointerReleasedHandler = null;
        }
        if (_progressPointerCaptureLostHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerCaptureLostEvent, _progressPointerCaptureLostHandler);
            _progressPointerCaptureLostHandler = null;
        }
        if (_progressPointerCanceledHandler != null)
        {
            ProgressSlider.RemoveHandler(UIElement.PointerCanceledEvent, _progressPointerCanceledHandler);
            _progressPointerCanceledHandler = null;
        }
    }


    public void UpdateThumbVisibility(bool animate = true)
    {
        if (ProgressSlider == null) return;
        bool hasTrack = CurrentTrack != null && (CurrentTrack.Duration.TotalSeconds > 0 || IsPlaying);
        SliderHelper.SetThumbVisibility(ProgressSlider, hasTrack, animate);
    }

    private void UpdatePosition()
    {
        // CRITICAL FIX: Only update the slider if the user isn't currently dragging it
        if (!_isSeeking && ProgressSlider.IsEnabled)
        {
            _isProgrammaticChange = true;
            ProgressSlider.Value = Position;
            _isProgrammaticChange = false;
        }
        ElapsedTimeText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(Position));
    }


    // --- Slider Dragging Logic ---

    private void OnProgressSliderPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var slider = ProgressSlider;
            if (slider == null || slider.ActualWidth <= 0) return;
            var playback = AppServices.PlaybackViewModel;
            if (playback?.CurrentTrack == null) return;

            var targetXamlRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
            if (targetXamlRoot != null && HoverPreviewPopup != null && HoverPreviewPopup.XamlRoot != targetXamlRoot)
            {
                HoverPreviewPopup.XamlRoot = targetXamlRoot;
            }

            if (!_isSeeking)
            {
                var pt = e.GetCurrentPoint(slider);
                double trackTravel = Math.Max(1.0, slider.ActualWidth - 20.0);
                double percent = Math.Clamp((pt.Position.X - 10.0) / trackTravel, 0.0, 1.0);
                double totalSeconds = slider.Maximum > 0 ? slider.Maximum : (playback.CurrentTrack.Duration.TotalSeconds > 0 ? playback.CurrentTrack.Duration.TotalSeconds : 100.0);
                UpdateSeekPreview(totalSeconds * percent, isDragging: false, pointerX: pt.Position.X);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnProgressSliderPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking && HoverPreviewPopup != null)
        {
            HoverPreviewPopup.IsOpen = false;
            UpdateHoverPreviewLumenHost(false);
            _pendingThumbnailSeconds = null;
            _activeHoverSeconds = -1;
            if (HoverThumbnailImage != null) HoverThumbnailImage.Source = null;
            if (HoverThumbnailBorder != null) HoverThumbnailBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnProgressPointerCapture(object sender, PointerRoutedEventArgs e)
    {
        var track = CurrentTrack ?? AppServices.PlaybackViewModel?.CurrentTrack;
        if (track is null)
        {
            e.Handled = true;
            return;
        }
        _isSeeking = true;
        var targetXamlRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
        if (targetXamlRoot != null && HoverPreviewPopup != null && HoverPreviewPopup.XamlRoot != targetXamlRoot)
        {
            HoverPreviewPopup.XamlRoot = targetXamlRoot;
        }
        UpdateSeekPreview(ProgressSlider.Value, isDragging: true);
    }

    private void OnProgressPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        _scrubThrottleTimer?.Stop();
        PositionChanged?.Invoke(this, ProgressSlider.Value);
        ScrubbingEnded?.Invoke(this, ProgressSlider.Value);
        if (HoverPreviewPopup != null)
        {
            HoverPreviewPopup.IsOpen = false;
            UpdateHoverPreviewLumenHost(false);
        }
        _pendingThumbnailSeconds = null;
        _activeHoverSeconds = -1;
        if (HoverThumbnailImage != null) HoverThumbnailImage.Source = null;
        if (HoverThumbnailBorder != null) HoverThumbnailBorder.Visibility = Visibility.Collapsed;
    }

    private void OnProgressSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isProgrammaticChange || CurrentTrack is null || !ProgressSlider.IsEnabled) return;

        if (_isSeeking)
        {
            ElapsedTimeText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(e.NewValue));
            _pendingScrubValue = e.NewValue;
            if (_scrubThrottleTimer != null && !_scrubThrottleTimer.IsRunning)
            {
                _scrubThrottleTimer.Start();
            }
            UpdateSeekPreview(e.NewValue, isDragging: true);
        }
        else
        {
            // Discrete click on the track
            PositionChanged?.Invoke(this, e.NewValue);
            ElapsedTimeText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(e.NewValue));
        }
    }


    private void OnProgressValueChanged(object sender, RangeBaseValueChangedEventArgs e) => OnProgressSliderValueChanged(sender, e);


    private void OnProgressSliderPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var slider = ProgressSlider;
            if (slider == null || slider.ActualWidth <= 0) return;

            var playback = AppServices.PlaybackViewModel;
            if (playback.CurrentTrack == null)
            {
                if (HoverPreviewPopup != null) HoverPreviewPopup.IsOpen = false;
                UpdateHoverPreviewLumenHost(false);
                return;
            }

            // If dragging, ValueChanged handles updating the preview
            if (_isSeeking) return;

            var pt = e.GetCurrentPoint(slider);
            double trackTravel = Math.Max(1.0, slider.ActualWidth - 20.0);
            double percent = Math.Clamp((pt.Position.X - 10.0) / trackTravel, 0.0, 1.0);

            double totalSeconds = slider.Maximum;
            if (totalSeconds <= 0) totalSeconds = 100.0;

            double hoverSeconds = totalSeconds * percent;
            UpdateSeekPreview(hoverSeconds, isDragging: false, pointerX: pt.Position.X);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void RepositionHoverPreview(double seconds, double pointerX = -1, bool isDragging = false, bool? isThumbnailMode = null)
    {
        var slider = ProgressSlider;
        if (slider == null || slider.ActualWidth <= 0 || HoverPreviewPopup == null) return;

        bool showThumbnail = isThumbnailMode ?? (HoverThumbnailBorder?.Visibility == Visibility.Visible && HoverThumbnailImage?.Source != null);
        double popupWidth = showThumbnail ? 158.0 : 72.0;

        double centerX;
        if (isDragging || pointerX < 0)
        {
            double ratio = Math.Clamp(seconds / Math.Max(1.0, slider.Maximum), 0.0, 1.0);
            centerX = 10.0 + (ratio * Math.Max(0.0, slider.ActualWidth - 20.0));
        }
        else
        {
            centerX = pointerX;
        }

        double clampedX = Math.Clamp(centerX - (popupWidth / 2.0), 0.0, Math.Max(0.0, slider.ActualWidth - popupWidth));
        bool movedHorizontally = double.IsNaN(_lastHoverPopupOffsetX) || Math.Abs(clampedX - _lastHoverPopupOffsetX) >= 0.5 || _lastHoverThumbnailMode != showThumbnail;
        if (movedHorizontally)
        {
            HoverPreviewPopup.HorizontalOffset = clampedX;
            HoverPreviewPopup.VerticalOffset = showThumbnail ? -126 : -44;
            _lastHoverPopupOffsetX = clampedX;
            _lastHoverThumbnailMode = showThumbnail;
        }

        var targetXamlRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
        if (targetXamlRoot != null && HoverPreviewPopup.XamlRoot != targetXamlRoot)
        {
            HoverPreviewPopup.XamlRoot = targetXamlRoot;
        }

        bool isFs = IsActiveFullscreenVideo;
        var fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
        var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;
        var effectiveTheme = ThemeHelper.GetEffectiveElementTheme();

        if (HoverPreviewPopup.Child is FrameworkElement popupChild)
        {
            if (popupChild.Opacity != 1.0)
            {
                popupChild.Opacity = 1.0;
                try
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(popupChild);
                    if (visual != null)
                    {
                        visual.Opacity = 1.0f;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            bool styleChanged = _hoverPopupStyleDirty ||
                                _lastHoverPopupFullscreen != isFs ||
                                _lastHoverPopupScheme != fsScheme ||
                                _lastHoverPopupBackdrop != backdrop ||
                                _lastHoverPopupTheme != effectiveTheme;

            if (styleChanged && popupChild is Border popupBorder)
            {
                if (isFs)
                {
                    bool isFsLumen = fsScheme == FullscreenControlsScheme.Lumen;
                    double outerR = isFsLumen ? ThemeHelper.FullscreenLumenMenuCornerRadius : 8.0;
                    double innerR = LumenGeometry.ComputeConcentricRadius(outerR, ThemeHelper.GetFullscreenControlsBorderThickness().Left);
                    popupBorder.CornerRadius = new CornerRadius(outerR);
                    if (popupBorder.Child is Grid innerGrid) innerGrid.CornerRadius = new CornerRadius(innerR);
                    if (HoverPreviewGlassHost != null) HoverPreviewGlassHost.CornerRadius = new CornerRadius(innerR);
                    popupBorder.RequestedTheme = ElementTheme.Dark;
                    popupBorder.Background = ThemeHelper.GetFullscreenControlsBackgroundBrush();
                    popupBorder.BorderBrush = ThemeHelper.GetFullscreenControlsBorderBrush();
                    popupBorder.BorderThickness = ThemeHelper.GetFullscreenControlsBorderThickness();
                }
                else if (backdrop == AppThemeBackdrop.Lumen)
                {
                    popupBorder.CornerRadius = new CornerRadius(8.0);
                    if (popupBorder.Child is Grid innerGrid) innerGrid.CornerRadius = new CornerRadius(7.0);
                    if (HoverPreviewGlassHost != null) HoverPreviewGlassHost.CornerRadius = new CornerRadius(7.0);
                    if (App.MainWindowInstance?.IsVideoPlaybackActive != true &&
                        !Services.Display.LumenVideoFrameService.IsHighContrastActive)
                    {
                        Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
                    }
                    ThemeHelper.ResolveWindowedLumenPopupState(
                        popupBorder,
                        ProgressSlider,
                        out ElementTheme popupTheme,
                        out bool forceSmoked,
                        out double readabilityLift);
                    popupBorder.RequestedTheme = popupTheme;
                    popupBorder.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                        popupTheme == ElementTheme.Light,
                        forceSmoked || (popupTheme == ElementTheme.Dark && readabilityLift > 0.01));
                    popupBorder.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, popupTheme);
                    popupBorder.BorderThickness = ThemeHelper.GetLumenBorderThickness();
                }
                else
                {
                    popupBorder.RequestedTheme = effectiveTheme;
                    popupBorder.Background = ThemeHelper.GetFlyoutPresenterBackground(backdrop, effectiveTheme, hasSystemBackdrop: false);
                    popupBorder.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
                    popupBorder.BorderThickness = new Thickness(1);
                }

                _hoverPopupStyleDirty = false;
                _lastHoverPopupFullscreen = isFs;
                _lastHoverPopupScheme = fsScheme;
                _lastHoverPopupBackdrop = backdrop;
                _lastHoverPopupTheme = effectiveTheme;
            }
        }

        bool wasClosed = !HoverPreviewPopup.IsOpen;
        if (wasClosed)
        {
            HoverPreviewPopup.IsOpen = true;
        }

        bool wantGlass = isFs
            ? Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo
            : backdrop == AppThemeBackdrop.Lumen;

        if (wasClosed || _hoverPopupStyleDirty || !wantGlass || HoverPreviewGlassHost?.Child is not LumenRefractionLens existingLens)
        {
            UpdateHoverPreviewLumenHost(wantGlass);
        }
        else if (movedHorizontally)
        {
            long nowTicks = Environment.TickCount64;
            if (nowTicks - _lastHoverLensInvalidateTicks >= 16)
            {
                _lastHoverLensInvalidateTicks = nowTicks;
                existingLens.InvalidateOriginCache();
                existingLens.Invalidate();
            }
        }
    }

    private void UpdateSeekPreview(double seconds, bool isDragging, double pointerX = -1)
    {
        try
        {
            var slider = ProgressSlider;
            if (slider == null || slider.ActualWidth <= 0) return;

            var playback = AppServices.PlaybackViewModel;
            if (playback.CurrentTrack == null)
            {
                if (HoverPreviewPopup != null) HoverPreviewPopup.IsOpen = false;
                UpdateHoverPreviewLumenHost(false);
                return;
            }

            if (HoverPreviewPopup != null && HoverPreviewPopup.XamlRoot == null)
            {
                HoverPreviewPopup.XamlRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
            }

            _activeHoverSeconds = seconds;
            HoverTimeText.Text = Helpers.TimeFormatting.Format(TimeSpan.FromSeconds(seconds));

            var track = playback.CurrentTrack;
            bool showThumbnail = false;

            if (track != null && track.IsVideo)
            {
                var session = playback.Session;
                bool isPrecisionEnabled = AppServices.Settings?.Current?.PreciseSeekThumbnails ?? true;
                bool isLocalSeekEligible = !string.IsNullOrEmpty(track.SourcePath) && System.IO.File.Exists(track.SourcePath);

                if (isPrecisionEnabled && isLocalSeekEligible)
                {
                    // 1. Look for a cached thumbnail near this scene (within 45s)
                    var cachedImg = session.GetCachedThumbnail(seconds, 45.0);

                    // 2. If near the beginning of the file (<= 60s), fall back to 0:00 Shell thumbnail
                    if (cachedImg == null && seconds <= 60.0)
                    {
                        cachedImg = session.GetCachedThumbnail(0, 60.0);
                    }

                    // 3. Fallback: if cache unexpectedly empty, ensure 0:00 Shell thumbnail is prefetched
                    if (cachedImg == null && session.VideoThumbnailCache.Count == 0)
                    {
                        session.PrefetchVideoThumbnails(track);
                    }

                    if (cachedImg != null)
                    {
                        HoverThumbnailImage.Source = cachedImg;
                        HoverThumbnailBorder.Visibility = Visibility.Visible;
                        showThumbnail = true;
                    }
                    else if (HoverThumbnailImage.Source != null)
                    {
                        HoverThumbnailBorder.Visibility = Visibility.Visible;
                        showThumbnail = true;
                    }
                    else
                    {
                        // Keep collapsed compact time capsule until a valid bitmap decodes
                        HoverThumbnailBorder.Visibility = Visibility.Collapsed;
                        showThumbnail = false;
                    }

                    // Queue exact thumbnail decoding for this position (both for hover and dragging)
                    RequestExactThumbnail(seconds);
                }
                else
                {
                    // Precise seek thumbnails disabled or stream unavailable: show sleek time capsule only
                    HoverThumbnailImage.Source = null;
                    HoverThumbnailBorder.Visibility = Visibility.Collapsed;
                    showThumbnail = false;
                }
            }
            else
            {
                HoverThumbnailImage.Source = null;
                HoverThumbnailBorder.Visibility = Visibility.Collapsed;
                showThumbnail = false;
            }

            RepositionHoverPreview(seconds, pointerX, isDragging, showThumbnail);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UpdateSeekPreview error: {ex.Message}");
        }
    }

    private void RequestExactThumbnail(double seconds)
    {
        _pendingThumbnailSeconds = seconds;

        if (_isThumbnailWorkerRunning)
        {
            return;
        }

        _isThumbnailWorkerRunning = true;
        _ = ProcessThumbnailQueueAsync();
    }

    private async Task ProcessThumbnailQueueAsync()
    {
        try
        {
            while (_pendingThumbnailSeconds.HasValue)
            {
                double targetSeconds = _pendingThumbnailSeconds.Value;
                _pendingThumbnailSeconds = null;

                var playback = AppServices.PlaybackViewModel;
                if (playback == null) break;
                var track = playback.CurrentTrack;
                if (track == null || !track.IsVideo || string.IsNullOrEmpty(track.SourcePath) ||
                    AppServices.Settings?.Current?.PreciseSeekThumbnails != true ||
                    !System.IO.File.Exists(track.SourcePath))
                    break;

                var session = playback.Session;
                if (session == null) break;

                // Coalesce rapid pointer scrubbing longer on HDR / 4K streams so seek decoder I/O never competes with playback frames
                bool isHeavyVideo = AppServices.HdrPipeline?.IsHdrActive == true ||
                                    Services.Display.LumenVideoFrameService.Instance.NaturalVideoWidth >= 2560;
                int debounceMs = isHeavyVideo ? 120 : 35;
                int minDecodeIntervalMs = isHeavyVideo ? 180 : 50;

                await Task.Delay(debounceMs);
                if (_pendingThumbnailSeconds.HasValue ||
                    AppServices.Settings?.Current?.PreciseSeekThumbnails != true ||
                    !ReferenceEquals(playback.CurrentTrack, track))
                {
                    continue;
                }

                // Check cache within 5 seconds
                var cached = session.GetCachedThumbnail(targetSeconds, 5.0);
                if (cached != null)
                {
                    if (HoverThumbnailImage != null) HoverThumbnailImage.Source = cached;
                    if (HoverThumbnailBorder != null) HoverThumbnailBorder.Visibility = Visibility.Visible;
                    RepositionHoverPreview(_activeHoverSeconds, isThumbnailMode: true);
                    continue;
                }

                // Throttle consecutive off-thread decodes
                var elapsed = (DateTime.UtcNow - _lastThumbnailDecodeUtc).TotalMilliseconds;
                if (elapsed < minDecodeIntervalMs)
                {
                    await Task.Delay((int)(minDecodeIntervalMs - elapsed));
                    if (_pendingThumbnailSeconds.HasValue ||
                        AppServices.Settings?.Current?.PreciseSeekThumbnails != true ||
                        !ReferenceEquals(playback.CurrentTrack, track))
                    {
                        continue;
                    }
                }

                _lastThumbnailDecodeUtc = DateTime.UtcNow;

                // High-speed Hardware MediaFoundation extraction with graceful fallback
                var image = await session.GetExactThumbnailImageAsync(targetSeconds);
                if (AppServices.Settings?.Current?.PreciseSeekThumbnails != true ||
                    !ReferenceEquals(playback.CurrentTrack, track))
                {
                    if (HoverThumbnailImage != null) HoverThumbnailImage.Source = null;
                    if (HoverThumbnailBorder != null) HoverThumbnailBorder.Visibility = Visibility.Collapsed;
                    break;
                }

                if (image != null)
                {
                    // If user is still seeking/hovering near this scene, update the preview display
                    if (HoverPreviewPopup != null && HoverPreviewPopup.IsOpen)
                    {
                        double allowedDiff = Math.Max(90.0, (ProgressSlider?.Maximum ?? 100.0) * 0.10);
                        if (Math.Abs(_activeHoverSeconds - targetSeconds) <= allowedDiff)
                        {
                            if (HoverThumbnailImage != null) HoverThumbnailImage.Source = image;
                            if (HoverThumbnailBorder != null) HoverThumbnailBorder.Visibility = Visibility.Visible;
                            RepositionHoverPreview(_activeHoverSeconds, isThumbnailMode: true);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProcessThumbnailQueueAsync error: {ex.Message}");
        }
        finally
        {
            _isThumbnailWorkerRunning = false;
        }
    }
}
