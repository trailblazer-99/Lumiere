using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TvEpisodeQueueOverlay : UserControl
{
    private readonly List<TvEpisodeQueueItem> _allEpisodeItems = new();
    private MediaItem? _currentSeries;
    private MediaQueueOverlayKind _activeQueueKind = MediaQueueOverlayKind.None;
    private ThemeShadow? _drawerThemeShadow;
    private double _lastWindowedGlassW;
    private double _lastWindowedGlassH;
    private bool _isProgrammaticSeasonChange;
    private bool _isProgrammaticToggle;
    private bool _isHiding;

    public bool IsOpen { get; private set; }

    public TvEpisodeQueueOverlay()
    {
        StartupProfiler.Mark("TvQ.Start");
        this.InitializeComponent();
        StartupProfiler.Mark("TvQ.InitComp");
        if (DrawerContainer != null)
        {
            DrawerContainer.SizeChanged += OnDrawerContainerSizeChanged;
        }
        this.Loaded += (_, _) =>
        {
            UpdateTheming();
            if (AppServices.PlaybackViewModel != null)
            {
                AppServices.PlaybackViewModel.Session.StateChanged += OnPlaybackStateChanged;
                AppServices.PlaybackViewModel.PropertyChanged += OnPlaybackViewModelPropertyChanged;
            }
        };
        this.ActualThemeChanged += (_, _) => UpdateTheming();
        this.Unloaded += (_, _) =>
        {
            StopGlassLegibilityTimer();
            ThemeHelper.UpdateHostLumenLens(DrawerTintOverlay, false);
            if (AppServices.PlaybackViewModel != null)
            {
                AppServices.PlaybackViewModel.Session.StateChanged -= OnPlaybackStateChanged;
                AppServices.PlaybackViewModel.PropertyChanged -= OnPlaybackViewModelPropertyChanged;
            }
        };
    }

    public void UpdateTheming()
    {
        if (DrawerContainer == null) return;

        bool isFullscreen = ThemeHelper.IsFullscreenPresentationActive;

        if (isFullscreen)
        {
            var scheme = ThemeHelper.GetEffectiveFullscreenScheme();
            bool isLumen = scheme == FullscreenControlsScheme.Lumen;
            bool hasVideo = AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true ||
                            App.MainWindowInstance?.IsVideoPlaybackActive == true;

            Thickness fsBorderThickness = ThemeHelper.GetFullscreenControlsBorderThickness();
            double drawerOuterRadius = isLumen ? ThemeHelper.FullscreenLumenOverlayCornerRadius : 16.0;
            double fsRadius = LumenGeometry.ComputeConcentricRadius(drawerOuterRadius, fsBorderThickness.Left);
            this.RequestedTheme = ElementTheme.Dark;
            DrawerContainer.RequestedTheme = ElementTheme.Dark;
            DrawerContainer.CornerRadius = new CornerRadius(drawerOuterRadius);
            if (DrawerContainer.Child is Grid drawerInnerGrid) drawerInnerGrid.CornerRadius = new CornerRadius(drawerOuterRadius);
            DrawerContainer.Background = ThemeHelper.GetFullscreenControlsBackgroundBrush();
            DrawerContainer.BorderBrush = ThemeHelper.GetFullscreenControlsBorderBrush();
            DrawerContainer.BorderThickness = fsBorderThickness;
            ThemeHelper.ApplyFlyoutDropShadow(DrawerContainer);
            if (DrawerTintOverlay != null)
            {
                DrawerTintOverlay.CornerRadius = new CornerRadius(fsRadius);
                DrawerTintOverlay.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                bool enableLens = scheme != FullscreenControlsScheme.Transparent && hasVideo;
                if (enableLens)
                {
                    LumenVariant drawerVariant = isLumen ? LumenVariant.Clear : LumenVariant.Acrylic;
                    double drawerRefraction = isLumen ? 1.0 : 0.0;
                    if (DrawerTintOverlay.Child is not LumenRefractionLens lens)
                    {
                        lens = new LumenRefractionLens
                        {
                            LensCornerRadius = fsRadius,
                            Variant = drawerVariant,
                            BlurScale = 1.0,
                            RefractionScale = drawerRefraction,
                            ForceDarkSmokedGlass = false,
                            ReadabilityLift = 0.0,
                            MinimumBlurRadiusDip = 0.0,
                            MaterializeOnActivate = isLumen
                        };
                        DrawerTintOverlay.Child = lens;
                    }
                    else
                    {
                        lens.LensCornerRadius = fsRadius;
                        lens.Variant = drawerVariant;
                        lens.BlurScale = 1.0;
                        lens.RefractionScale = drawerRefraction;
                        lens.ForceDarkSmokedGlass = false;
                        lens.ReadabilityLift = 0.0;
                        lens.MinimumBlurRadiusDip = 0.0;
                        lens.MaterializeOnActivate = isLumen;
                    }
                    DrawerTintOverlay.Visibility = Visibility.Visible;
                    lens.SetActive(true);
                }
                else if (DrawerTintOverlay.Child is LumenRefractionLens existingLens)
                {
                    existingLens.SetActive(false);
                    DrawerTintOverlay.Visibility = Visibility.Collapsed;
                }
            }
            if (SeasonFilterComboBox != null)
            {
                SeasonFilterComboBox.RequestedTheme = ElementTheme.Dark;
                SeasonFilterComboBox.CornerRadius = new CornerRadius(isLumen ? 17.0 : 4.0);
                ThemeHelper.ApplyFullscreenWhiteForegroundResources(SeasonFilterComboBox);
            }
            if (AutoplayToggle != null)
            {
                AutoplayToggle.RequestedTheme = ElementTheme.Dark;
                ThemeHelper.ApplyFullscreenWhiteForegroundResources(AutoplayToggle);
            }
            ApplyScrollButtonTheme(ElementTheme.Dark, isFullscreen: true);
            if (isLumen && IsOpen)
            {
                RefreshQueueGlassLegibility();
                StartGlassLegibilityTimer();
                LumenAppTextStyler.ApplyOrRestore(DrawerContainer, enable: true, isFullscreenSurface: true);
            }
            else
            {
                LumenAppTextStyler.ApplyOrRestore(DrawerContainer, enable: false, isFullscreenSurface: true);
                StopGlassLegibilityTimer();
                ClearQueueGlassLegibility();
            }
        }
        else
        {
            var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;
            var drawerTheme = ThemeHelper.GetEffectiveElementTheme();
            bool isWindowedGlass = backdrop == AppThemeBackdrop.Lumen;
            bool forceSmoked = false;
            double readabilityLift = 0.0;
            double minBlurDip = 0.0;

            if (isWindowedGlass)
            {
                if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
                {
                    Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
                }

                ThemeHelper.ResolveWindowedLumenPopupState(
                    DrawerContainer,
                    null,
                    out drawerTheme,
                    out forceSmoked,
                    out readabilityLift,
                    out minBlurDip);
                _drawerThemeShadow ??= DrawerContainer.Shadow as ThemeShadow;
                DrawerContainer.Shadow = null;
                DrawerContainer.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    drawerTheme == ElementTheme.Light,
                    forceSmoked || (drawerTheme == ElementTheme.Dark && readabilityLift > 0.01));
            }
            else
            {
                if (DrawerContainer.Shadow == null && _drawerThemeShadow != null)
                {
                    DrawerContainer.Shadow = _drawerThemeShadow;
                }
                DrawerContainer.Background = ThemeHelper.GetFlyoutPresenterBackground(backdrop, drawerTheme, hasSystemBackdrop: false);
                ThemeHelper.ApplyFlyoutDropShadow(DrawerContainer);
            }

            Thickness windowedBorderThickness = isWindowedGlass ? ThemeHelper.GetLumenBorderThickness() : new Thickness(1.0);
            this.RequestedTheme = drawerTheme;
            DrawerContainer.RequestedTheme = drawerTheme;
            DrawerContainer.CornerRadius = new CornerRadius(16.0);
            if (DrawerContainer.Child is Grid drawerInnerGrid) drawerInnerGrid.CornerRadius = new CornerRadius(16.0);
            DrawerContainer.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, drawerTheme);
            DrawerContainer.BorderThickness = windowedBorderThickness;
            if (DrawerTintOverlay != null)
            {
                double concentricRadius = LumenGeometry.ComputeConcentricRadius(16.0, windowedBorderThickness.Left);
                DrawerTintOverlay.CornerRadius = new CornerRadius(concentricRadius);
                DrawerTintOverlay.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                ThemeHelper.UpdateHostLumenLens(
                    DrawerTintOverlay,
                    enable: isWindowedGlass,
                    cornerRadius: concentricRadius,
                    explicitVariant: LumenVariant.Clear,
                    forceDarkSmokedGlass: false,
                    readabilityLift: 0.0,
                    materializeOnActivate: false,
                    minimumBlurRadiusDip: 0.0);
            }
            if (SeasonFilterComboBox != null)
            {
                ThemeHelper.ClearFullscreenWhiteForegroundResources(SeasonFilterComboBox);
                SeasonFilterComboBox.RequestedTheme = drawerTheme;
                SeasonFilterComboBox.CornerRadius = new CornerRadius(4.0);
                SeasonFilterComboBox.ClearValue(Control.ForegroundProperty);
            }
            if (AutoplayToggle != null)
            {
                ThemeHelper.ClearFullscreenWhiteForegroundResources(AutoplayToggle);
                AutoplayToggle.RequestedTheme = drawerTheme;
                AutoplayToggle.ClearValue(Control.ForegroundProperty);
            }
            ApplyScrollButtonTheme(drawerTheme, isFullscreen: false);
            if (isWindowedGlass && IsOpen)
            {
                RefreshQueueGlassLegibility();
                StartGlassLegibilityTimer();
                LumenAppTextStyler.ApplyOrRestore(DrawerContainer, enable: true, isFullscreenSurface: false);
            }
            else
            {
                LumenAppTextStyler.ApplyOrRestore(DrawerContainer, enable: false, isFullscreenSurface: false);
                StopGlassLegibilityTimer();
                ClearQueueGlassLegibility();
            }
        }
    }

    private void ApplyScrollButtonTheme(ElementTheme theme, bool isFullscreen)
    {
        bool isLight = theme == ElementTheme.Light ||
            (theme == ElementTheme.Default && Application.Current?.RequestedTheme == ApplicationTheme.Light);

        var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;
        bool useFlatGlassButton = (isFullscreen ? ThemeHelper.IsFullscreenLumenActive : backdrop == AppThemeBackdrop.Lumen) &&
            !Services.Display.LumenVideoFrameService.IsHighContrastActive;
        Brush bg = useFlatGlassButton
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(22, 255, 255, 255))
            : ThemeHelper.GetUnifiedAcrylicSurfaceBrush(backdrop, isLight, forPopupOverDesktopAcrylic: false);
        Brush border = ThemeHelper.GetUnifiedAcrylicBorderBrush(backdrop, isLight, elevatedOverVideo: isFullscreen);
        Brush fg = new SolidColorBrush(isLight ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);

        bool isFsLumenButtons = isFullscreen && ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen;
        foreach (var btn in new[] { ScrollLeftButton, ScrollRightButton })
        {
            if (btn == null) continue;
            btn.CornerRadius = new CornerRadius(isFsLumenButtons ? 17.0 : 8.0);
            btn.Background = bg;
            btn.BorderBrush = border;
            if (btn.Content is FontIcon fi)
            {
                fi.Foreground = fg;
            }
        }
        foreach (var btn in new[] { JumpToCurrentButton, CloseButton })
        {
            if (btn == null) continue;
            btn.CornerRadius = new CornerRadius(isFsLumenButtons ? 18.0 : 8.0);
            btn.ApplyTemplate();
            if (ThemeHelper.FindVisualChildByName<Border>(btn, "ButtonContentBackground") is { } contentBg)
            {
                contentBg.CornerRadius = new CornerRadius(isFsLumenButtons ? 16.0 : 7.0);
            }
        }
    }

    private void OnPlaybackViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!IsOpen) return;

        if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack)
            || e.PropertyName == nameof(PlaybackViewModel.IsVideoPlayerActive))
        {
            var track = AppServices.PlaybackViewModel?.CurrentTrack;
            bool isVideo = track is { IsVideo: true } && AppServices.PlaybackViewModel?.IsVideoPlayerActive == true;

            var dispatcher = this.DispatcherQueue ?? App.MainDispatcher;
            dispatcher?.TryEnqueue(() =>
            {
                if (!IsOpen) return;

                if (!isVideo || track == null)
                {
                    Hide();
                    return;
                }

                // If video changed to a different series, also close
                if (_currentSeries != null && !string.IsNullOrWhiteSpace(_currentSeries.Title))
                {
                    string currentSeriesTitle = _currentSeries.Title;
                    string? newSeriesTitle = track.SeriesTitle ?? TvShowHelper.ExtractTvEpisodeInfo(track)?.SeriesTitle;
                    if (!string.IsNullOrEmpty(newSeriesTitle) &&
                        !string.Equals(currentSeriesTitle, newSeriesTitle, StringComparison.OrdinalIgnoreCase))
                    {
                        Hide();
                    }
                }
            });
        }
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs e)
    {
        if (!IsOpen) return;

        var dispatcher = this.DispatcherQueue ?? App.MainDispatcher;
        dispatcher?.TryEnqueue(() =>
        {
            if (IsOpen)
            {
                UpdateEpisodePlaybackStates();
            }
        });
    }

    public void Toggle()
    {
        if (IsOpen)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void Show()
    {
        var currentTrack = AppServices.PlaybackViewModel?.CurrentTrack;
        if (currentTrack == null)
        {
            IsOpen = false;
            this.Visibility = Visibility.Collapsed;
            return;
        }

        PopulateQueueData(currentTrack);

        if (_allEpisodeItems.Count == 0)
        {
            IsOpen = false;
            this.Visibility = Visibility.Collapsed;
            return;
        }

        IsOpen = true;
        _isHiding = false;
        this.HorizontalAlignment = HorizontalAlignment.Stretch;
        this.VerticalAlignment = VerticalAlignment.Stretch;
        if (RootOverlayGrid != null)
        {
            RootOverlayGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
            RootOverlayGrid.VerticalAlignment = VerticalAlignment.Stretch;
        }
        if (DrawerContainer != null)
        {
            double viewportW = this.ActualWidth > 320 ? this.ActualWidth : (App.MainWindowInstance?.Bounds.Width ?? 1280.0);
            double fittedMaxW = LumenGeometry.ComputeQueueDrawerMaxWidth(_allEpisodeItems.Count, viewportW);
            DrawerContainer.MaxWidth = fittedMaxW;
            DrawerContainer.Width = double.NaN;
            DrawerContainer.HorizontalAlignment = HorizontalAlignment.Center;
            DrawerContainer.VerticalAlignment = VerticalAlignment.Bottom;
        }
        this.Visibility = Visibility.Visible;
        UpdateTheming();
        App.MainWindowInstance?.RefreshFullscreenOverlayGlassActivity();

        // Sync Autoplay switch with settings without triggering Settings.Save()
        if (AppServices.Settings?.Current != null)
        {
            _isProgrammaticToggle = true;
            try
            {
                AutoplayToggle.IsOn = AppServices.Settings.Current.AutoAdvanceToNextTrack;
            }
            finally
            {
                _isProgrammaticToggle = false;
            }
        }

        // Apply Season filter and populate cards
        PopulateSeasonSelector();
        ApplyFilterAndRenderCards();

        AnimateEntrance();

        // Scroll to currently active episode after layout pass
        var dispatcher = this.DispatcherQueue ?? App.MainDispatcher;
        dispatcher?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            ScrollToCurrentEpisode();
            UpdateScrollButtons();
        });
    }

    private void StartGlassLegibilityTimer()
    {
        // Fullscreen Lumen uses static pure white ink + calibrated cinema micro-halo (zero polling needed)
        RefreshQueueGlassLegibility();
    }

    private static void StopGlassLegibilityTimer()
    {
    }

    private void RefreshQueueGlassLegibility()
    {
        LumenLegibilityHelper.ApplyInlineTextMicroHalo(SeriesTitleText, true, darkInkOnBright: false, overrideForeground: true);
        LumenLegibilityHelper.ApplyInlineTextMicroHalo(SeriesSubtitleText, true, darkInkOnBright: false, applyOpticalWeightBump: true, isCompactLayer: true, overrideForeground: true, isSecondaryText: true);
        foreach (var btn in new[] { ScrollLeftButton, ScrollRightButton, JumpToCurrentButton, CloseButton })
        {
            if (btn?.Content is FontIcon fi)
            {
                LumenLegibilityHelper.ApplyIconMicroHalo(btn, fi, true, darkInkOnBright: false, isCompact: true);
            }
        }
    }

    private void ClearQueueGlassLegibility()
    {
        LumenLegibilityHelper.ResetCachedInk(SeriesTitleText);
        LumenLegibilityHelper.ResetCachedInk(SeriesSubtitleText);
        LumenLegibilityHelper.ApplyInlineTextMicroHalo(SeriesTitleText, false, false);
        LumenLegibilityHelper.ApplyInlineTextMicroHalo(SeriesSubtitleText, false, false, applyOpticalWeightBump: true, isCompactLayer: true);
        foreach (var btn in new[] { ScrollLeftButton, ScrollRightButton, JumpToCurrentButton, CloseButton })
        {
            LumenLegibilityHelper.ResetCachedInk(btn);
            if (btn?.Content is FontIcon fi)
            {
                LumenLegibilityHelper.ApplyIconMicroHalo(btn, fi, false, false);
            }
        }
    }

    private void CollapseDrawerOverlay()
    {
        StopGlassLegibilityTimer();
        ClearQueueGlassLegibility();
        this.Visibility = Visibility.Collapsed;
        ThemeHelper.UpdateHostLumenLens(DrawerTintOverlay, false);
        App.MainWindowInstance?.RefreshFullscreenOverlayGlassActivity();
    }

    public void Hide()
    {
        if (!IsOpen && _isHiding) return;
        IsOpen = false;

        if (!ThemeHelper.IsAnimationEnabled)
        {
            CollapseDrawerOverlay();
            return;
        }

        AnimateExit();
    }

    private void OnDrawerContainerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(DrawerContainer);
            if (visual != null)
            {
                visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2f, (float)e.NewSize.Height / 2f, 0f);
            }

            if (IsOpen &&
                !ThemeHelper.IsFullscreenPresentationActive &&
                (AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica) == AppThemeBackdrop.Lumen &&
                e.NewSize.Width > 1.0 &&
                e.NewSize.Height > 1.0 &&
                (Math.Abs(e.NewSize.Width - _lastWindowedGlassW) > 1.0 || Math.Abs(e.NewSize.Height - _lastWindowedGlassH) > 1.0))
            {
                _lastWindowedGlassW = e.NewSize.Width;
                _lastWindowedGlassH = e.NewSize.Height;
                UpdateTheming();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void AnimateEntrance()
    {
        if (DrawerContainer == null) return;
        try
        {
            ThemeHelper.ApplyFlyoutDropShadow(DrawerContainer);
            ElementCompositionPreview.SetIsTranslationEnabled(DrawerContainer, true);
            var drawerVisual = ElementCompositionPreview.GetElementVisual(DrawerContainer);
            if (drawerVisual == null) return;

            drawerVisual.StopAnimation("Opacity");
            drawerVisual.StopAnimation("Scale");
            drawerVisual.StopAnimation("Translation");

            var compositor = drawerVisual.Compositor;
            var easeDecelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.3f, 1.0f));
            var entranceDuration = TimeSpan.FromMilliseconds(240);

            float w = (float)DrawerContainer.ActualWidth;
            float h = (float)DrawerContainer.ActualHeight;
            if (w <= 0 || h <= 0)
            {
                try
                {
                    DrawerContainer.Measure(new Windows.Foundation.Size(1440, 600));
                    w = (float)DrawerContainer.DesiredSize.Width;
                    h = (float)DrawerContainer.DesiredSize.Height;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            if (w <= 0) w = 800f;
            if (h <= 0) h = 300f;
            drawerVisual.CenterPoint = new Vector3(w / 2f, h / 2f, 0f);

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.Duration = entranceDuration;
            opAnim.InsertKeyFrame(0.0f, 0.0f);
            opAnim.InsertKeyFrame(1.0f, 1.0f, easeDecelerate);

            var scAnim = compositor.CreateVector3KeyFrameAnimation();
            scAnim.Duration = entranceDuration;
            scAnim.InsertKeyFrame(0.0f, new Vector3(0.96f, 0.96f, 1.0f));
            scAnim.InsertKeyFrame(1.0f, Vector3.One, easeDecelerate);

            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.Duration = entranceDuration;
            transAnim.InsertKeyFrame(0.0f, new Vector3(0f, 70f, 0f));
            transAnim.InsertKeyFrame(1.0f, new Vector3(0f, 0f, 0f), easeDecelerate);

            drawerVisual.StartAnimation("Opacity", opAnim);
            drawerVisual.StartAnimation("Scale", scAnim);
            drawerVisual.StartAnimation("Translation", transAnim);

            if (ScrimBackdrop != null)
            {
                var scrimVisual = ElementCompositionPreview.GetElementVisual(ScrimBackdrop);
                if (scrimVisual != null)
                {
                    scrimVisual.StopAnimation("Opacity");
                    var scrimOp = compositor.CreateScalarKeyFrameAnimation();
                    scrimOp.Duration = entranceDuration;
                    scrimOp.InsertKeyFrame(0.0f, 0.0f);
                    scrimOp.InsertKeyFrame(1.0f, 1.0f, easeDecelerate);
                    scrimVisual.StartAnimation("Opacity", scrimOp);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TvEpisodeQueueOverlay.AnimateEntrance] Error: {ex.Message}");
        }
    }

    private void AnimateExit()
    {
        if (DrawerContainer == null || !ThemeHelper.IsAnimationEnabled)
        {
            CollapseDrawerOverlay();
            _isHiding = false;
            return;
        }

        try
        {
            _isHiding = true;
            ElementCompositionPreview.SetIsTranslationEnabled(DrawerContainer, true);
            var drawerVisual = ElementCompositionPreview.GetElementVisual(DrawerContainer);
            if (drawerVisual == null)
            {
                CollapseDrawerOverlay();
                _isHiding = false;
                return;
            }

            drawerVisual.StopAnimation("Opacity");
            drawerVisual.StopAnimation("Scale");
            drawerVisual.StopAnimation("Translation");

            var compositor = drawerVisual.Compositor;
            var easeAccelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.7f, 0.0f), new Vector2(1.0f, 0.5f));
            var exitDuration = TimeSpan.FromMilliseconds(160);

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            bool completedHandled = false;

            void CompleteExit()
            {
                if (completedHandled) return;
                completedHandled = true;
                if (!IsOpen)
                {
                    CollapseDrawerOverlay();
                    try
                    {
                        drawerVisual.Opacity = 1.0f;
                        drawerVisual.Scale = Vector3.One;
                        DrawerContainer.Translation = Vector3.Zero;
                        if (ScrimBackdrop != null)
                        {
                            var sv = ElementCompositionPreview.GetElementVisual(ScrimBackdrop);
                            if (sv != null) sv.Opacity = 1.0f;
                        }
                    }
                    catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }
                _isHiding = false;
            }

            batch.Completed += (s, e) =>
            {
                var dq = this.DispatcherQueue ?? App.MainDispatcher;
                dq?.TryEnqueue(CompleteExit);
            };

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.Duration = exitDuration;
            opAnim.InsertKeyFrame(0.0f, 1.0f);
            opAnim.InsertKeyFrame(1.0f, 0.0f, easeAccelerate);

            var scAnim = compositor.CreateVector3KeyFrameAnimation();
            scAnim.Duration = exitDuration;
            scAnim.InsertKeyFrame(0.0f, Vector3.One);
            scAnim.InsertKeyFrame(1.0f, new Vector3(0.97f, 0.97f, 1.0f), easeAccelerate);

            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.Duration = exitDuration;
            transAnim.InsertKeyFrame(0.0f, new Vector3(0f, 0f, 0f));
            transAnim.InsertKeyFrame(1.0f, new Vector3(0f, 50f, 0f), easeAccelerate);

            drawerVisual.StartAnimation("Opacity", opAnim);
            drawerVisual.StartAnimation("Scale", scAnim);
            drawerVisual.StartAnimation("Translation", transAnim);

            if (ScrimBackdrop != null)
            {
                var scrimVisual = ElementCompositionPreview.GetElementVisual(ScrimBackdrop);
                if (scrimVisual != null)
                {
                    var scrimOp = compositor.CreateScalarKeyFrameAnimation();
                    scrimOp.Duration = exitDuration;
                    scrimOp.InsertKeyFrame(0.0f, 1.0f);
                    scrimOp.InsertKeyFrame(1.0f, 0.0f, easeAccelerate);
                    scrimVisual.StartAnimation("Opacity", scrimOp);
                }
            }

            batch.End();

            // Safety fallback timer in case batch completion is delayed
            var dqSafety = this.DispatcherQueue ?? App.MainDispatcher;
            var timer = dqSafety?.CreateTimer();
            if (timer != null)
            {
                timer.Interval = TimeSpan.FromMilliseconds(220);
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    CompleteExit();
                };
                timer.Start();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TvEpisodeQueueOverlay.AnimateExit] Error: {ex.Message}");
            if (DrawerTintOverlay != null)
            {
                ThemeHelper.UpdateHostLumenLens(DrawerTintOverlay, enable: false);
            }
            this.Visibility = Visibility.Collapsed;
            _isHiding = false;
            App.MainWindowInstance?.RefreshFullscreenOverlayGlassActivity();
        }
    }

    private void PopulateQueueData(MediaItem currentTrack)
    {
        _allEpisodeItems.Clear();
        _currentSeries = null;

        var playback = AppServices.PlaybackViewModel;
        if (playback == null) return;

        var queue = playback.Session.Queue;
        int currentQueueIndex = playback.Session.CurrentIndex;

        bool isCurrentSeriesItem = TvShowHelper.IsSeriesEpisode(currentTrack);
        var collectionPeers = isCurrentSeriesItem
            ? new List<MediaItem>()
            : TvShowHelper.GetCollectionPeers(currentTrack, MediaLibraryService.VideoTracks);
        var queuedVideos = queue?.Where(q => q.IsVideo).ToList() ?? new List<MediaItem>();
        _activeQueueKind = LumenGeometry.ClassifyMediaQueueOverlay(
            currentTrack.IsVideo,
            isCurrentSeriesItem,
            collectionPeers.Count >= 2,
            queuedVideos.Count > 1);

        if (_activeQueueKind == MediaQueueOverlayKind.None)
        {
            return;
        }

        // 1. Try to find parent series in consolidated library strictly when playing a TV episode/series.
        MediaItem? parentSeries = null;
        if (_activeQueueKind == MediaQueueOverlayKind.TvShowEpisodes)
        {
            var consolidated = TvShowHelper.ConsolidateVideoLibrary(MediaLibraryService.VideoTracks);
            parentSeries = consolidated.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                e.Equals(currentTrack) ||
                (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, currentTrack.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, currentTrack.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);

            if (parentSeries == null && !string.IsNullOrWhiteSpace(currentTrack.SeriesTitle))
            {
                parentSeries = consolidated.FirstOrDefault(s => s.IsSeries && string.Equals(s.Title, currentTrack.SeriesTitle, StringComparison.OrdinalIgnoreCase));
            }

            if (parentSeries == null)
            {
                var tvInfo = TvShowHelper.ExtractTvEpisodeInfo(currentTrack);
                if (tvInfo != null)
                {
                    parentSeries = consolidated.FirstOrDefault(s => s.IsSeries && string.Equals(s.Title, tvInfo.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        _currentSeries = parentSeries;

        // 2. Build items list cleanly differentiated by media type (TV Show vs Film Collection vs Video Folder/Queue).
        List<MediaItem> sourceEpisodes = new();
        bool sameFolderQueue = false;
        if (_activeQueueKind == MediaQueueOverlayKind.TvShowEpisodes)
        {
            if (parentSeries?.Episodes != null && parentSeries.Episodes.Count > 0)
            {
                sourceEpisodes = parentSeries.Episodes;
            }
            else if (queuedVideos.Count > 0)
            {
                string targetSeries = currentTrack.SeriesTitle ?? TvShowHelper.ExtractTvEpisodeInfo(currentTrack)?.SeriesTitle ?? string.Empty;
                sourceEpisodes = queuedVideos.Where(q =>
                    TvShowHelper.IsSeriesEpisode(q) &&
                    (string.IsNullOrWhiteSpace(targetSeries) ||
                     string.Equals(q.SeriesTitle ?? TvShowHelper.ExtractTvEpisodeInfo(q)?.SeriesTitle, targetSeries, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            if (sourceEpisodes.Count == 0)
            {
                sourceEpisodes = new List<MediaItem> { currentTrack };
            }
        }
        else if (_activeQueueKind == MediaQueueOverlayKind.FilmCollection)
        {
            sourceEpisodes = collectionPeers;
        }
        else if (queuedVideos.Count > 0)
        {
            sourceEpisodes = queuedVideos;
            sameFolderQueue = TvShowHelper.AreFromSameFolder(sourceEpisodes);
        }

        string seriesTitle = _activeQueueKind switch
        {
            MediaQueueOverlayKind.TvShowEpisodes =>
                parentSeries?.Title
                ?? currentTrack.SeriesTitle
                ?? TvShowHelper.ExtractTvEpisodeInfo(currentTrack)?.SeriesTitle
                ?? currentTrack.Title,
            MediaQueueOverlayKind.FilmCollection =>
                !string.IsNullOrWhiteSpace(currentTrack.CollectionName)
                    ? currentTrack.CollectionName!
                    : "Film Collection",
            _ => sameFolderQueue && !string.IsNullOrWhiteSpace(sourceEpisodes[0].SourcePath)
                ? (System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(sourceEpisodes[0].SourcePath)!) is { Length: > 0 } dirName
                    ? dirName
                    : "Folder Queue")
                : "Video Queue"
        };

        SeriesTitleText.Text = seriesTitle;
        if (QueueKindBadgeText != null)
        {
            QueueKindBadgeText.Text = LumenGeometry.ResolveQueueKindBadge(_activeQueueKind, sourceEpisodes.Count, sameFolderQueue);
        }

        // 3. Convert to TvEpisodeQueueItems
        for (int i = 0; i < sourceEpisodes.Count; i++)
        {
            var ep = sourceEpisodes[i];
            bool isCurrent = ep.Equals(currentTrack) ||
                (!string.IsNullOrEmpty(ep.Id) && string.Equals(ep.Id, currentTrack.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(ep.SourcePath) && string.Equals(ep.SourcePath, currentTrack.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                (queue != null && queue.Count == sourceEpisodes.Count && i == currentQueueIndex);

            double watchedPct = 0.0;
            bool isWatched = false;
            try
            {
                if (isCurrent && currentTrack.Duration.TotalSeconds > 0)
                {
                    watchedPct = Math.Clamp((playback.Session.PositionSeconds / currentTrack.Duration.TotalSeconds) * 100.0, 0.0, 100.0);
                }
                else if (!string.IsNullOrEmpty(ep.Id))
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    if (localSettings.Values.TryGetValue("TrackPos_" + ep.Id, out var savedPosObj) && savedPosObj is double savedPos && ep.Duration.TotalSeconds > 0)
                    {
                        watchedPct = Math.Clamp((savedPos / ep.Duration.TotalSeconds) * 100.0, 0.0, 100.0);
                        if (watchedPct >= 90.0) isWatched = true;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            string? badgeOverride = _activeQueueKind switch
            {
                MediaQueueOverlayKind.FilmCollection => !string.IsNullOrWhiteSpace(ep.ReleaseYear) ? ep.ReleaseYear : $"#{i + 1}",
                MediaQueueOverlayKind.VideoFolderQueue => $"#{i + 1}",
                _ => null
            };

            var item = new TvEpisodeQueueItem
            {
                Track = ep,
                QueueIndex = i,
                IsCurrent = isCurrent,
                IsWatched = isWatched,
                WatchedPercentage = watchedPct,
                BadgeOverride = badgeOverride
            };

            _allEpisodeItems.Add(item);
        }

        UpdateEpisodePlaybackStates();

        if (_activeQueueKind == MediaQueueOverlayKind.TvShowEpisodes)
        {
            int seasonCount = _allEpisodeItems.Select(x => x.SeasonNumber).Distinct().Count();
            SeriesSubtitleText.Text = seasonCount > 1
                ? $"{seasonCount} Seasons • {_allEpisodeItems.Count} Episodes"
                : (_allEpisodeItems.Count == 1 ? "1 Episode" : $"{_allEpisodeItems.Count} Episodes");
        }
        else if (_activeQueueKind == MediaQueueOverlayKind.FilmCollection)
        {
            string kindLabel = _allEpisodeItems.Count switch
            {
                2 => "Duology",
                3 => "Trilogy",
                _ => "Collection"
            };
            SeriesSubtitleText.Text = $"{_allEpisodeItems.Count} Films • {kindLabel}";
        }
        else
        {
            SeriesSubtitleText.Text = sameFolderQueue
                ? $"{_allEpisodeItems.Count} Videos in Folder"
                : $"{_allEpisodeItems.Count} Videos in Queue";
        }
    }

    private void UpdateEpisodePlaybackStates()
    {
        var currentTrack = AppServices.PlaybackViewModel?.CurrentTrack;
        var playback = AppServices.PlaybackViewModel;
        int currentQueueIndex = playback?.Session.CurrentIndex ?? -1;

        int activeIndex = -1;
        for (int i = 0; i < _allEpisodeItems.Count; i++)
        {
            var item = _allEpisodeItems[i];
            bool isCurrent = currentTrack != null && (
                item.Track.Equals(currentTrack) ||
                (!string.IsNullOrEmpty(item.Track.Id) && string.Equals(item.Track.Id, currentTrack.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(item.Track.SourcePath) && string.Equals(item.Track.SourcePath, currentTrack.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                (playback != null && playback.Queue.Count == _allEpisodeItems.Count && i == currentQueueIndex));

            item.IsCurrent = isCurrent;
            if (isCurrent)
            {
                activeIndex = i;
                if (currentTrack != null && currentTrack.Duration.TotalSeconds > 0 && playback?.Session != null)
                {
                    item.WatchedPercentage = Math.Clamp((playback.Session.PositionSeconds / currentTrack.Duration.TotalSeconds) * 100.0, 0.0, 100.0);
                }
            }
        }

        for (int i = 0; i < _allEpisodeItems.Count; i++)
        {
            _allEpisodeItems[i].IsUpNext = (activeIndex >= 0 && i == activeIndex + 1);
        }
    }

    private void PopulateSeasonSelector()
    {
        _isProgrammaticSeasonChange = true;
        SeasonFilterComboBox.Items.Clear();

        if (_activeQueueKind != MediaQueueOverlayKind.TvShowEpisodes)
        {
            SeasonFilterComboBox.Visibility = Visibility.Collapsed;
            _isProgrammaticSeasonChange = false;
            return;
        }

        var seasons = _allEpisodeItems.Select(x => x.SeasonNumber).Distinct().OrderBy(x => x).ToList();
        if (seasons.Count > 1)
        {
            SeasonFilterComboBox.Items.Add("All Seasons");
            foreach (var season in seasons)
            {
                int count = _allEpisodeItems.Count(x => x.SeasonNumber == season);
                SeasonFilterComboBox.Items.Add($"Season {season} ({count})");
            }

            // Find current episode's season
            var currentItem = _allEpisodeItems.FirstOrDefault(x => x.IsCurrent);
            int targetSeason = currentItem?.SeasonNumber ?? seasons[0];
            int selIdx = seasons.IndexOf(targetSeason);
            SeasonFilterComboBox.SelectedIndex = selIdx >= 0 ? selIdx + 1 : 0;
            SeasonFilterComboBox.Visibility = Visibility.Visible;
        }
        else if (seasons.Count == 1)
        {
            SeasonFilterComboBox.Items.Add($"Season {seasons[0]} ({_allEpisodeItems.Count})");
            SeasonFilterComboBox.SelectedIndex = 0;
            SeasonFilterComboBox.Visibility = Visibility.Visible;
        }
        else
        {
            SeasonFilterComboBox.Visibility = Visibility.Collapsed;
        }

        _isProgrammaticSeasonChange = false;
    }

    private void ApplyFilterAndRenderCards()
    {
        foreach (var child in CardsPanel.Children)
        {
            if (child is TvEpisodeQueueCard card)
            {
                card.PlayRequested -= OnCardPlayRequested;
                card.PlayNextRequested -= OnCardPlayNextRequested;
                card.RemoveRequested -= OnCardRemoveRequested;
                card.Teardown();
            }
        }
        CardsPanel.Children.Clear();

        int? selectedSeasonFilter = null;
        if (SeasonFilterComboBox.SelectedItem is string selText)
        {
            if (selText.StartsWith("Season ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = selText.Split(' ');
                if (parts.Length > 1 && int.TryParse(parts[1], out int sNum))
                {
                    selectedSeasonFilter = sNum;
                }
            }
        }

        var visibleItems = selectedSeasonFilter.HasValue
            ? _allEpisodeItems.Where(x => x.SeasonNumber == selectedSeasonFilter.Value).ToList()
            : _allEpisodeItems;

        foreach (var item in visibleItems)
        {
            var card = new TvEpisodeQueueCard
            {
                Item = item
            };
            card.PlayRequested += OnCardPlayRequested;
            card.PlayNextRequested += OnCardPlayNextRequested;
            card.RemoveRequested += OnCardRemoveRequested;

            CardsPanel.Children.Add(card);
        }

        UpdateScrollButtons();
    }

    private void OnSeasonFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isProgrammaticSeasonChange) return;
        ApplyFilterAndRenderCards();
    }

    private void OnCardPlayRequested(object? sender, TvEpisodeQueueItem epItem)
    {
        var playback = AppServices.PlaybackViewModel;
        if (playback == null) return;

        // If the playback queue matches this episode series, jump to it directly
        var queue = playback.Session.Queue;
        int epIdx = queue.ToList().FindIndex(e =>
            e.Equals(epItem.Track) ||
            (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, epItem.Track.Id, StringComparison.Ordinal)) ||
            (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, epItem.Track.SourcePath, StringComparison.OrdinalIgnoreCase)));

        if (epIdx >= 0)
        {
            playback.PlayQueueItemAt(epIdx);
        }
        else
        {
            // Set the full series episodes into queue and play this one
            var allTracks = _allEpisodeItems.Select(x => x.Track).ToList();
            int newIdx = allTracks.IndexOf(epItem.Track);
            playback.SetQueue(allTracks, Math.Max(0, newIdx));
        }

        UpdateEpisodePlaybackStates();
        ScrollToCurrentEpisode();

    }

    private void OnCardPlayNextRequested(object? sender, TvEpisodeQueueItem epItem)
    {
        var playback = AppServices.PlaybackViewModel;
        if (playback == null) return;

        playback.Session.PlayNext(epItem.Track);
        UpdateEpisodePlaybackStates();
    }

    private void OnCardRemoveRequested(object? sender, TvEpisodeQueueItem epItem)
    {
        var playback = AppServices.PlaybackViewModel;
        if (playback == null) return;

        var queue = playback.Session.Queue;
        int idx = queue.ToList().FindIndex(e =>
            e.Equals(epItem.Track) ||
            (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, epItem.Track.Id, StringComparison.Ordinal)) ||
            (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, epItem.Track.SourcePath, StringComparison.OrdinalIgnoreCase)));

        if (idx >= 0)
        {
            playback.RemoveFromQueueAt(idx);
        }

        _allEpisodeItems.Remove(epItem);
        ApplyFilterAndRenderCards();
    }

    private void ScrollToCurrentEpisode()
    {
        if (CardsScrollViewer == null || CardsPanel == null) return;

        int activeIdx = -1;
        try
        {
            var cards = CardsPanel.Children.OfType<TvEpisodeQueueCard>().ToList();
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].Item?.IsCurrent == true)
                {
                    activeIdx = i;
                    break;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (activeIdx >= 0)
        {
            double cardWidth = 240.0 + 12.0; // card + spacing
            double targetOffset = Math.Max(0, (activeIdx * cardWidth) - 100.0);
            try
            {
                CardsScrollViewer.ChangeView(targetOffset, null, null);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void OnJumpToCurrentClicked(object sender, RoutedEventArgs e)
    {
        ScrollToCurrentEpisode();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void OnScrimTapped(object sender, TappedRoutedEventArgs e)
    {
        Hide();
    }

    private void OnAutoplayToggled(object sender, RoutedEventArgs e)
    {
        if (_isProgrammaticToggle) return;
        if (AppServices.Settings?.Current != null)
        {
            AppServices.Settings.Current.AutoAdvanceToNextTrack = AutoplayToggle.IsOn;
            AppServices.Settings.Save();
        }
    }

    private void OnCardsScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdateScrollButtons();
    }

    private void OnCardsScrollViewerPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (CardsScrollViewer == null) return;
        var pp = e.GetCurrentPoint(CardsScrollViewer);
        int delta = pp.Properties.MouseWheelDelta;
        if (delta != 0)
        {
            double step = delta > 0 ? -252.0 : 252.0;
            double target = Math.Clamp(CardsScrollViewer.HorizontalOffset + step, 0, CardsScrollViewer.ScrollableWidth);
            CardsScrollViewer.ChangeView(target, null, null);
            e.Handled = true;
            UpdateScrollButtons();
        }
    }

    private void OnScrollLeftClicked(object sender, RoutedEventArgs e)
    {
        if (CardsScrollViewer == null) return;
        double target = Math.Max(0, CardsScrollViewer.HorizontalOffset - 504.0);
        CardsScrollViewer.ChangeView(target, null, null);
        UpdateScrollButtons();
    }

    private void OnScrollRightClicked(object sender, RoutedEventArgs e)
    {
        if (CardsScrollViewer == null) return;
        double target = Math.Min(CardsScrollViewer.ScrollableWidth, CardsScrollViewer.HorizontalOffset + 504.0);
        CardsScrollViewer.ChangeView(target, null, null);
        UpdateScrollButtons();
    }

    private void UpdateScrollButtons()
    {
        if (CardsScrollViewer == null) return;
        double offset = CardsScrollViewer.HorizontalOffset;
        double max = CardsScrollViewer.ScrollableWidth;

        if (ScrollLeftButton != null)
        {
            ScrollLeftButton.Visibility = offset > 10.0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScrollRightButton != null)
        {
            ScrollRightButton.Visibility = (max > 0 && offset < max - 10.0) ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
