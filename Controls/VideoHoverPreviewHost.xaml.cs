using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Controls;

public sealed partial class VideoHoverPreviewHost : UserControl
{
    private static MediaPlayer? _sharedPlayer;
    private static readonly object _playerLock = new();
    private RoundedVideoPreviewPresenter? _roundedPreviewPresenter;

    private UIElement ActivePreviewVideoSurface =>
        (_roundedPreviewPresenter != null && !_roundedPreviewPresenter.IsUsingFallback && PreviewVideoSwapChainPanel != null)
            ? PreviewVideoSwapChainPanel
            : PreviewVideoPlayer;

    private void EnsureRoundedPreviewPresenter()
    {
        if (_roundedPreviewPresenter != null || PreviewVideoSwapChainPanel == null)
        {
            return;
        }

        _roundedPreviewPresenter = new RoundedVideoPreviewPresenter();
        _roundedPreviewPresenter.AttachPanel(PreviewVideoSwapChainPanel);
        _roundedPreviewPresenter.FirstFrameRendered += () =>
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_waitingForVideoFrameFadeIn && IsPreviewActive)
                {
                    _waitingForVideoFrameFadeIn = false;
                    FadeInVideoPlayer();
                }
            });
        };
        _roundedPreviewPresenter.FallbackRequested += () =>
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                try
                {
                    if (PreviewVideoSwapChainPanel != null)
                    {
                        PreviewVideoSwapChainPanel.Opacity = 0.0;
                        PreviewVideoSwapChainPanel.Visibility = Visibility.Collapsed;
                    }
                    if (PreviewVideoPlayer != null)
                    {
                        PreviewVideoPlayer.Visibility = Visibility.Visible;
                        PreviewVideoPlayer.SetMediaPlayer(GetOrCreateSharedPlayer());
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        };
    }

    private MediaCard? _activeSourceCard;
    private MediaItem? _activeItem;
    private CancellationTokenSource? _loadCts;
    private MediaSource? _activeMediaSource;
    private Stream? _activeFileStream;
    private Windows.Storage.Streams.IRandomAccessStream? _activeRandomAccessStream;
    private int _playbackLoadGeneration;
    private TypedEventHandler<MediaPlayer, object>? _activeMediaOpenedHandler;
    private TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs>? _activeMediaFailedHandler;
    private CancellationTokenSource? _episodesThumbnailCts;
    private System.ComponentModel.PropertyChangedEventHandler? _playbackViewModelPropertyChangedHandler;
    private EventHandler? _playbackStateChangedHandler;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    private readonly DispatcherTimer _loopTimer;
    private readonly DispatcherTimer _exitGraceTimer;
    private readonly DispatcherTimer _videoStartTimer;
    private readonly DispatcherTimer _watchdogTimer;
    private readonly DispatcherTimer _neighborHandoffTimer;
    private readonly DispatcherTimer _idlePlayerDisposeTimer;
    private IDisposable? _memoryTrimToken;
    private static readonly TimeSpan IdleSharedPlayerDisposeGrace = TimeSpan.FromSeconds(10);

    private TimeSpan _previewStart = TimeSpan.Zero;
    private TimeSpan _previewEnd = TimeSpan.FromSeconds(8);
    private DateTime _previewOpenTime = DateTime.MinValue;
    private bool _isPointerInsideHost;
    private bool _isMuted = true;
    private bool _isFlyoutOpen;
    private bool _isPreviewPlaybackFinished;
    private double _currentLeft = -1;
    private double _currentTop = -1;
    private double _originalTop = -1;
    private double _originalLeft = -1;
    private double _compactTargetWidth = 320.0;
    private double _compactTargetHeight = 296.0;
    private double _compactMediaHeight = 180.0;
    private bool _isExpanded;
    private MediaItem? _activePreviewEpisode;
    private MediaItem? _effectiveParentSeries;
    private MediaCard? _pendingHandoffCard;
    private DispatcherTimer? _episodeHoverDebounceTimer;
    private MediaItem? _pendingHoverEpisode;
    private string? _currentlyLoadedPath;

    private int _transitionGeneration;
    private int _ghostGeneration;
    private int _posterLoadGeneration;
    private BitmapImage? _pendingBackdropBitmap;
    private RoutedEventHandler? _backdropOpenedHandler;
    private ExceptionRoutedEventHandler? _backdropFailedHandler;
    private bool _isClosingAnimated;
    private bool _isCollapsingToCompact;
    private bool _isAnimatingCardClip;
    private bool _waitingForVideoFrameFadeIn;
    private DateTime _previewPlayInitiatedUtc = DateTime.MinValue;
    private CompositionGeometricClip? _activeCardClip;
    private CompositionRoundedRectangleGeometry? _activeCardClipGeom;
    private double _expandedLayoutLeft = -1;
    private double _expandedLayoutTop = -1;
    private double _expandedLayoutWidth = -1;
    private double _expandedLayoutHeight = -1;
    private ActiveMorphState _activeMorphState;
    private OutgoingGhostSlot? _primaryGhostSlot;
    private OutgoingGhostSlot? _secondaryGhostSlot;
    private int _nextGhostSlotIdx;

    private sealed class OutgoingGhostSlot
    {
        public required Border Root { get; init; }
        public required ImageBrush PosterBrush { get; init; }
        public required TextBlock TitleText { get; init; }
        public required TextBlock DurationText { get; init; }
        public RowDefinition? MediaRow { get; init; }
        public bool IsActive;
        public int Generation;
        public CompositionGeometricClip? Clip;
        public CompositionRoundedRectangleGeometry? ClipGeom;
    }

    private struct ActiveMorphState
    {
        public bool IsActive;
        public long StartTickMs;
        public double DurationMs;
        public Vector3 StartTranslation;
        public Vector3 EndTranslation;
        public Vector3 StartScale;
        public Vector3 EndScale;
        public Vector2 StartClipOffset;
        public Vector2 EndClipOffset;
        public Vector2 StartClipSize;
        public Vector2 EndClipSize;
        public bool HasClip;
        public bool UseCollapseEase;
    }

    public bool IsPreviewActive => _activeItem != null && Visibility == Visibility.Visible && !_isClosingAnimated;
    public bool IsClosingAnimated => _isClosingAnimated;
    public bool IsExpanded => _isExpanded;
    public MediaCard? ActiveSourceCard => _activeSourceCard;
    public bool IsPointerInsideHost => _isPointerInsideHost;
    public bool IsFlyoutOpen => _isFlyoutOpen;

    public bool IsElementInsideHost(DependencyObject? element)
    {
        if (element == null) return false;
        if (ReferenceEquals(element, this) || ReferenceEquals(element, CardBorder) || ReferenceEquals(element, RootContainer) || ReferenceEquals(element, CardContentGrid) || ReferenceEquals(element, MetadataContainerBorder)) return true;

        try
        {
            var current = element;
            while (current != null)
            {
                if (ReferenceEquals(current, this) || ReferenceEquals(current, CardBorder) || ReferenceEquals(current, RootContainer) || ReferenceEquals(current, CardContentGrid) || ReferenceEquals(current, MetadataContainerBorder))
                    return true;

                DependencyObject? parent = null;
                try
                {
                    parent = VisualTreeHelper.GetParent(current);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                if (parent == null && current is FrameworkElement fe)
                {
                    parent = fe.Parent;
                }

                current = parent;
            }
        }
        catch
        {
            // Fallback for detached visual tree nodes
        }
        return false;
    }

    public VideoHoverPreviewHost()
    {
        StartupProfiler.Mark("VHover.Start");
        InitializeComponent();
        StartupProfiler.Mark("VHover.InitComp");

        _loopTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.LoopIntervalMs) };
        _loopTimer.Tick += OnLoopTimerTick;

        _exitGraceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.ExitGraceMs) };
        _exitGraceTimer.Tick += OnExitGraceTimerTick;

        _videoStartTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.VideoStartDelayMs) };
        _videoStartTimer.Tick += OnVideoStartTimerTick;

        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.WatchdogIntervalMs) };
        _watchdogTimer.Tick += OnWatchdogTimerTick;

        _neighborHandoffTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.NeighborHandoffDelayMs) };
        _neighborHandoffTimer.Tick += OnNeighborHandoffTimerTick;

        _idlePlayerDisposeTimer = new DispatcherTimer { Interval = IdleSharedPlayerDisposeGrace };
        _idlePlayerDisposeTimer.Tick += OnIdlePlayerDisposeTimerTick;

        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("VideoHoverPreviewHost", tier =>
        {
            if (tier >= MemoryTrimTier.Deep || (tier == MemoryTrimTier.Normal && !IsPreviewActive))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!IsPreviewActive)
                    {
                        ReleaseIdleSharedPlayer();
                    }
                });
            }
        });

        _playbackViewModelPropertyChangedHandler = OnPlaybackViewModelPropertyChanged;
        AppServices.PlaybackViewModel.PropertyChanged += _playbackViewModelPropertyChangedHandler;

        _playbackStateChangedHandler = OnPlaybackStateChanged;
        AppServices.Playback.StateChanged += _playbackStateChangedHandler;

        CardBorder.SizeChanged += (s, e) => EnsureHardwareRoundedClip();
        MediaContainerBorder.SizeChanged += (s, e) => EnsureHardwareRoundedClip();
        this.PointerWheelChanged += (s, e) =>
        {
            if (!_isExpanded)
            {
                ClosePreview();
                MediaCard.NotifyScrollActivity();
            }
        };
        this.KeyDown += (s, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && Visibility == Visibility.Visible)
            {
                e.Handled = true;
                DismissPreviewAnimated();
            }
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureHardwareRoundedClip();
        EnsureRoundedPreviewPresenter();
        try
        {
            var player = GetOrCreateSharedPlayer();
            if (_roundedPreviewPresenter != null && !_roundedPreviewPresenter.IsUsingFallback)
            {
                _roundedPreviewPresenter.TryAttachPlayer(player);
                _roundedPreviewPresenter.EnsureSwapChainOnUiThread();
                if (PreviewVideoPlayer != null) PreviewVideoPlayer.Visibility = Visibility.Collapsed;
                if (PreviewVideoSwapChainPanel != null) PreviewVideoSwapChainPanel.Visibility = Visibility.Visible;
            }
            else
            {
                if (PreviewVideoSwapChainPanel != null) PreviewVideoSwapChainPanel.Visibility = Visibility.Collapsed;
                PreviewVideoPlayer.Visibility = Visibility.Visible;
                PreviewVideoPlayer.SetMediaPlayer(player);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (_playbackViewModelPropertyChangedHandler == null)
        {
            _playbackViewModelPropertyChangedHandler = OnPlaybackViewModelPropertyChanged;
            AppServices.PlaybackViewModel.PropertyChanged += _playbackViewModelPropertyChangedHandler;
        }

        if (_playbackStateChangedHandler == null)
        {
            _playbackStateChangedHandler = OnPlaybackStateChanged;
            AppServices.Playback.StateChanged += _playbackStateChangedHandler;
        }

        if (_memoryTrimToken == null)
        {
            _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("VideoHoverPreviewHost", tier =>
            {
                if (tier >= MemoryTrimTier.Deep || (tier == MemoryTrimTier.Normal && !IsPreviewActive))
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (!IsPreviewActive)
                        {
                            ReleaseIdleSharedPlayer();
                        }
                    });
                }
            });
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelNeighborHandoff();
        _idlePlayerDisposeTimer.Stop();
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        DetachPendingBackdropBitmapHandlers();

        if (_playbackViewModelPropertyChangedHandler != null)
        {
            AppServices.PlaybackViewModel.PropertyChanged -= _playbackViewModelPropertyChangedHandler;
            _playbackViewModelPropertyChangedHandler = null;
        }

        if (_playbackStateChangedHandler != null)
        {
            AppServices.Playback.StateChanged -= _playbackStateChangedHandler;
            _playbackStateChangedHandler = null;
        }

        _idlePlayerDisposeTimer.Stop();
        ClosePreview();
        _idlePlayerDisposeTimer.Stop();
        _roundedPreviewPresenter?.Dispose();
        _roundedPreviewPresenter = null;

        lock (_playerLock)
        {
            if (_sharedPlayer != null)
            {
                DetachPlayerEvents(_sharedPlayer);
                try { _sharedPlayer.MediaEnded -= OnPlayerMediaEnded; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _sharedPlayer = null;
            }
        }
    }

    private void OnIdlePlayerDisposeTimerTick(object? sender, object e)
    {
        _idlePlayerDisposeTimer.Stop();
        if (!IsPreviewActive)
        {
            ReleaseIdleSharedPlayer();
        }
    }

    private void ReleaseIdleSharedPlayer()
    {
        _idlePlayerDisposeTimer.Stop();
        try { PreviewVideoPlayer?.SetMediaPlayer(null); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        lock (_playerLock)
        {
            if (_sharedPlayer != null)
            {
                DetachPlayerEvents(_sharedPlayer);
                try { _sharedPlayer.MediaEnded -= OnPlayerMediaEnded; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _sharedPlayer = null;
            }
        }
    }

    private void OnPlaybackViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackViewModel.IsVideoPlayerActive) && AppServices.PlaybackViewModel.IsVideoPlayerActive)
        {
            DispatcherQueue?.TryEnqueue(() => ClosePreview());
        }
    }

    private void OnPlaybackStateChanged(object? sender, EventArgs e)
    {
        if (AppServices.Playback.IsPlaying && AppServices.Playback.CurrentTrack?.IsVideo == true)
        {
            DispatcherQueue?.TryEnqueue(() => ClosePreview());
        }
    }

    private static MediaPlayer GetOrCreateSharedPlayer()
    {
        lock (_playerLock)
        {
            if (_sharedPlayer == null)
            {
                _sharedPlayer = new MediaPlayer
                {
                    IsMuted = true,
                    Volume = 0.0,
                    AutoPlay = false
                };
                // Strictly decouple from Windows System Media Transport Controls (SMTC)
                _sharedPlayer.CommandManager.IsEnabled = false;
            }
            return _sharedPlayer;
        }
    }

    public void DisableAndReleasePreview()
    {
        ClosePreview();
        _roundedPreviewPresenter?.Dispose();
        _roundedPreviewPresenter = null;
        lock (_playerLock)
        {
            if (_sharedPlayer != null)
            {
                DetachPlayerEvents(_sharedPlayer);
                try { _sharedPlayer.MediaEnded -= OnPlayerMediaEnded; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _sharedPlayer.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _sharedPlayer = null;
            }
        }
    }

    internal static (double Width, double Height, double MediaHeight, double TopOffset) ComputeCompactPreviewDimensions(
        bool isHorizontal,
        double availableWidth,
        double availableHeight) =>
        HoverPreviewGeometryHelper.ComputeCompactPreviewDimensions(isHorizontal, availableWidth, availableHeight);

    public void ShowPreview(MediaCard sourceCard, MediaItem item)
    {
        if (AppServices.Settings?.Current?.EnableHoverVideoPreview == false) return;
        if (sourceCard == null || item == null || !item.IsVideo) return;
        if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;
        if (_isExpanded) return; // Stay on screen if currently in expanded modal view!
        if (!_isClosingAnimated && !_isCollapsingToCompact && ReferenceEquals(_activeItem, item) && Visibility == Visibility.Visible) return;
        _idlePlayerDisposeTimer.Stop();
        CancelNeighborHandoff();

        bool wasClosing = _isClosingAnimated;
        bool wasSameCard = ReferenceEquals(_activeSourceCard, sourceCard);
        bool wasSameItemClosing = wasClosing && ReferenceEquals(_activeItem, item);
        float recoverOpacity = 0.0f;
        if (wasSameItemClosing)
        {
            try
            {
                var existingVisual = ElementCompositionPreview.GetElementVisual(CardBorder);
                if (existingVisual != null)
                {
                    recoverOpacity = Math.Clamp(existingVisual.Opacity, 0.25f, 0.95f);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        // Capture outgoing card snapshot before clearing state so Card A collapses cleanly in-place
        // on OutgoingGhostBorder while Card B blooms directly at its own coordinates (Store-style).
        bool shouldSpawnOutgoingGhost = Visibility == Visibility.Visible &&
                                        _activeSourceCard != null &&
                                        !wasSameCard &&
                                        _currentLeft >= 0 &&
                                        _currentTop >= 0;
        bool isCardSwitch = shouldSpawnOutgoingGhost;
        bool outgoingWasVertical = shouldSpawnOutgoingGhost && _activeSourceCard?.CardOrientation != CardOrientation.Horizontal;
        MediaCard? outgoingSourceCard = shouldSpawnOutgoingGhost ? _activeSourceCard : null;
        ImageSource? outgoingPoster = null;
        AlignmentY outgoingPosterAlignmentY = outgoingWasVertical ? AlignmentY.Top : AlignmentY.Center;
        if (shouldSpawnOutgoingGhost)
        {
            float previewBorderVisualOp = 1.0f;
            try
            {
                if (PreviewPosterBorder != null)
                {
                    previewBorderVisualOp = ElementCompositionPreview.GetElementVisual(PreviewPosterBorder)?.Opacity ?? 1.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            bool usePrimaryPoster = PreviewPosterBorder == null ||
                                    (PreviewPosterBorder.Opacity >= 0.5 && previewBorderVisualOp >= 0.5f);
            outgoingPoster = usePrimaryPoster
                ? (PreviewPosterBrush?.ImageSource ?? PreviousPosterBrush?.ImageSource)
                : (PreviousPosterBrush?.ImageSource ?? PreviewPosterBrush?.ImageSource);
            outgoingPosterAlignmentY = usePrimaryPoster
                ? (PreviewPosterBrush?.AlignmentY ?? (outgoingWasVertical ? AlignmentY.Top : AlignmentY.Center))
                : (PreviousPosterBrush?.AlignmentY ?? AlignmentY.Top);
        }
        string outgoingTitle = shouldSpawnOutgoingGhost ? (TitleText?.Text ?? string.Empty) : string.Empty;
        string outgoingDuration = shouldSpawnOutgoingGhost ? (DurationText?.Text ?? string.Empty) : string.Empty;
        double outgoingLeft = _currentLeft;
        double outgoingTop = _currentTop;
        double defaultOutW = _compactTargetWidth > 0 ? _compactTargetWidth : 320.0;
        double defaultOutH = _compactTargetHeight > 0 ? _compactTargetHeight : 296.0;
        double outgoingW = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : defaultOutW);
        double outgoingH = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : defaultOutH);
        double outgoingMediaH = _compactMediaHeight > 0 ? _compactMediaHeight : (outgoingWasVertical ? 180.0 : 166.0);
        Brush? outgoingBg = shouldSpawnOutgoingGhost ? CardBorder.Background : null;
        Brush? outgoingStroke = shouldSpawnOutgoingGhost ? (CardOuterStrokeBorder?.BorderBrush ?? CardBorder.BorderBrush) : null;
        CornerRadius outgoingRadius = shouldSpawnOutgoingGhost ? CardBorder.CornerRadius : default;
        Brush? outgoingTitleFg = shouldSpawnOutgoingGhost ? TitleText?.Foreground : null;
        Brush? outgoingDurationFg = shouldSpawnOutgoingGhost ? DurationText?.Foreground : null;
        float outgoingStartOpacity = 1.0f;
        if (shouldSpawnOutgoingGhost && (wasClosing || _activeMorphState.IsActive))
        {
            try
            {
                var ev = ElementCompositionPreview.GetElementVisual(CardBorder);
                if (ev != null) outgoingStartOpacity = Math.Clamp(ev.Opacity, 0.0f, 1.0f);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        // Cancel any active morph / closing / collapse transition before setting up the new card
        _transitionGeneration++;
        _isClosingAnimated = false;
        _isCollapsingToCompact = false;
        _waitingForVideoFrameFadeIn = false;
        _activeMorphState.IsActive = false;
        EnsureCardHitTestEnabled(true);
        CardBorder.RenderTransform = null;

        // 1. Immediately stop pending video load and active timers from previous card
        _videoStartTimer.Stop();
        _loopTimer.Stop();
        if (LoopProgressBar != null)
        {
            LoopProgressBar.Visibility = Visibility.Collapsed;
            LoopProgressBar.Value = 0;
        }
        _roundedPreviewPresenter?.ResetForNewItem();
        _roundedPreviewPresenter?.SetActive(false);
        var activeSurface = ActivePreviewVideoSurface;
        if (activeSurface != null)
        {
            activeSurface.Visibility = Visibility.Visible;
            activeSurface.Opacity = 0.0;
            try
            {
                var vpVisual = ElementCompositionPreview.GetElementVisual(activeSurface);
                if (vpVisual != null)
                {
                    vpVisual.StopAnimation("Opacity");
                    vpVisual.Opacity = 0.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (PreviewVideoPlayer != null && !ReferenceEquals(activeSurface, PreviewVideoPlayer))
        {
            PreviewVideoPlayer.Opacity = 0.0;
            PreviewVideoPlayer.Visibility = Visibility.Collapsed;
        }

        // Safely unhook previous source card selection listener & restore covered title visibility
        if (_activeSourceCard != null)
        {
            try { _activeSourceCard.SetHoveredTitleHidden(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            if (!wasSameCard)
            {
                try { _activeSourceCard.ResetHoverVisuals(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            try { _activeSourceCard.SelectionChanged -= OnSourceCardSelectionChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _activeSourceCard = null;
        }

        // Safely pause previous playback and detach source before stream cleanup to prevent Media Foundation pipeline corruption
        if (_sharedPlayer != null)
        {
            DetachPlayerEvents(_sharedPlayer);
            try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        CleanupActiveSources();

        // 2. Cancel previous load safely
        var oldCts = _loadCts;
        _loadCts = new CancellationTokenSource();
        try { oldCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        _previewOpenTime = DateTime.UtcNow;
        _isPointerInsideHost = true;
        _exitGraceTimer.Stop();
        _watchdogTimer.Start();
        RequestedTheme = ThemeHelper.GetEffectiveElementTheme();
        EnsureHardwareRoundedClip();

        // Ensure parent and bounds are ready before hiding/masking the source card title
        if (Parent is not FrameworkElement parent || parent.ActualWidth <= 0 || parent.ActualHeight <= 0)
        {
            return;
        }

        // Calculate card coordinates relative to parent overlay
        GeneralTransform transform;
        try
        {
            transform = sourceCard.TransformToVisual(parent);
        }
        catch
        {
            return;
        }

        _activeSourceCard = sourceCard;
        _activeItem = item;
        try { sourceCard.SetHoveredTitleHidden(true); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        UpdateHoveredSourceMask(sourceCard);

        double srcWidth = sourceCard.ActualWidth > 0
            ? sourceCard.ActualWidth
            : (sourceCard.CardWidth > 0 ? sourceCard.CardWidth : 150.0);
        double srcHeight = sourceCard.ActualHeight > 0
            ? sourceCard.ActualHeight
            : (sourceCard.CardHeight > 0 ? sourceCard.CardHeight : 225.0);

        var cardRect = transform.TransformBounds(new Rect(0, 0, srcWidth, srcHeight));
        if (cardRect.Width <= 0) cardRect.Width = srcWidth;
        if (cardRect.Height <= 0) cardRect.Height = srcHeight;

        bool isHorizontalSource = sourceCard.CardOrientation == CardOrientation.Horizontal;
        var (targetWidth, targetHeight, targetMediaHeight, topOffset) = ComputeCompactPreviewDimensions(
            isHorizontalSource,
            parent.ActualWidth,
            parent.ActualHeight);
        _compactTargetWidth = targetWidth;
        _compactTargetHeight = targetHeight;
        _compactMediaHeight = targetMediaHeight;

        double cardCenterX = cardRect.X + (cardRect.Width / 2.0);
        double left = cardCenterX - (targetWidth / 2.0);
        double top = cardRect.Y + topOffset;

        double minLeft = 12.0;
        if (App.MainWindowInstance?.RootNavigationView is NavigationView nav && nav.IsPaneVisible)
        {
            minLeft = Math.Max(minLeft, (nav.IsPaneOpen ? nav.OpenPaneLength : nav.CompactPaneLength) + 8.0);
        }

        double maxRight = parent.ActualWidth - 12.0;
        double maxBottom = parent.ActualHeight - 78.0; // Reserve space for TransportBar

        // If centering over the card causes the preview to push into the navigation pane / window left margin,
        // or if it shifts off the card's anchor, keep it anchored over the card instead of shoving it to the left window edge!
        if (left < minLeft || left < 12.0)
        {
            left = Math.Max(minLeft, cardRect.X);
        }
        else if (cardRect.X < minLeft + 24.0 && left < cardRect.X)
        {
            // For the first card near the navigation pane, align flush with the card's left edge
            left = Math.Max(minLeft, cardRect.X);
        }

        if (left + targetWidth > maxRight)
        {
            left = Math.Max(minLeft, maxRight - targetWidth);
        }

        if (top < 12.0) top = 12.0;
        if (top + targetHeight > maxBottom) top = Math.Max(12.0, maxBottom - targetHeight);

        _currentLeft = left;
        _currentTop = top;
        _originalTop = top;
        _originalLeft = left;
        _isExpanded = false;

        MediaItem? effectiveSeries = null;
        if (item.IsSeries && item.Episodes?.Count > 0)
        {
            effectiveSeries = item;
            _activePreviewEpisode = item.Episodes[0];
        }
        else
        {
            _activePreviewEpisode = null;
            if (!string.IsNullOrEmpty(item.SeriesTitle))
            {
                effectiveSeries = AppServices.VideoViewModel.FilteredVideos?.FirstOrDefault(s =>
                    s.IsSeries && string.Equals(s.Title, item.SeriesTitle, StringComparison.OrdinalIgnoreCase));
            }
            if (effectiveSeries == null)
            {
                effectiveSeries = AppServices.VideoViewModel.FilteredVideos?.FirstOrDefault(s =>
                    s.IsSeries && s.Episodes?.Any(e => e.Equals(item) || e.Id == item.Id || (!string.IsNullOrEmpty(e.SourcePath) && e.SourcePath == item.SourcePath)) == true);
            }
            if (effectiveSeries == null)
            {
                var tvInfo = TvShowHelper.ExtractTvEpisodeInfo(item);
                if (tvInfo != null)
                {
                    effectiveSeries = AppServices.VideoViewModel.FilteredVideos?.FirstOrDefault(s =>
                        s.IsSeries && string.Equals(s.Title, tvInfo.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                }
            }
            if (effectiveSeries == null)
            {
                // Robust fallback for Home Page / Recently Played: query consolidated library directly
                var allConsolidated = TvShowHelper.ConsolidateVideoLibrary(MediaLibraryService.VideoTracks);
                effectiveSeries = allConsolidated.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                    e.Equals(item) ||
                    (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, item.Id, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);

                if (effectiveSeries == null)
                {
                    var tvInfo = TvShowHelper.ExtractTvEpisodeInfo(item);
                    if (tvInfo != null)
                    {
                        effectiveSeries = allConsolidated.FirstOrDefault(s => s.IsSeries && string.Equals(s.Title, tvInfo.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            if (effectiveSeries?.Episodes?.Count > 0)
            {
                _activePreviewEpisode = effectiveSeries.Episodes.FirstOrDefault(e =>
                    e.Equals(item) ||
                    (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase)))
                    ?? effectiveSeries.Episodes[0];
            }
        }
        _effectiveParentSeries = effectiveSeries;

        bool canExpand = (effectiveSeries?.Episodes?.Count > 0) || item.IsVideo;
        if (EpisodesDropdownIcon != null)
        {
            EpisodesDropdownIcon.Glyph = "\uE70D";
            EpisodesDropdownIcon.RenderTransform = null;
        }
        if (EpisodesDropdownButton != null)
        {
            ToolTipService.SetToolTip(EpisodesDropdownButton, "Expand");
            EpisodesDropdownButton.Visibility = canExpand ? Visibility.Visible : Visibility.Collapsed;
        }
        if (EpisodesSectionBorder != null) EpisodesSectionBorder.Visibility = Visibility.Collapsed;
        ClearEpisodesList();
        ApplyHoverCornerGeometry();
        if (MediaRowDefinition != null) MediaRowDefinition.Height = new GridLength(_compactMediaHeight);
        if (TitleText != null) TitleText.FontSize = 13;
        if (DurationText != null) DurationText.FontSize = 11;
        if (QualityPillText != null) QualityPillText.FontSize = 9;
        if (HdrPillText != null) HdrPillText.FontSize = 9;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Margin = new Thickness(0);
        Width = double.NaN;
        Height = double.NaN;

        CardBorder.HorizontalAlignment = HorizontalAlignment.Left;
        CardBorder.VerticalAlignment = VerticalAlignment.Top;
        CardBorder.Margin = new Thickness(left, top, 0, 0);
        CardBorder.Width = targetWidth;
        CardBorder.Height = targetHeight;

        if (ModalDismissBackdrop != null)
        {
            ModalDismissBackdrop.Visibility = Visibility.Collapsed;
            ModalDismissBackdrop.Opacity = 0.0;
        }

        // Populate Metadata & Badges
        if (TitleText != null) TitleText.Text = item.Title ?? "Unknown Title";

        // Seasons or Duration
        if (DurationText != null)
        {
            if (item.IsSeries && item.Episodes?.Count > 0)
            {
                DurationText.Text = item.Episodes.Count == 1 ? "1 Episode" : $"{item.Episodes.Count} Episodes";
            }
            else if (item.Duration > TimeSpan.Zero)
            {
                if (item.Duration.TotalHours >= 1)
                {
                    DurationText.Text = $"{(int)item.Duration.TotalHours}h {item.Duration.Minutes}m";
                }
                else
                {
                    DurationText.Text = $"{item.Duration.Minutes}m";
                }
            }
            else
            {
                DurationText.Text = !string.IsNullOrWhiteSpace(item.ReleaseYear) ? item.ReleaseYear : "1 Season";
            }
        }

        // Quality Badge (HD / 4K)
        bool is4K = item.Resolution?.Contains("4K", StringComparison.OrdinalIgnoreCase) == true ||
                    item.Resolution?.StartsWith("3840", StringComparison.OrdinalIgnoreCase) == true;
        if (QualityPillText != null) QualityPillText.Text = is4K ? "4K" : "HD";

        ApplyPreviewPosterAndBackdrop(sourceCard, item);

        // Badges
        bool showRemoteLumexBadge = item.IsLumexStream && !string.Equals(item.Album, "Lumex Local Share", StringComparison.Ordinal);
        if (LumexBadgeBorder != null) LumexBadgeBorder.Visibility = showRemoteLumexBadge ? Visibility.Visible : Visibility.Collapsed;
        bool showLumexRemove = item.IsLumexStream &&
            App.MainWindowInstance?.ContentFrame?.Content is Pages.LumexPage &&
            AppServices.LumexViewModel?.FindPooledCardForMedia(item)?.CanRemoveLocal == true;
        if (LumexRemoveButton != null) LumexRemoveButton.Visibility = showLumexRemove ? Visibility.Visible : Visibility.Collapsed;
        if (PreviewSelectButton != null) PreviewSelectButton.Visibility = showLumexRemove ? Visibility.Collapsed : Visibility.Visible;
        bool hasHdr = !string.IsNullOrWhiteSpace(item.HdrFormat) &&
                      !item.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase);
        if (HdrBadgeBorder != null) HdrBadgeBorder.Visibility = hasHdr ? Visibility.Visible : Visibility.Collapsed;
        if (HdrPillBorder != null) HdrPillBorder.Visibility = hasHdr ? Visibility.Visible : Visibility.Collapsed;
        if (hasHdr)
        {
            if (HdrBadgeText != null) HdrBadgeText.Text = item.HdrFormat!;
            if (HdrPillText != null) HdrPillText.Text = item.HdrFormat!;
        }

        UpdateResolutionBadgeFromString(item.Resolution);

        // Synchronize selection state with source card and item
        _isFlyoutOpen = false;
        _isPreviewPlaybackFinished = false;
        bool initialSelected = sourceCard.IsSelected || item.IsSelected;
        if (sourceCard.IsSelected != initialSelected) sourceCard.IsSelected = initialSelected;
        if (item.IsSelected != initialSelected) item.IsSelected = initialSelected;
        UpdateSelectionVisuals(initialSelected);

        sourceCard.SelectionChanged -= OnSourceCardSelectionChanged;
        sourceCard.SelectionChanged += OnSourceCardSelectionChanged;

        // Synchronize backdrop material and accent color without dirtying UIElement.Translation pre-morph
        ApplyBackdropTheming(deferTranslationUpdate: true);

        // Mute state
        _isMuted = true;
        UpdateMuteVisuals();

        // Make visible, collapse any outgoing card ghost independently in-place, and bloom new card at its anchor
        Visibility = Visibility.Visible;
        if (shouldSpawnOutgoingGhost && outgoingStartOpacity > 0.02f)
        {
            StartOutgoingGhostCollapse(
                outgoingSourceCard,
                parent,
                outgoingLeft,
                outgoingTop,
                outgoingW,
                outgoingH,
                outgoingMediaH,
                outgoingWasVertical,
                outgoingPoster,
                outgoingPosterAlignmentY,
                outgoingTitle,
                outgoingDuration,
                outgoingBg,
                outgoingStroke,
                outgoingRadius,
                outgoingTitleFg,
                outgoingDurationFg,
                outgoingStartOpacity);
        }

        Rect sourceAnchor = TryGetSourceMediaRect(sourceCard, parent, out Rect measuredAnchor)
            ? measuredAnchor
            : cardRect;
        PlayEntranceAnimation(sourceAnchor, left, top, targetWidth, targetHeight, isHorizontalSource, isCardSwitch, recoverOpacity);

        var previewTarget = _activePreviewEpisode ?? item;
        CalculatePreviewOffsets(previewTarget);

        // Phase 2: Start debounced video loading timer (only fires if user dwells on this card)
        _videoStartTimer.Start();
    }

    private void CalculatePreviewOffsets(MediaItem item)
    {
        var totalSec = item.Duration.TotalSeconds;
        double startSec = 0;
        if (totalSec > 20.0)
        {
            var hash = Math.Abs((item.Title ?? string.Empty).GetHashCode());
            var ratio = 0.12 + ((hash % 16) / 100.0); // 12% to 28% (avoids intro logos and opening themes)
            startSec = Math.Min(totalSec * ratio, Math.Max(0, totalSec - 12.0));
        }

        _previewStart = TimeSpan.FromSeconds(startSec);
        _previewEnd = _previewStart + TimeSpan.FromSeconds(12.0); // 12 seconds rich preview
        if (item.Duration > TimeSpan.Zero && _previewEnd > item.Duration)
        {
            _previewEnd = item.Duration;
            if (_previewEnd <= _previewStart)
            {
                _previewStart = TimeSpan.FromSeconds(Math.Max(0, totalSec - 12.0));
            }
        }
    }

    private async void OnVideoStartTimerTick(object? sender, object e)
    {
        try
        {
            _videoStartTimer.Stop();
            var currentItem = _activeItem;
            var currentCard = _activeSourceCard;
            if (currentItem == null || currentCard == null || !IsPreviewActive) return;

            var ct = _loadCts?.Token ?? CancellationToken.None;
            if (ct.IsCancellationRequested) return;

            var previewItem = _activePreviewEpisode ?? currentItem;
            await StartPreviewPlaybackAsync(previewItem, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnVideoStartTimerTick] Error: {ex.Message}");
        }
    }

    private async Task StartPreviewPlaybackAsync(MediaItem targetItem, CancellationToken ct)
    {
        if (targetItem == null || !IsPreviewActive) return;
        if (targetItem.IsLumexStream &&
            (string.IsNullOrWhiteSpace(targetItem.SourcePath) ||
             string.Equals(targetItem.Album, "Lumex P2P", StringComparison.Ordinal) ||
             targetItem.SourcePath.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;

        var path = targetItem.SourcePath ?? targetItem.FilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = _activeItem?.SourcePath ?? _activeItem?.FilePath;
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var player = GetOrCreateSharedPlayer();
            EnsureRoundedPreviewPresenter();
            try
            {
                bool useRoundedSwapChain = _roundedPreviewPresenter != null &&
                                           !_roundedPreviewPresenter.IsUsingFallback &&
                                           _roundedPreviewPresenter.TryAttachPlayer(player);
                if (useRoundedSwapChain)
                {
                    if (PreviewVideoPlayer != null) PreviewVideoPlayer.Visibility = Visibility.Collapsed;
                    if (PreviewVideoSwapChainPanel != null) PreviewVideoSwapChainPanel.Visibility = Visibility.Visible;
                    _roundedPreviewPresenter!.EnsureSwapChainOnUiThread();
                    _roundedPreviewPresenter.SetActive(true);
                }
                else
                {
                    if (PreviewVideoSwapChainPanel != null) PreviewVideoSwapChainPanel.Visibility = Visibility.Collapsed;
                    PreviewVideoPlayer.Visibility = Visibility.Visible;
                    PreviewVideoPlayer.SetMediaPlayer(player);
                }
                player.Volume = 0.0;
                player.IsMuted = true;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            DetachPlayerEvents(player);
            CleanupActiveSources();
            int loadGen = Volatile.Read(ref _playbackLoadGeneration);
            _currentlyLoadedPath = null;

            var mediaResult = await PreviewPlaybackCoordinator.CreateMediaSourceForPathAsync(path, ct);
            if (ct.IsCancellationRequested || !IsPreviewActive || loadGen != Volatile.Read(ref _playbackLoadGeneration) || mediaResult.Source == null)
            {
                try { mediaResult.Source?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { mediaResult.RandomAccessStream?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { mediaResult.FileStream?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                return;
            }

            _activeMediaSource = mediaResult.Source;
            _activeRandomAccessStream = mediaResult.RandomAccessStream;
            _activeFileStream = mediaResult.FileStream;
            _currentlyLoadedPath = path;

            CalculatePreviewOffsets(targetItem);

            TypedEventHandler<MediaPlayer, object>? openedHandler = null;
            openedHandler = (sender, args) =>
            {
                var current = Interlocked.Exchange(ref _activeMediaOpenedHandler, null);
                if (current != null)
                {
                    try { sender.MediaOpened -= current; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                if (ct.IsCancellationRequested || loadGen != Volatile.Read(ref _playbackLoadGeneration)) return;

                App.MainDispatcher?.TryEnqueue(() =>
                {
                    if (ct.IsCancellationRequested || !IsPreviewActive) return;

                    try
                    {
                        var session = player.PlaybackSession;
                        if (session != null)
                        {
                            uint natW = 0;
                            uint natH = 0;
                            try
                            {
                                natW = session.NaturalVideoWidth;
                                natH = session.NaturalVideoHeight;
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                            if (natW > 0 && natH > 0)
                            {
                                UpdateResolutionBadge(natW, natH);
                                if (string.IsNullOrEmpty(targetItem.Resolution) || targetItem.Resolution == "Unknown")
                                {
                                    targetItem.Resolution = $"{natW}x{natH}";
                                }
                            }

                            try
                            {
                                if (targetItem.Duration <= TimeSpan.Zero && session.NaturalDuration > TimeSpan.Zero)
                                {
                                    targetItem.Duration = session.NaturalDuration;
                                    if (DurationText != null)
                                    {
                                        DurationText.Text = targetItem.Duration.TotalHours >= 1
                                            ? $"{(int)targetItem.Duration.TotalHours}h {targetItem.Duration.Minutes}m"
                                            : $"{targetItem.Duration.Minutes}m";
                                    }
                                }
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                            try
                            {
                                session.Position = _previewStart;
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }

                        try
                        {
                            player.IsMuted = _isMuted;
                            player.Volume = _isMuted ? 0.0 : 0.45;
                            player.Play();
                            _previewPlayInitiatedUtc = DateTime.UtcNow;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                        _isPreviewPlaybackFinished = false;
                        EnsureHardwareRoundedClip();
                        bool swapChainReady = _roundedPreviewPresenter != null &&
                                              !_roundedPreviewPresenter.IsUsingFallback &&
                                              _roundedPreviewPresenter.HasRenderedFirstFrame;
                        if (_roundedPreviewPresenter != null && !_roundedPreviewPresenter.IsUsingFallback)
                        {
                            // Wait strictly until RoundedVideoPreviewPresenter renders a real decoded frame so
                            // slow 4K HDR10/DV clips never expose a solid black swapchain over the poster.
                            if (swapChainReady)
                            {
                                _waitingForVideoFrameFadeIn = false;
                                FadeInVideoPlayer();
                            }
                            else
                            {
                                _waitingForVideoFrameFadeIn = true;
                            }
                            _loopTimer.Start();
                        }
                        else if (_previewStart <= TimeSpan.FromMilliseconds(150))
                        {
                            _waitingForVideoFrameFadeIn = false;
                            _loopTimer.Start();
                            FadeInVideoPlayer();
                        }
                        else
                        {
                            _waitingForVideoFrameFadeIn = true;
                            _loopTimer.Start();
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[VideoHoverPreview] MediaOpened callback error: {ex.Message}");
                    }
                });
            };

            _activeMediaOpenedHandler = openedHandler;

            _activeMediaFailedHandler = (sender, args) =>
            {
                var current = Interlocked.Exchange(ref _activeMediaFailedHandler, null);
                if (current != null)
                {
                    try { sender.MediaFailed -= current; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                Debug.WriteLine($"[VideoHoverPreview] MediaPlayer error: {args.Error} ({args.ErrorMessage})");
            };

            player.MediaOpened += _activeMediaOpenedHandler;
            player.MediaFailed += _activeMediaFailedHandler;
            player.MediaEnded -= OnPlayerMediaEnded;
            player.MediaEnded += OnPlayerMediaEnded;

            try
            {
                player.Source = _activeMediaSource;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[VideoHoverPreview] Error setting player source: {ex.Message}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VideoHoverPreview] Video load failed: {ex.Message}");
        }
    }

    private void EnsureHardwareRoundedClip()
    {
        try
        {
            // Clear any XAML rectangular or geometric clips
            CardBorder.Clip = null;
            CardContentGrid.Clip = null;
            MediaContainerBorder.Clip = null;
            PreviewVideoPlayer.Clip = null;
            PreviewPosterBorder.Clip = null;
            PreviousPosterBorder.Clip = null;

            if (!_isAnimatingCardClip)
            {
                var cardVisual = ElementCompositionPreview.GetElementVisual(CardBorder);
                if (cardVisual != null) cardVisual.Clip = null;
            }

            var gridVisual = ElementCompositionPreview.GetElementVisual(CardContentGrid);
            if (gridVisual != null) gridVisual.Clip = null;

            var containerVisual = ElementCompositionPreview.GetElementVisual(MediaContainerBorder);
            if (containerVisual != null) containerVisual.Clip = null;

            var playerVisual = ElementCompositionPreview.GetElementVisual(PreviewVideoPlayer);
            if (playerVisual != null) playerVisual.Clip = null;

            if (PreviewVideoSwapChainPanel != null)
            {
                PreviewVideoSwapChainPanel.Clip = null;
                var scVisual = ElementCompositionPreview.GetElementVisual(PreviewVideoSwapChainPanel);
                if (scVisual != null) scVisual.Clip = null;
            }

            var posterVisual = ElementCompositionPreview.GetElementVisual(PreviewPosterBorder);
            if (posterVisual != null) posterVisual.Clip = null;

            var prevPosterVisual = ElementCompositionPreview.GetElementVisual(PreviousPosterBorder);
            if (prevPosterVisual != null) prevPosterVisual.Clip = null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EnsureHardwareRoundedClip] Error: {ex.Message}");
        }
    }

    private static float GetTargetShadowTranslationZ() => GetTargetShadowTranslation().Z;

    private static System.Numerics.Vector3 GetTargetShadowTranslation()
    {
        var backdrop = AppServices.Settings.Current.BackdropType;
        bool elevated = backdrop == Models.AppThemeBackdrop.CinematicAdaptive
            || (backdrop == Models.AppThemeBackdrop.BackdropStudio &&
                ((AppServices.Settings?.Current?.StudioCanvas ?? Models.StudioCanvasStyle.SolidLayer) == Models.StudioCanvasStyle.SolidLayer
                 || Services.Theme.WindowBackdropManager.ResolveStudioWindowBase() != Models.AppThemeBackdrop.Solid));
        return elevated
            ? new System.Numerics.Vector3(0, 0, 32)
            : System.Numerics.Vector3.Zero;
    }

    public void RefreshBackdropTheming()
    {
        ApplyBackdropTheming();
    }

    private ThemeShadow? _cardThemeShadow;
    private SolidColorBrush? _transparentCardBrush;

    private void ApplyBackdropTheming(bool deferTranslationUpdate = false)
    {
        var theme = ThemeHelper.GetEffectiveElementTheme();
        bool isLight = theme == ElementTheme.Light;
        var backdrop = AppServices.Settings.Current.BackdropType;
        Helpers.LumenAppTextStyler.ApplyOrRestore(this, enable: backdrop == Models.AppThemeBackdrop.Lumen);

        Brush cardBg;
        Brush strokeBrush;

        switch (backdrop)
        {
            case Models.AppThemeBackdrop.MicaAlt:
            case Models.AppThemeBackdrop.Mica:
            case Models.AppThemeBackdrop.Acrylic:
            case Models.AppThemeBackdrop.Fluent:
                // Use translucent frosted Acrylic on Fluent as well (matching Mica/MicaAlt/Acrylic hover preview cards)
                var resolvedPreviewBackdrop = backdrop == Models.AppThemeBackdrop.Fluent
                    ? Models.AppThemeBackdrop.MicaAlt
                    : backdrop;
                cardBg = ThemeHelper.GetUnifiedAcrylicSurfaceBrush(resolvedPreviewBackdrop, isLight, forPopupOverDesktopAcrylic: false);
                strokeBrush = ThemeHelper.GetUnifiedAcrylicBorderBrush(resolvedPreviewBackdrop, isLight, elevatedOverVideo: false);
                break;

            case Models.AppThemeBackdrop.Lumen:
                // Lumen (Lumen): Use transparent/lightweight tint underlay when UI snapshot covers the card
                // to avoid stacking compositor AcrylicBrush blur directly behind BottomGlassRefractionHost.
                bool hasUiBackdropCoverage =
                    !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                    Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
                    App.MainWindowInstance?.IsVideoPlaybackActive != true &&
                    Services.Display.LumenUiBackdropService.Instance.HasUiSnapshot;
                cardBg = hasUiBackdropCoverage
                    ? (_transparentCardBrush ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent))
                    : CreateLumenPreviewAcrylicBrush(isLight);
                strokeBrush = ThemeHelper.GetFlyoutBorderBrush(Models.AppThemeBackdrop.Lumen, theme);
                break;

            case Models.AppThemeBackdrop.CinematicAdaptive:
                // Cinematic Adaptive: Obsidian frosted Acrylic + 32px shadow during video, Light/Dark frosted Acrylic when idle
                bool isVideoActive = App.MainWindowInstance?.IsVideoPlaybackActive == true;
                cardBg = ThemeHelper.GetUnifiedAcrylicSurfaceBrush(Models.AppThemeBackdrop.CinematicAdaptive, isLight, forPopupOverDesktopAcrylic: false);
                strokeBrush = ThemeHelper.GetUnifiedAcrylicBorderBrush(Models.AppThemeBackdrop.CinematicAdaptive, isLight, elevatedOverVideo: isVideoActive);
                break;

            case Models.AppThemeBackdrop.BackdropStudio:
                var studioKind = Services.Theme.WindowBackdropManager.ResolveStudioWindowBase();
                cardBg = ThemeHelper.GetUnifiedAcrylicSurfaceBrush(studioKind, isLight, forPopupOverDesktopAcrylic: false);
                strokeBrush = ThemeHelper.GetUnifiedAcrylicBorderBrush(studioKind, isLight, elevatedOverVideo: false);
                break;

            case Models.AppThemeBackdrop.Solid:
            default:
                // Solid: Pure 100% opaque elevated surfaces matching the Solid window theme
                cardBg = ThemeHelper.GetUnifiedAcrylicSurfaceBrush(Models.AppThemeBackdrop.Solid, isLight, forPopupOverDesktopAcrylic: false);
                strokeBrush = ThemeHelper.GetUnifiedAcrylicBorderBrush(Models.AppThemeBackdrop.Solid, isLight, elevatedOverVideo: false);
                break;
        }

        ApplyHoverCornerGeometry();
        if (backdrop == Models.AppThemeBackdrop.Lumen)
        {
            _cardThemeShadow ??= CardBorder.Shadow as ThemeShadow;
            CardBorder.Shadow = null;
        }
        else if (CardBorder.Shadow == null)
        {
            CardBorder.Shadow = _cardThemeShadow ??= new ThemeShadow();
        }
        if (!deferTranslationUpdate)
        {
            CardBorder.Translation = GetTargetShadowTranslation();
        }
        CardBorder.Background = cardBg;
        if (CardOuterStrokeBorder != null)
        {
            CardBorder.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            CardBorder.BorderThickness = new Thickness(0);
            CardOuterStrokeBorder.BorderBrush = strokeBrush;
        }
        else
        {
            CardBorder.BorderBrush = strokeBrush;
        }
        if (MetadataContainerBorder != null)
        {
            MetadataContainerBorder.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        if (EpisodesSectionBorder != null && backdrop == Models.AppThemeBackdrop.Lumen)
        {
            EpisodesSectionBorder.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        UpdateBottomGlassRefractionHost(backdrop == Models.AppThemeBackdrop.Lumen);

        // Fluent action buttons & typography theming for both Light & Dark modes
        var textPrimary = isLight
            ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(240, 20, 20, 24))
            : new SolidColorBrush(Microsoft.UI.Colors.White);
        var textSecondary = isLight
            ? new SolidColorBrush(backdrop == Models.AppThemeBackdrop.Lumen
                ? Microsoft.UI.ColorHelper.FromArgb(228, 36, 40, 50)
                : Microsoft.UI.ColorHelper.FromArgb(200, 90, 90, 95))
            : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(200, 200, 200, 200));

        bool useGlassControls = backdrop == Models.AppThemeBackdrop.Lumen;
        var (actionBtnBg, actionBtnBorder) = GetPreviewActionButtonColors(isLight);
        var (muteBtnBg, muteBtnBorder) = GetPreviewMuteButtonColors(isLight);
        var (playBtnBg, playBtnBorder) = GetPreviewPlayButtonColors(isLight);

        if (TitleText != null) TitleText.Foreground = textPrimary;
        if (DurationText != null) DurationText.Foreground = textSecondary;
        if (QualityPillText != null) QualityPillText.Foreground = textPrimary;
        if (QualityPillBorder != null)
        {
            QualityPillBorder.BorderBrush = useGlassControls
                ? (isLight ? s_glassPillBorderLight ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(110, 18, 24, 34))
                           : s_glassPillBorderDark ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(148, 255, 255, 255)))
                : actionBtnBorder;
        }
        if (EpisodesCountSubtitle != null) EpisodesCountSubtitle.Foreground = textSecondary;

        var defaultIconBrush = GetPreviewDefaultIconBrush(isLight, useGlassControls);

        ApplyPreviewButtonStyle(PlayButton, useGlassControls, isPlayButton: true);
        if (PlayButton != null)
        {
            if (useGlassControls)
            {
                PlayButton.Background = playBtnBg;
                PlayButton.BorderBrush = playBtnBorder;
                PlayButton.BorderThickness = new Thickness(0);
            }
            else
            {
                PlayButton.ClearValue(Button.BackgroundProperty);
                PlayButton.ClearValue(Button.BorderBrushProperty);
                PlayButton.ClearValue(Button.BorderThicknessProperty);
            }
        }
        if (PlayIcon != null)
        {
            PlayIcon.Foreground = useGlassControls
                ? defaultIconBrush
                : (ThemeResourceHelper.GetThemeBrush("TextOnAccentFillColorPrimaryBrush")
                    ?? new SolidColorBrush(Microsoft.UI.Colors.White));
        }

        ApplyPreviewButtonStyle(WatchlistButton, useGlassControls);
        ApplyPreviewButtonStyle(FavoriteButton, useGlassControls);
        ApplyPreviewButtonStyle(PreviewSelectButton, useGlassControls);
        ApplyPreviewButtonStyle(MoreOptionsButton, useGlassControls);
        ApplyPreviewButtonStyle(LumexRemoveButton, useGlassControls);
        ApplyPreviewButtonStyle(EpisodesDropdownButton, useGlassControls);
        ApplyPreviewButtonStyle(CloseButton, useGlassControls);
        ApplyPreviewButtonStyle(MuteToggleButton, useGlassControls, useSingleRimTemplate: true);
        ApplyPreviewButtonStyle(ScrollEpisodesLeftButton, useGlassControls, useSingleRimTemplate: true);
        ApplyPreviewButtonStyle(ScrollEpisodesRightButton, useGlassControls, useSingleRimTemplate: true);

        if (MoreOptionsButton != null)
        {
            MoreOptionsButton.Background = actionBtnBg;
            MoreOptionsButton.BorderBrush = actionBtnBorder;
        }
        if (MoreOptionsIcon != null) MoreOptionsIcon.Foreground = defaultIconBrush;

        if (LumexRemoveButton != null)
        {
            LumexRemoveButton.Background = actionBtnBg;
            LumexRemoveButton.BorderBrush = actionBtnBorder;
        }
        if (LumexRemoveIcon != null) LumexRemoveIcon.Foreground = defaultIconBrush;

        if (EpisodesDropdownButton != null)
        {
            EpisodesDropdownButton.Background = actionBtnBg;
            EpisodesDropdownButton.BorderBrush = actionBtnBorder;
        }
        if (EpisodesDropdownIcon != null)
        {
            EpisodesDropdownIcon.Foreground = defaultIconBrush;
            EpisodesDropdownIcon.Glyph = _isExpanded ? "\uE70E" : "\uE70D";
            EpisodesDropdownIcon.RenderTransform = null;
        }

        if (CloseButton != null)
        {
            CloseButton.Background = actionBtnBg;
            CloseButton.BorderBrush = actionBtnBorder;
        }
        if (CloseIcon != null) CloseIcon.Foreground = defaultIconBrush;

        var targetSeries = (_activeItem?.IsSeries == true && _activeItem.Episodes?.Count > 0) ? _activeItem : _effectiveParentSeries;
        bool inWatchlist = _activeItem != null && ((targetSeries?.Episodes?.Count > 0)
            ? targetSeries.Episodes.Any(ep => AppServices.Playback.Queue.Any(t => IsQueueMatch(t, ep)))
            : AppServices.Playback.Queue.Any(t => IsQueueMatch(t, _activeItem)));
        UpdateWatchlistVisuals(inWatchlist);
        UpdateFavoriteVisuals((_activeItem?.IsFavorite == true) || (targetSeries?.IsFavorite == true));
        UpdateSelectionVisuals(_activeItem?.IsSelected == true || _activeSourceCard?.IsSelected == true || targetSeries?.IsSelected == true);
        UpdateMuteVisuals();

        if (ScrollEpisodesLeftButton != null)
        {
            ScrollEpisodesLeftButton.Background = muteBtnBg;
            ScrollEpisodesLeftButton.BorderBrush = muteBtnBorder;
        }
        if (ScrollEpisodesRightButton != null)
        {
            ScrollEpisodesRightButton.Background = muteBtnBg;
            ScrollEpisodesRightButton.BorderBrush = muteBtnBorder;
        }

        try
        {
            if (_activeItem?.IsSelected == true || _activeSourceCard?.IsSelected == true)
            {
                UpdateSelectionVisuals(true);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static SolidColorBrush? s_transparentBtnBrush;
    private static SolidColorBrush? s_glassPillBorderLight;
    private static SolidColorBrush? s_glassPillBorderDark;
    private static LinearGradientBrush? s_glassFillLight;
    private static LinearGradientBrush? s_glassFillDark;
    private static LinearGradientBrush? s_glassBorderLight;
    private static LinearGradientBrush? s_glassBorderDark;
    private static LinearGradientBrush? s_glassPlayFillLight;
    private static LinearGradientBrush? s_glassPlayFillDark;
    private static LinearGradientBrush? s_glassLikedFill;
    private static LinearGradientBrush? s_glassLikedBorder;
    private static SolidColorBrush? s_glassIconLight;
    private static SolidColorBrush? s_glassIconDark;
    private bool _isActionButtonsClusterAttached;

    private static LinearGradientBrush CreateVerticalGradient(Windows.UI.Color top, Windows.UI.Color mid, Windows.UI.Color bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0)
        };
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = top });
        brush.GradientStops.Add(new GradientStop { Offset = 0.42, Color = mid });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = bottom });
        return brush;
    }

    private static LinearGradientBrush CreateFresnelRimGradient(Windows.UI.Color tl, Windows.UI.Color mid1, Windows.UI.Color mid2, Windows.UI.Color br)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.0),
            EndPoint = new Point(1.0, 1.0)
        };
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = tl });
        brush.GradientStops.Add(new GradientStop { Offset = 0.36, Color = mid1 });
        brush.GradientStops.Add(new GradientStop { Offset = 0.68, Color = mid2 });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = br });
        return brush;
    }

    private static Brush GetPreviewDefaultIconBrush(bool isLight, bool useGlassControls)
    {
        if (useGlassControls)
        {
            if (isLight)
            {
                return s_glassIconLight ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(238, 18, 22, 30));
            }
            return s_glassIconDark ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(248, 255, 255, 255));
        }
        return ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            ?? new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault));
    }

    private static (Brush Bg, Brush Border) GetPreviewActionButtonColors(bool isLight)
    {
        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (useGlassControls)
        {
            // Real circular Liquid Glass optics are rendered natively by ActionButtonsGlassHost (LumenCluster.cso).
            s_transparentBtnBrush ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            return (s_transparentBtnBrush, s_transparentBtnBrush);
        }

        return (
            new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(230, 242, 242, 246)
                : Microsoft.UI.ColorHelper.FromArgb(180, 42, 42, 48)),
            new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(40, 0, 0, 0)
                : Microsoft.UI.ColorHelper.FromArgb(45, 255, 255, 255)));
    }

    private static (Brush Bg, Brush Border) GetPreviewMuteButtonColors(bool isLight)
    {
        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (useGlassControls)
        {
            if (isLight)
            {
                s_glassFillLight ??= CreateVerticalGradient(
                    Microsoft.UI.ColorHelper.FromArgb(108, 255, 255, 255),
                    Microsoft.UI.ColorHelper.FromArgb(46, 255, 255, 255),
                    Microsoft.UI.ColorHelper.FromArgb(28, 16, 24, 36));
                s_glassBorderLight ??= CreateFresnelRimGradient(
                    Microsoft.UI.ColorHelper.FromArgb(244, 255, 255, 255),
                    Microsoft.UI.ColorHelper.FromArgb(98, 255, 255, 255),
                    Microsoft.UI.ColorHelper.FromArgb(62, 20, 28, 40),
                    Microsoft.UI.ColorHelper.FromArgb(196, 255, 255, 255));
                return (s_glassFillLight, s_glassBorderLight);
            }

            s_glassFillDark ??= CreateVerticalGradient(
                Microsoft.UI.ColorHelper.FromArgb(74, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(52, 0, 0, 0));
            s_glassBorderDark ??= CreateFresnelRimGradient(
                Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(96, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(56, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(182, 255, 255, 255));
            return (s_glassFillDark, s_glassBorderDark);
        }

        return GetPreviewActionButtonColors(isLight);
    }

    private static (Brush Bg, Brush Border) GetPreviewPlayButtonColors(bool isLight)
    {
        s_transparentBtnBrush ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Subtle crystal veil lets LumenCluster.cso refraction shine through while designating Play as primary.
        if (isLight)
        {
            s_glassPlayFillLight ??= CreateVerticalGradient(
                Microsoft.UI.ColorHelper.FromArgb(68, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(14, 16, 24, 36));
            return (s_glassPlayFillLight, s_transparentBtnBrush);
        }

        s_glassPlayFillDark ??= CreateVerticalGradient(
            Microsoft.UI.ColorHelper.FromArgb(56, 255, 255, 255),
            Microsoft.UI.ColorHelper.FromArgb(22, 255, 255, 255),
            Microsoft.UI.ColorHelper.FromArgb(14, 255, 255, 255));
        return (s_glassPlayFillDark, s_transparentBtnBrush);
    }

    private static (Brush Bg, Brush Border) GetPreviewActiveAccentGlassColors()
    {
        var accent = ThemeHelper.GetAccentColor(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault);
        var bg = CreateVerticalGradient(
            Microsoft.UI.ColorHelper.FromArgb(152, accent.R, accent.G, accent.B),
            Microsoft.UI.ColorHelper.FromArgb(98, accent.R, accent.G, accent.B),
            Microsoft.UI.ColorHelper.FromArgb(124, accent.R, accent.G, accent.B));
        var border = CreateFresnelRimGradient(
            Microsoft.UI.ColorHelper.FromArgb(220, 255, 255, 255),
            Microsoft.UI.ColorHelper.FromArgb(150, accent.R, accent.G, accent.B),
            Microsoft.UI.ColorHelper.FromArgb(110, accent.R, accent.G, accent.B),
            Microsoft.UI.ColorHelper.FromArgb(190, 255, 255, 255));
        return (bg, border);
    }

    private void ApplyPreviewButtonStyle(Button? button, bool useGlassControls, bool isPlayButton = false, bool useSingleRimTemplate = false)
    {
        if (button == null) return;
        Style? targetStyle = useGlassControls
            ? Resources[useSingleRimTemplate ? "LumenPreviewMuteGlassButtonStyle" : "LumenPreviewGlassButtonStyle"] as Style
            : (isPlayButton ? Application.Current.Resources["AccentButtonStyle"] as Style : null);
        if (!ReferenceEquals(button.Style, targetStyle))
        {
            button.Style = targetStyle;
        }
    }

    private void EnsureActionButtonsClusterAttached()
    {
        if (_isActionButtonsClusterAttached || ActionButtonsGlassHost == null || ActionButtonsRowGrid == null)
        {
            return;
        }

        var slots = new List<ClusterSlotConfig>(8);
        if (PlayButton != null) slots.Add(new ClusterSlotConfig(PlayButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (WatchlistButton != null) slots.Add(new ClusterSlotConfig(WatchlistButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (FavoriteButton != null) slots.Add(new ClusterSlotConfig(FavoriteButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (PreviewSelectButton != null) slots.Add(new ClusterSlotConfig(PreviewSelectButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (LumexRemoveButton != null) slots.Add(new ClusterSlotConfig(LumexRemoveButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (MoreOptionsButton != null) slots.Add(new ClusterSlotConfig(MoreOptionsButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (EpisodesDropdownButton != null) slots.Add(new ClusterSlotConfig(EpisodesDropdownButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));
        if (CloseButton != null) slots.Add(new ClusterSlotConfig(CloseButton, CornerRadius: 16.0, SemanticTintWeight: 0.0));

        ActionButtonsGlassHost.AttachScope(ActionButtonsRowGrid, slots);
        _isActionButtonsClusterAttached = true;
    }

    private static Brush CreateLumenPreviewAcrylicBrush(bool isLight) =>
        ThemeHelper.CreateLumenAcrylicBrush(isLight);

    private void ApplyHoverCornerGeometry()
    {
        bool isLumen = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        double outerRadius = isLumen ? 12.0 : 8.0;
        double innerRadius = Helpers.LumenGeometry.ComputeConcentricRadius(outerRadius, 1.0);

        var outerCorners = new CornerRadius(outerRadius);
        var topInnerCorners = new CornerRadius(innerRadius, innerRadius, 0.0, 0.0);
        var bottomInnerCorners = new CornerRadius(0.0, 0.0, innerRadius, innerRadius);
        bool episodesOpen = EpisodesSectionBorder != null && EpisodesSectionBorder.Visibility == Visibility.Visible;

        CardBorder.CornerRadius = outerCorners;
        if (CardOuterStrokeBorder != null)
        {
            CardOuterStrokeBorder.CornerRadius = outerCorners;
        }
        if (MediaContainerBorder != null)
        {
            MediaContainerBorder.CornerRadius = topInnerCorners;
        }
        if (PreviousPosterBorder != null)
        {
            PreviousPosterBorder.CornerRadius = topInnerCorners;
        }
        if (PreviewPosterBorder != null)
        {
            PreviewPosterBorder.CornerRadius = topInnerCorners;
        }
        if (TopScrimBorder != null)
        {
            TopScrimBorder.CornerRadius = topInnerCorners;
        }
        if (OutgoingPosterHost != null)
        {
            OutgoingPosterHost.CornerRadius = topInnerCorners;
        }
        if (BottomGlassRefractionHost != null)
        {
            BottomGlassRefractionHost.CornerRadius = bottomInnerCorners;
        }
        if (MetadataContainerBorder != null)
        {
            MetadataContainerBorder.CornerRadius = !episodesOpen
                ? bottomInnerCorners
                : new CornerRadius(0.0);
        }
        if (EpisodesSectionBorder != null)
        {
            EpisodesSectionBorder.CornerRadius = bottomInnerCorners;
        }
        _roundedPreviewPresenter?.SetTopCornerRadius((float)innerRadius);
    }

    private void UpdateBottomGlassRefractionHost(bool enable)
    {
        if (BottomGlassRefractionHost == null) return;

        if (enable)
        {
            if (App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
            {
                Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
            }
            double bottomRadius = Helpers.LumenGeometry.ComputeConcentricRadius(12.0, 1.0);
            CornerRadius bottomCorners = new(0.0, 0.0, bottomRadius, bottomRadius);
            BottomGlassRefractionHost.Margin = CardOuterStrokeBorder != null
                ? new Thickness(1.0, 0.0, 1.0, 1.0)
                : new Thickness(0.0);
            BottomGlassRefractionHost.CornerRadius = bottomCorners;
            Helpers.LensBevelEdges bottomBevel = Helpers.LensBevelEdges.Left | Helpers.LensBevelEdges.Right | Helpers.LensBevelEdges.Bottom;
            if (BottomGlassRefractionHost.Child is not LumenRefractionLens lens)
            {
                lens = new LumenRefractionLens
                {
                    AutoActivateFullscreen = true,
                    MaterializeOnActivate = true,
                    Variant = Helpers.LumenVariant.Clear,
                    LensCornerRadius = bottomRadius,
                    CustomCornerRadius = bottomCorners,
                    BevelEdges = bottomBevel,
                    BlurScale = 1.0,
                    MinimumBlurRadiusDip = 0.0,
                    ReadabilityLift = 0.0,
                    ForceDarkSmokedGlass = false,
                    RefractionScale = 1.0
                };
                BottomGlassRefractionHost.Child = lens;
            }
            else
            {
                lens.MaterializeOnActivate = true;
                lens.Variant = Helpers.LumenVariant.Clear;
                lens.LensCornerRadius = bottomRadius;
                lens.CustomCornerRadius = bottomCorners;
                lens.BevelEdges = bottomBevel;
                lens.BlurScale = 1.0;
                lens.MinimumBlurRadiusDip = 0.0;
                lens.ReadabilityLift = 0.0;
                lens.ForceDarkSmokedGlass = false;
                lens.RefractionScale = 1.0;
            }
            BottomGlassRefractionHost.Visibility = Visibility.Visible;
            lens.SetActive(true);
            if (ActionButtonsGlassHost != null)
            {
                EnsureActionButtonsClusterAttached();
                ActionButtonsGlassHost.Variant = Helpers.LumenVariant.Clear;
                ActionButtonsGlassHost.UseCircularSlots = true;
                ActionButtonsGlassHost.MaterializeOnActivate = false;
                ActionButtonsGlassHost.ReadabilityLift = 0.0;
                ActionButtonsGlassHost.MinimumBlurRadiusDip = 0.0;
                ActionButtonsGlassHost.SemanticAccentTint = Microsoft.UI.Colors.Transparent;
                ActionButtonsGlassHost.InvalidateOriginCache();
                ActionButtonsGlassHost.SetActive(true);
                ActionButtonsGlassHost.Invalidate();
            }
        }
        else
        {
            if (BottomGlassRefractionHost.Child is LumenRefractionLens existingLens)
            {
                existingLens.SetActive(false);
            }
            BottomGlassRefractionHost.Visibility = Visibility.Collapsed;
            if (ActionButtonsGlassHost != null)
            {
                ActionButtonsGlassHost.SetActive(false);
            }
        }
    }

    private static void UpdateHoveredSourceMask(MediaCard? sourceCard)
    {
        if (sourceCard == null ||
            AppServices.Settings?.Current?.BackdropType != Models.AppThemeBackdrop.Lumen ||
            App.MainWindowInstance?.IsVideoPlaybackActive == true)
        {
            Services.Display.LumenUiBackdropService.Instance.SetActiveMaskRect(null);
            return;
        }

        try
        {
            var titleEl = sourceCard.TitleContainerElement;
            if (titleEl != null && titleEl.IsLoaded && titleEl.ActualWidth > 1 && titleEl.ActualHeight > 1)
            {
                var rect = titleEl.TransformToVisual(null).TransformBounds(new Rect(0, 0, titleEl.ActualWidth, titleEl.ActualHeight));
                Services.Display.LumenUiBackdropService.Instance.SetActiveMaskRect(rect);
                return;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        Services.Display.LumenUiBackdropService.Instance.SetActiveMaskRect(null);
    }

    private sealed class CardMorphSpec
    {
        public TimeSpan Duration { get; init; }
        public Vector3 CenterPoint { get; init; }
        public Vector3 StartTranslation { get; init; }
        public Vector3 EndTranslation { get; init; }
        public Vector3 StartScale { get; init; }
        public Vector3 EndScale { get; init; }
        public float? StartOpacity { get; init; }
        public float? EndOpacity { get; init; }
        public TimeSpan? OpacityDuration { get; init; }
        public Vector2 StartClipOffset { get; init; }
        public Vector2 EndClipOffset { get; init; }
        public Vector2 StartClipSize { get; init; }
        public Vector2 EndClipSize { get; init; }
        public Vector2 ClipCornerRadius { get; init; }
        public bool UseClip { get; init; }
        public bool UseCollapseEase { get; init; }
        public bool TrackActiveMorph { get; init; }
        public bool FlushLayoutBeforeStart { get; init; }
        public Action<Compositor, CubicBezierEasingFunction>? CoordinateExtraAnimations { get; init; }
        public Action? OnCompleted { get; init; }
    }

    private static CubicBezierEasingFunction CreateFluentDecelerateEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.05f, 0.7f), new Vector2(0.1f, 1.0f));

    private static CubicBezierEasingFunction CreateFluentCollapseEase(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.0f), new Vector2(0.1f, 1.0f));

    private static double SampleCubicBezierProgress(double progress, bool useCollapseEase)
    {
        double p = Math.Clamp(progress, 0.0, 1.0);
        if (p <= 0.0) return 0.0;
        if (p >= 1.0) return 1.0;

        double x1 = useCollapseEase ? 0.2 : 0.05;
        double y1 = useCollapseEase ? 0.0 : 0.7;
        double x2 = 0.1;
        double y2 = 1.0;

        double lo = 0.0;
        double hi = 1.0;
        for (int i = 0; i < 8; i++)
        {
            double mid = 0.5 * (lo + hi);
            double inv = 1.0 - mid;
            double x = (3.0 * inv * inv * mid * x1) + (3.0 * inv * mid * mid * x2) + (mid * mid * mid);
            if (x < p) lo = mid;
            else hi = mid;
        }

        double t = 0.5 * (lo + hi);
        double invT = 1.0 - t;
        return (3.0 * invT * invT * t * y1) + (3.0 * invT * t * t * y2) + (t * t * t);
    }

    private bool TryEvaluateActiveMorphAtNow(
        out Vector3 translation,
        out Vector3 scale,
        out Vector2 clipOffset,
        out Vector2 clipSize)
    {
        if (!_activeMorphState.IsActive || _activeMorphState.DurationMs <= 0.0)
        {
            translation = Vector3.Zero;
            scale = Vector3.One;
            clipOffset = Vector2.Zero;
            clipSize = Vector2.Zero;
            return false;
        }

        double elapsed = Math.Max(0.0, Environment.TickCount64 - _activeMorphState.StartTickMs);
        double eased = SampleCubicBezierProgress(elapsed / _activeMorphState.DurationMs, _activeMorphState.UseCollapseEase);
        float f = (float)eased;

        translation = Vector3.Lerp(_activeMorphState.StartTranslation, _activeMorphState.EndTranslation, f);
        scale = Vector3.Lerp(_activeMorphState.StartScale, _activeMorphState.EndScale, f);
        clipOffset = Vector2.Lerp(_activeMorphState.StartClipOffset, _activeMorphState.EndClipOffset, f);
        clipSize = Vector2.Lerp(_activeMorphState.StartClipSize, _activeMorphState.EndClipSize, f);
        return true;
    }

    private static CompositionRoundedRectangleGeometry ApplyRoundedClip(
        Visual targetVisual,
        Compositor compositor,
        ref CompositionGeometricClip? clipSlot,
        ref CompositionRoundedRectangleGeometry? geomSlot,
        Vector2 offset,
        Vector2 size,
        Vector2 cornerRadius)
    {
        ClearRoundedClip(targetVisual, ref clipSlot, ref geomSlot);

        var geom = compositor.CreateRoundedRectangleGeometry();
        geom.Offset = offset;
        geom.Size = new Vector2(MathF.Max(1f, size.X), MathF.Max(1f, size.Y));
        geom.CornerRadius = cornerRadius;

        var clip = compositor.CreateGeometricClip(geom);
        geomSlot = geom;
        clipSlot = clip;
        targetVisual.Clip = clip;
        return geom;
    }

    private static void ClearRoundedClip(
        Visual? targetVisual,
        ref CompositionGeometricClip? clipSlot,
        ref CompositionRoundedRectangleGeometry? geomSlot)
    {
        if (targetVisual != null && clipSlot != null && ReferenceEquals(targetVisual.Clip, clipSlot))
        {
            try { targetVisual.Clip = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        try { geomSlot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { clipSlot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        geomSlot = null;
        clipSlot = null;
    }

    private CompositionRoundedRectangleGeometry? ApplyCardClip(
        Visual cardVisual,
        Compositor compositor,
        Vector2 offset,
        Vector2 size,
        Vector2 cornerRadius)
    {
        _isAnimatingCardClip = true;
        return ApplyRoundedClip(cardVisual, compositor, ref _activeCardClip, ref _activeCardClipGeom, offset, size, cornerRadius);
    }

    private void ClearCardClip(Visual? cardVisual)
    {
        _isAnimatingCardClip = false;
        ClearRoundedClip(cardVisual, ref _activeCardClip, ref _activeCardClipGeom);
    }

    private void EnsureCardHitTestEnabled(bool enabled)
    {
        CardBorder.IsHitTestVisible = enabled;
        if (ModalDismissBackdrop != null)
        {
            ModalDismissBackdrop.IsHitTestVisible = enabled;
        }
    }

    private static (float Scale, float DeltaX, float DeltaY, Vector2 ClipOffset, Vector2 ClipSize) ComputeClippedMorphFromTarget(
        Rect targetRect,
        double cardLeft,
        double cardTop,
        double cardW,
        double cardH,
        float minScaleFloor,
        bool pinTop)
    {
        double safeW = Math.Max(1.0, cardW);
        double safeH = Math.Max(1.0, cardH);
        double srcW = Math.Max(8.0, targetRect.Width);
        double srcH = Math.Max(8.0, targetRect.Height);

        float minScaleX = (float)(srcW / safeW);
        float minScaleY = (float)(srcH / safeH);
        float scale = Math.Clamp(MathF.Max(MathF.Max(minScaleX, minScaleY), minScaleFloor), 0.45f, 0.96f);

        float localClipW = MathF.Min((float)safeW, (float)(srcW / scale));
        float localClipH = MathF.Min((float)safeH, (float)(srcH / scale));
        float localClipX = MathF.Max(0f, ((float)safeW - localClipW) * 0.5f);
        float localClipY = pinTop ? 0f : MathF.Max(0f, ((float)safeH - localClipH) * 0.5f);

        double srcCenterX = targetRect.X + (srcW * 0.5);
        double srcCenterY = targetRect.Y + (srcH * 0.5);
        double cardCenterX = cardLeft + (safeW * 0.5);
        double cardCenterY = cardTop + (safeH * 0.5);

        float clipCenterOffsetX = (localClipX + (localClipW * 0.5f)) - ((float)safeW * 0.5f);
        float clipCenterOffsetY = (localClipY + (localClipH * 0.5f)) - ((float)safeH * 0.5f);

        float deltaX = (float)(srcCenterX - cardCenterX) - (clipCenterOffsetX * scale);
        float deltaY = (float)(srcCenterY - cardCenterY) - (clipCenterOffsetY * scale);

        return (scale, deltaX, deltaY, new Vector2(localClipX, localClipY), new Vector2(localClipW, localClipH));
    }

    private bool TryGetSourceMediaRect(MediaCard? sourceCard, FrameworkElement parent, out Rect rect)
    {
        rect = Rect.Empty;
        if (sourceCard == null || !sourceCard.IsLoaded || parent == null || sourceCard.XamlRoot != parent.XamlRoot)
        {
            return false;
        }

        try
        {
            FrameworkElement targetEl = (sourceCard.PosterImageElement != null &&
                                         sourceCard.PosterImageElement.IsLoaded &&
                                         sourceCard.PosterImageElement.ActualWidth > 8 &&
                                         sourceCard.PosterImageElement.ActualHeight > 8)
                ? sourceCard.PosterImageElement
                : sourceCard;

            double w = targetEl.ActualWidth > 0 ? targetEl.ActualWidth : (sourceCard.CardWidth > 0 ? sourceCard.CardWidth : 150.0);
            double h = targetEl.ActualHeight > 0 ? targetEl.ActualHeight : (sourceCard.CardHeight > 0 ? sourceCard.CardHeight : 225.0);
            if (w <= 8 || h <= 8) return false;

            var t = targetEl.TransformToVisual(parent);
            var bounds = t.TransformBounds(new Rect(0, 0, w, h));
            if (bounds.Width <= 8 || bounds.Height <= 8) return false;
            if (bounds.Right <= 0 || bounds.Left >= parent.ActualWidth || bounds.Bottom <= 0 || bounds.Top >= parent.ActualHeight)
            {
                return false;
            }

            rect = bounds;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RunCardCompositionMorph(CardMorphSpec spec)
    {
        int generation = ++_transitionGeneration;
        _activeMorphState = spec.TrackActiveMorph
            ? new ActiveMorphState
            {
                IsActive = true,
                StartTickMs = Environment.TickCount64,
                DurationMs = spec.Duration.TotalMilliseconds,
                StartTranslation = spec.StartTranslation,
                EndTranslation = spec.EndTranslation,
                StartScale = spec.StartScale,
                EndScale = spec.EndScale,
                StartClipOffset = spec.StartClipOffset,
                EndClipOffset = spec.EndClipOffset,
                StartClipSize = spec.StartClipSize,
                EndClipSize = spec.EndClipSize,
                HasClip = spec.UseClip,
                UseCollapseEase = spec.UseCollapseEase
            }
            : default;

        CardBorder.RenderTransform = null;
        var cardVisual = ElementCompositionPreview.GetElementVisual(CardBorder);
        if (cardVisual == null)
        {
            _activeMorphState.IsActive = false;
            spec.OnCompleted?.Invoke();
            return;
        }

        var compositor = cardVisual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(CardBorder, true);
        VisualDiagnosticsHelper.MarkTranslationEnabled(CardBorder);

        VisualDiagnosticsHelper.SafeStopVisualAnimations(cardVisual, CardBorder, "Scale", "Translation", "Opacity");

        // Flush layout BEFORE setting start transform/animations so CardBorder's new
        // Visual.Offset is arranged synchronously and UIElement.Translation is never dirtied mid-frame.
        if (spec.FlushLayoutBeforeStart)
        {
            try
            {
                if (ActualWidth <= 0 || ActualHeight <= 0)
                {
                    (Parent as FrameworkElement)?.UpdateLayout();
                }
                RootContainer.UpdateLayout();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        cardVisual.CenterPoint = spec.CenterPoint;
        cardVisual.Scale = spec.StartScale;
        if (spec.StartOpacity.HasValue)
        {
            cardVisual.Opacity = spec.StartOpacity.Value;
        }

        CompositionRoundedRectangleGeometry? clipGeom = spec.UseClip
            ? ApplyCardClip(cardVisual, compositor, spec.StartClipOffset, spec.StartClipSize, spec.ClipCornerRadius)
            : null;
        if (!spec.UseClip)
        {
            ClearCardClip(cardVisual);
        }

        var ease = spec.UseCollapseEase
            ? CreateFluentCollapseEase(compositor)
            : CreateFluentDecelerateEase(compositor);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        if (spec.StartTranslation != spec.EndTranslation)
        {
            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.Duration = spec.Duration;
            transAnim.InsertKeyFrame(0.0f, spec.StartTranslation);
            transAnim.InsertKeyFrame(1.0f, spec.EndTranslation, ease);
            cardVisual.StartAnimation("Translation", transAnim);
        }

        if (spec.StartScale != spec.EndScale)
        {
            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.Duration = spec.Duration;
            scaleAnim.InsertKeyFrame(0.0f, spec.StartScale);
            scaleAnim.InsertKeyFrame(1.0f, spec.EndScale, ease);
            cardVisual.StartAnimation("Scale", scaleAnim);
        }

        if (spec.StartOpacity.HasValue && spec.EndOpacity.HasValue &&
            MathF.Abs(spec.StartOpacity.Value - spec.EndOpacity.Value) > 0.001f)
        {
            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.Duration = spec.OpacityDuration ?? spec.Duration;
            opAnim.InsertKeyFrame(0.0f, spec.StartOpacity.Value);
            opAnim.InsertKeyFrame(1.0f, spec.EndOpacity.Value, ease);
            cardVisual.StartAnimation("Opacity", opAnim);
        }

        if (clipGeom != null)
        {
            if (spec.StartClipOffset != spec.EndClipOffset)
            {
                var offAnim = compositor.CreateVector2KeyFrameAnimation();
                offAnim.Duration = spec.Duration;
                offAnim.InsertKeyFrame(0.0f, spec.StartClipOffset);
                offAnim.InsertKeyFrame(1.0f, spec.EndClipOffset, ease);
                clipGeom.StartAnimation("Offset", offAnim);
            }

            if (spec.StartClipSize != spec.EndClipSize)
            {
                var sizeAnim = compositor.CreateVector2KeyFrameAnimation();
                sizeAnim.Duration = spec.Duration;
                sizeAnim.InsertKeyFrame(0.0f, spec.StartClipSize);
                sizeAnim.InsertKeyFrame(1.0f, spec.EndClipSize, ease);
                clipGeom.StartAnimation("Size", sizeAnim);
            }
        }

        spec.CoordinateExtraAnimations?.Invoke(compositor, ease);

        batch.Completed += (_, _) =>
        {
            try
            {
                if (generation == _transitionGeneration)
                {
                    _activeMorphState.IsActive = false;
                    ClearCardClip(cardVisual);
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(cardVisual, CardBorder, "Scale", "Translation", "Opacity");
                    cardVisual.Scale = spec.EndScale;
                    cardVisual.CenterPoint = Vector3.Zero;
                    CardBorder.Translation = spec.EndTranslation;
                    if (spec.EndOpacity.HasValue)
                    {
                        cardVisual.Opacity = spec.EndOpacity.Value;
                    }
                    spec.OnCompleted?.Invoke();
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            finally
            {
                try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        };
        batch.End();
    }

    internal static (float MinScaleFloor, float StartOpacity, int OpacityDurationMs) ComputeEntranceMorphParams(
        bool isHorizontalSource,
        bool isCardSwitch,
        float recoverOpacity) =>
        HoverPreviewGeometryHelper.ComputeEntranceMorphParams(isHorizontalSource, isCardSwitch, recoverOpacity);

    private void DetachPendingBackdropBitmapHandlers()
    {
        _posterLoadGeneration++;
        var bmp = _pendingBackdropBitmap;
        _pendingBackdropBitmap = null;
        if (bmp != null)
        {
            try
            {
                if (_backdropOpenedHandler != null) bmp.ImageOpened -= _backdropOpenedHandler;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                if (_backdropFailedHandler != null) bmp.ImageFailed -= _backdropFailedHandler;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        _backdropOpenedHandler = null;
        _backdropFailedHandler = null;
    }

    private void ResetPosterBorderOpacity(double opacity)
    {
        if (PreviewPosterBorder == null) return;
        try
        {
            var pv = ElementCompositionPreview.GetElementVisual(PreviewPosterBorder);
            if (pv != null)
            {
                VisualDiagnosticsHelper.SafeStopVisualAnimations(pv, PreviewPosterBorder, "Opacity");
                pv.Opacity = (float)opacity;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        PreviewPosterBorder.Opacity = opacity;
    }

    private void CrossfadePosterOpacity(int durationMs, int posterGen)
    {
        if (PreviewPosterBorder == null) return;
        try
        {
            if (!ThemeHelper.IsAnimationEnabled || durationMs <= 0)
            {
                ResetPosterBorderOpacity(1.0);
                if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
                if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
                return;
            }

            PreviewPosterBorder.Opacity = 1.0;
            var visual = ElementCompositionPreview.GetElementVisual(PreviewPosterBorder);
            if (visual == null)
            {
                if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
                if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
                return;
            }

            var compositor = visual.Compositor;
            VisualDiagnosticsHelper.SafeStopVisualAnimations(visual, PreviewPosterBorder, "Opacity");
            visual.Opacity = 0.0f;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.10f, 0.90f), new Vector2(0.20f, 1.00f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            anim.InsertKeyFrame(0.0f, 0.0f);
            anim.InsertKeyFrame(1.0f, 1.0f, ease);

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Opacity", anim);
            batch.Completed += (_, _) =>
            {
                try
                {
                    if (posterGen == _posterLoadGeneration)
                    {
                        visual.Opacity = 1.0f;
                        PreviewPosterBorder.Opacity = 1.0;
                        if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
                        if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                finally
                {
                    try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            };
            batch.End();
        }
        catch
        {
            ResetPosterBorderOpacity(1.0);
            if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
            if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
        }
    }

    private void ApplyPreviewPosterAndBackdrop(MediaCard sourceCard, MediaItem item)
    {
        DetachPendingBackdropBitmapHandlers();
        int posterGen = ++_posterLoadGeneration;

        bool isVerticalCard = sourceCard.CardOrientation != CardOrientation.Horizontal;
        ImageSource? instantSource = sourceCard.PosterImageElement?.Source ?? sourceCard.DisplayImage ?? item.Artwork;
        if (instantSource == null && !string.IsNullOrEmpty(item.PosterUrl))
        {
            instantSource = ImageBindHelper.SafeImageFromUrl(item.PosterUrl, 300);
        }

        bool hasDistinctBackdrop = isVerticalCard &&
            !string.IsNullOrWhiteSpace(item.BackdropUrl) &&
            !string.Equals(item.BackdropUrl, item.PosterUrl, StringComparison.OrdinalIgnoreCase);

        if (hasDistinctBackdrop)
        {
            var backdropSource = ImageBindHelper.SafeImageFromUrl(item.BackdropUrl, 600);
            if (backdropSource != null)
            {
                if (backdropSource is not BitmapImage backdropBmp ||
                    (backdropBmp.PixelWidth > 0 && backdropBmp.PixelHeight > 0))
                {
                    if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
                    if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
                    if (PreviewPosterBrush != null)
                    {
                        PreviewPosterBrush.AlignmentY = AlignmentY.Center;
                        PreviewPosterBrush.ImageSource = backdropSource;
                    }
                    ResetPosterBorderOpacity(1.0);
                    return;
                }

                if (PreviousPosterBrush != null)
                {
                    PreviousPosterBrush.AlignmentY = AlignmentY.Top;
                    PreviousPosterBrush.ImageSource = instantSource;
                }
                if (PreviousPosterBorder != null)
                {
                    PreviousPosterBorder.Opacity = instantSource != null ? 1.0 : 0.0;
                }

                if (PreviewPosterBrush != null)
                {
                    PreviewPosterBrush.AlignmentY = AlignmentY.Center;
                    PreviewPosterBrush.ImageSource = backdropBmp;
                }
                // Never drop PreviewPosterBorder to 0 when no previous instantSource exists, avoiding a black flash.
                ResetPosterBorderOpacity(instantSource != null ? 0.0 : 1.0);

                _pendingBackdropBitmap = backdropBmp;
                _backdropOpenedHandler = (_, _) =>
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (posterGen != _posterLoadGeneration) return;
                        DetachPendingBackdropBitmapHandlers();
                        int fadeGen = _posterLoadGeneration;
                        if (PreviewPosterBrush != null && PreviewPosterBorder != null)
                        {
                            PreviewPosterBrush.AlignmentY = AlignmentY.Center;
                            CrossfadePosterOpacity(140, fadeGen);
                        }
                    });
                };
                _backdropFailedHandler = (_, _) =>
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (posterGen != _posterLoadGeneration) return;
                        DetachPendingBackdropBitmapHandlers();
                        var fallbackImg = PreviousPosterBrush?.ImageSource ?? instantSource;
                        if (PreviewPosterBrush != null)
                        {
                            PreviewPosterBrush.AlignmentY = AlignmentY.Top;
                            PreviewPosterBrush.ImageSource = fallbackImg;
                        }
                        ResetPosterBorderOpacity(1.0);
                        if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
                        if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
                    });
                };
                backdropBmp.ImageOpened += _backdropOpenedHandler;
                backdropBmp.ImageFailed += _backdropFailedHandler;
                return;
            }
        }

        if (PreviousPosterBrush != null) PreviousPosterBrush.ImageSource = null;
        if (PreviousPosterBorder != null) PreviousPosterBorder.Opacity = 0.0;
        if (PreviewPosterBrush != null)
        {
            PreviewPosterBrush.AlignmentY = isVerticalCard ? AlignmentY.Top : AlignmentY.Center;
            PreviewPosterBrush.ImageSource = instantSource;
        }
        ResetPosterBorderOpacity(1.0);
    }

    private void PlayEntranceAnimation(
        Rect sourceAnchor,
        double targetLeft,
        double targetTop,
        double targetWidth,
        double targetHeight,
        bool isHorizontalSource,
        bool isCardSwitch,
        float recoverOpacity = 0.0f)
    {
        try
        {
            float targetZ = GetTargetShadowTranslationZ();
            var restTranslation = targetZ > 0f ? new Vector3(0f, 0f, targetZ) : System.Numerics.Vector3.Zero;

            if (!ThemeHelper.IsAnimationEnabled)
            {
                _transitionGeneration++;
                _activeMorphState.IsActive = false;
                var v = ElementCompositionPreview.GetElementVisual(CardBorder);
                ClearCardClip(v);
                if (v != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(v, CardBorder, "Scale", "Translation", "Opacity");
                    v.CenterPoint = Vector3.Zero;
                    v.Scale = Vector3.One;
                    v.Opacity = 1.0f;
                }
                CardBorder.Translation = restTranslation;
                if (MetadataContainerBorder != null)
                {
                    var mv = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                    if (mv != null) { mv.StopAnimation("Opacity"); mv.Opacity = 1.0f; }
                }
                return;
            }

            var (minScaleFloor, startOpacity, opacityDurationMs) = ComputeEntranceMorphParams(
                isHorizontalSource,
                isCardSwitch,
                recoverOpacity);

            var (startScale, deltaX, deltaY, clipOffset, clipSize) = ComputeClippedMorphFromTarget(
                sourceAnchor,
                targetLeft,
                targetTop,
                targetWidth,
                targetHeight,
                minScaleFloor: minScaleFloor,
                pinTop: true);

            RunCardCompositionMorph(new CardMorphSpec
            {
                Duration = TimeSpan.FromMilliseconds(195),
                CenterPoint = new Vector3((float)(targetWidth * 0.5), (float)(targetHeight * 0.5), 0f),
                StartTranslation = new Vector3(deltaX, deltaY, targetZ),
                EndTranslation = restTranslation,
                StartScale = new Vector3(startScale, startScale, 1.0f),
                EndScale = Vector3.One,
                StartOpacity = startOpacity,
                EndOpacity = 1.0f,
                OpacityDuration = TimeSpan.FromMilliseconds(opacityDurationMs),
                StartClipOffset = clipOffset,
                EndClipOffset = Vector2.Zero,
                StartClipSize = clipSize,
                EndClipSize = new Vector2((float)targetWidth, (float)targetHeight),
                ClipCornerRadius = Vector2.Zero,
                UseClip = true,
                FlushLayoutBeforeStart = true,
                CoordinateExtraAnimations = (compositor, ease) =>
                {
                    if (MetadataContainerBorder != null)
                    {
                        var metaVisual = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                        if (metaVisual != null)
                        {
                            metaVisual.StopAnimation("Opacity");
                            var metaFade = compositor.CreateScalarKeyFrameAnimation();
                            metaFade.Duration = TimeSpan.FromMilliseconds(155);
                            metaFade.DelayTime = TimeSpan.FromMilliseconds(30);
                            metaFade.InsertKeyFrame(0.0f, 0.0f);
                            metaFade.InsertKeyFrame(1.0f, 1.0f, ease);
                            metaVisual.Opacity = 0.0f;
                            metaVisual.StartAnimation("Opacity", metaFade);
                        }
                    }
                },
                OnCompleted = () =>
                {
                    EnsureHardwareRoundedClip();
                    if (MetadataContainerBorder != null)
                    {
                        var mv = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                        if (mv != null) mv.Opacity = 1.0f;
                    }
                }
            });
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    internal static int SelectNextGhostSlotIndex(bool primaryActive, bool secondaryActive, ref int roundRobinCursor) =>
        HoverPreviewGeometryHelper.SelectNextGhostSlotIndex(primaryActive, secondaryActive, ref roundRobinCursor);

    private OutgoingGhostSlot? GetOrCreateGhostSlot(int index)
    {
        if (index == 0)
        {
            if (_primaryGhostSlot != null) return _primaryGhostSlot;
            if (OutgoingGhostBorder == null || OutgoingPosterBrush == null || OutgoingTitleText == null || OutgoingDurationText == null)
            {
                return null;
            }

            _primaryGhostSlot = new OutgoingGhostSlot
            {
                Root = OutgoingGhostBorder,
                PosterBrush = OutgoingPosterBrush,
                TitleText = OutgoingTitleText,
                DurationText = OutgoingDurationText,
                MediaRow = (OutgoingGhostBorder.Child as Grid)?.RowDefinitions.FirstOrDefault()
            };
            return _primaryGhostSlot;
        }

        if (_secondaryGhostSlot != null) return _secondaryGhostSlot;
        if (RootContainer == null) return null;

        var posterBrush = new ImageBrush { Stretch = Stretch.UniformToFill };
        var imageBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = posterBrush
        };
        var mediaBox = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0, 0, 0)),
            Child = imageBorder
        };
        Grid.SetRow(mediaBox, 0);

        var titleTb = new TextBlock
        {
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var durTb = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Opacity = 0.72
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(titleTb);
        stack.Children.Add(durTb);
        var metaBox = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            Child = stack
        };
        Grid.SetRow(metaBox, 1);

        var mediaRow = new RowDefinition { Height = new GridLength(180) };
        var grid = new Grid();
        grid.RowDefinitions.Add(mediaRow);
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(mediaBox);
        grid.Children.Add(metaBox);

        var border = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Width = 320,
            Height = 296,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = grid
        };

        int cardIdx = CardBorder != null ? RootContainer.Children.IndexOf(CardBorder) : -1;
        if (cardIdx >= 0)
        {
            RootContainer.Children.Insert(cardIdx, border);
        }
        else
        {
            RootContainer.Children.Insert(0, border);
        }

        _secondaryGhostSlot = new OutgoingGhostSlot
        {
            Root = border,
            PosterBrush = posterBrush,
            TitleText = titleTb,
            DurationText = durTb,
            MediaRow = mediaRow
        };
        return _secondaryGhostSlot;
    }

    private OutgoingGhostSlot? AcquireAvailableGhostSlot()
    {
        var primary = GetOrCreateGhostSlot(0);
        var secondary = GetOrCreateGhostSlot(1);

        if (primary == null && secondary == null) return null;
        if (primary == null) return secondary;
        if (secondary == null) return primary;

        int idx = SelectNextGhostSlotIndex(primary.IsActive, secondary.IsActive, ref _nextGhostSlotIdx);
        var chosen = idx == 0 ? primary : secondary;
        if (chosen.IsActive)
        {
            ClearGhostSlot(chosen);
        }
        return chosen;
    }

    private void ClearGhostSlot(OutgoingGhostSlot? slot)
    {
        if (slot == null) return;
        slot.Generation++;
        slot.IsActive = false;
        try
        {
            var ghostVisual = ElementCompositionPreview.GetElementVisual(slot.Root);
            ClearRoundedClip(ghostVisual, ref slot.Clip, ref slot.ClipGeom);
            if (ghostVisual != null)
            {
                VisualDiagnosticsHelper.SafeStopVisualAnimations(ghostVisual, slot.Root, "Scale", "Translation", "Opacity");
                ghostVisual.Scale = Vector3.One;
                ghostVisual.Opacity = 1.0f;
            }
            slot.Root.Translation = Vector3.Zero;
            slot.Root.Visibility = Visibility.Collapsed;
            slot.PosterBrush.ImageSource = null;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ClearGhostOverlay()
    {
        _ghostGeneration++;
        ClearGhostSlot(GetOrCreateGhostSlot(0));
        ClearGhostSlot(_secondaryGhostSlot);
    }

    private void StartOutgoingGhostCollapse(
        MediaCard? oldSourceCard,
        FrameworkElement parent,
        double oldLeft,
        double oldTop,
        double oldW,
        double oldH,
        double oldMediaH,
        bool oldWasVertical,
        ImageSource? oldPoster,
        AlignmentY oldPosterAlignmentY,
        string oldTitle,
        string oldDuration,
        Brush? oldBg,
        Brush? oldStroke,
        CornerRadius oldRadius,
        Brush? oldTitleFg,
        Brush? oldDurationFg,
        float startOpacity)
    {
        if (!ThemeHelper.IsAnimationEnabled)
        {
            ClearGhostOverlay();
            return;
        }

        var slot = AcquireAvailableGhostSlot();
        if (slot == null)
        {
            ClearGhostOverlay();
            return;
        }

        try
        {
            slot.IsActive = true;
            int slotGen = ++slot.Generation;
            slot.PosterBrush.AlignmentY = oldPosterAlignmentY;
            slot.PosterBrush.ImageSource = oldPoster;
            slot.TitleText.Text = oldTitle;
            if (oldTitleFg != null) slot.TitleText.Foreground = oldTitleFg;
            slot.DurationText.Text = oldDuration;
            if (oldDurationFg != null) slot.DurationText.Foreground = oldDurationFg;
            if (slot.MediaRow != null)
            {
                slot.MediaRow.Height = new GridLength(oldMediaH > 0 ? oldMediaH : (oldWasVertical ? 180.0 : 166.0));
            }

            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            bool isLumen = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
            slot.Root.Background = isLumen
                ? CreateLumenPreviewAcrylicBrush(isLight)
                : (oldBg ?? new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(245, 248, 248, 250) : Microsoft.UI.ColorHelper.FromArgb(245, 28, 28, 32)));
            slot.Root.BorderBrush = oldStroke;
            slot.Root.CornerRadius = oldRadius;
            slot.Root.Width = oldW;
            slot.Root.Height = oldH;
            slot.Root.Margin = new Thickness(oldLeft, oldTop, 0, 0);
            slot.Root.Visibility = Visibility.Visible;

            try { RootContainer.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            var ghostVisual = ElementCompositionPreview.GetElementVisual(slot.Root);
            if (ghostVisual == null)
            {
                ClearGhostSlot(slot);
                return;
            }

            var compositor = ghostVisual.Compositor;
            VisualDiagnosticsHelper.EnableTranslation(slot.Root);
            VisualDiagnosticsHelper.SafeStopVisualAnimations(ghostVisual, slot.Root, "Scale", "Translation", "Opacity");

            float endScale = oldWasVertical ? 0.64f : 0.82f;
            float deltaX = 0f;
            float deltaY = 0f;
            Vector2 endClipOff = new((float)oldW * 0.08f, (float)oldH * 0.08f);
            Vector2 endClipSize = new((float)oldW * 0.84f, (float)oldH * 0.84f);

            if (TryGetSourceMediaRect(oldSourceCard, parent, out Rect oldAnchor))
            {
                var morphed = ComputeClippedMorphFromTarget(
                    oldAnchor,
                    oldLeft,
                    oldTop,
                    oldW,
                    oldH,
                    minScaleFloor: oldWasVertical ? 0.64f : 0.82f,
                    pinTop: true);
                endScale = morphed.Scale;
                deltaX = morphed.DeltaX;
                deltaY = morphed.DeltaY;
                endClipOff = morphed.ClipOffset;
                endClipSize = morphed.ClipSize;
            }

            ghostVisual.CenterPoint = new Vector3((float)(oldW * 0.5), (float)(oldH * 0.5), 0f);
            ghostVisual.Scale = Vector3.One;
            ghostVisual.Opacity = startOpacity;

            var clipGeom = ApplyRoundedClip(
                ghostVisual,
                compositor,
                ref slot.Clip,
                ref slot.ClipGeom,
                Vector2.Zero,
                new Vector2((float)oldW, (float)oldH),
                Vector2.Zero);

            var ease = CreateFluentCollapseEase(compositor);
            var duration = TimeSpan.FromMilliseconds(155);
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.Duration = duration;
            transAnim.InsertKeyFrame(0.0f, Vector3.Zero);
            transAnim.InsertKeyFrame(1.0f, new Vector3(deltaX, deltaY, 0f), ease);
            ghostVisual.StartAnimation("Translation", transAnim);

            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.Duration = duration;
            scaleAnim.InsertKeyFrame(0.0f, Vector3.One);
            scaleAnim.InsertKeyFrame(1.0f, new Vector3(endScale, endScale, 1.0f), ease);
            ghostVisual.StartAnimation("Scale", scaleAnim);

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.Duration = duration;
            opAnim.InsertKeyFrame(0.0f, startOpacity);
            opAnim.InsertKeyFrame(1.0f, 0.0f, ease);
            ghostVisual.StartAnimation("Opacity", opAnim);

            var offAnim = compositor.CreateVector2KeyFrameAnimation();
            offAnim.Duration = duration;
            offAnim.InsertKeyFrame(0.0f, Vector2.Zero);
            offAnim.InsertKeyFrame(1.0f, endClipOff, ease);
            clipGeom.StartAnimation("Offset", offAnim);

            var sizeAnim = compositor.CreateVector2KeyFrameAnimation();
            sizeAnim.Duration = duration;
            sizeAnim.InsertKeyFrame(0.0f, new Vector2((float)oldW, (float)oldH));
            sizeAnim.InsertKeyFrame(1.0f, endClipSize, ease);
            clipGeom.StartAnimation("Size", sizeAnim);

            batch.Completed += (_, _) =>
            {
                try
                {
                    if (slotGen == slot.Generation)
                    {
                        ClearGhostSlot(slot);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                finally
                {
                    try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            };
            batch.End();
        }
        catch
        {
            ClearGhostSlot(slot);
        }
    }

    private void FadeInVideoPlayer()
    {
        var surface = ActivePreviewVideoSurface;
        try
        {
            EnsureHardwareRoundedClip();
            surface.Visibility = Visibility.Visible;
            surface.Opacity = 1.0;
            LoopProgressBar.Visibility = Visibility.Visible;

            var visual = ElementCompositionPreview.GetElementVisual(surface);
            if (visual == null) return;
            var compositor = visual.Compositor;

            var fadeAnim = compositor.CreateScalarKeyFrameAnimation();
            fadeAnim.Duration = TimeSpan.FromMilliseconds(180);
            fadeAnim.InsertKeyFrame(0.0f, 0.0f);
            fadeAnim.InsertKeyFrame(1.0f, 1.0f);

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Opacity", fadeAnim);
            batch.Completed += (s, e) =>
            {
                try
                {
                    visual.Opacity = 1.0f;
                    surface.Opacity = 1.0;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                finally
                {
                    batch.Dispose();
                }
            };
            batch.End();
        }
        catch
        {
            surface.Visibility = Visibility.Visible;
            surface.Opacity = 1.0;
            LoopProgressBar.Visibility = Visibility.Visible;
        }
    }

    public void CancelExitGraceTimer()
    {
        _exitGraceTimer.Stop();
    }

    public void StartExitGraceTimer()
    {
        if (_isExpanded) return;
        _exitGraceTimer.Stop();
        _exitGraceTimer.Start();
    }

    public void OnCardHoverTransition(MediaCard newCard)
    {
        _exitGraceTimer.Stop();
    }

    public void OnSourceCardPointerEntered(MediaCard sourceCard)
    {
        if (ReferenceEquals(_activeSourceCard, sourceCard))
        {
            _exitGraceTimer.Stop();
            if (_isClosingAnimated && _activeItem != null)
            {
                ShowPreview(sourceCard, _activeItem);
            }
        }
    }

    public void OnSourceCardPointerExited(MediaCard sourceCard)
    {
        if (_isExpanded) return;
        if (ReferenceEquals(_activeSourceCard, sourceCard))
        {
            _exitGraceTimer.Stop();
            _exitGraceTimer.Start();
        }
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInsideHost = true;
        _exitGraceTimer.Stop();
    }

    private void CancelNeighborHandoff()
    {
        _neighborHandoffTimer.Stop();
        _pendingHandoffCard = null;
    }

    private void OnCardPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isClosingAnimated || _isCollapsingToCompact)
        {
            CancelNeighborHandoff();
            return;
        }

        if (_isExpanded || _isFlyoutOpen)
        {
            CancelNeighborHandoff();
            return;
        }

        _isPointerInsideHost = true;
        _exitGraceTimer.Stop();

        try
        {
            var targetRoot = (App.MainWindowInstance?.Content as UIElement) ?? XamlRoot?.Content ?? (UIElement)this;
            var ptInRoot = e.GetCurrentPoint(targetRoot).Position;

            if (IsPointInsidePreviewInteractiveSafeZone(ptInRoot))
            {
                CancelNeighborHandoff();
                return;
            }

            var neighbor = FindUnderlyingNeighborCard(ptInRoot);
            if (neighbor != null)
            {
                if (!ReferenceEquals(neighbor, _pendingHandoffCard) || !_neighborHandoffTimer.IsEnabled)
                {
                    _pendingHandoffCard = neighbor;
                    _neighborHandoffTimer.Stop();
                    _neighborHandoffTimer.Start();
                }
            }
            else
            {
                CancelNeighborHandoff();
            }
        }
        catch
        {
            CancelNeighborHandoff();
        }
    }

    private bool IsPointInsidePreviewInteractiveSafeZone(Windows.Foundation.Point pointInRoot)
    {
        if (_isExpanded || _isFlyoutOpen) return true;

        if (MetadataContainerBorder != null && IsPointInsideElement(MetadataContainerBorder, pointInRoot, 4.0))
        {
            return true;
        }

        if (MuteToggleButton != null &&
            MuteToggleButton.Visibility == Visibility.Visible &&
            IsPointInsideElement(MuteToggleButton, pointInRoot, 10.0))
        {
            return true;
        }

        if (_activeSourceCard != null && _activeSourceCard.IsLoaded)
        {
            try
            {
                var targetRoot = (App.MainWindowInstance?.Content as UIElement) ?? XamlRoot?.Content ?? (UIElement)this;
                var ptInActive = targetRoot.TransformToVisual(_activeSourceCard).TransformPoint(pointInRoot);
                if (_activeSourceCard.IsPointOverThumbnail(ptInActive))
                {
                    return true;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        return false;
    }

    private MediaCard? FindUnderlyingNeighborCard(Windows.Foundation.Point pointInRoot)
    {
        if (_activeSourceCard == null || !_activeSourceCard.IsLoaded) return null;

        try
        {
            UIElement? hitRoot = App.MainWindowInstance?.ContentFrame as UIElement;
            if (hitRoot == null)
            {
                DependencyObject? rootSearch = _activeSourceCard;
                while (rootSearch != null)
                {
                    if (rootSearch is Page page)
                    {
                        hitRoot = page;
                        break;
                    }
                    rootSearch = VisualTreeHelper.GetParent(rootSearch);
                }
            }
            if (hitRoot == null) return null;

            var targetRoot = (App.MainWindowInstance?.Content as UIElement) ?? XamlRoot?.Content ?? (UIElement)this;
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(pointInRoot, hitRoot, includeAllElements: false);
            foreach (var el in hits)
            {
                DependencyObject? cur = el;
                while (cur != null && !ReferenceEquals(cur, hitRoot))
                {
                    if (cur is MediaCard card)
                    {
                        if (!ReferenceEquals(card, _activeSourceCard) && card.CanAcceptHoverPreviewHandoff())
                        {
                            try
                            {
                                var ptInCard = targetRoot.TransformToVisual(card).TransformPoint(pointInRoot);
                                if (card.IsPointOverThumbnail(ptInCard))
                                {
                                    return card;
                                }
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                        break;
                    }
                    cur = VisualTreeHelper.GetParent(cur);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return null;
    }

    private void OnNeighborHandoffTimerTick(object? sender, object e)
    {
        _neighborHandoffTimer.Stop();
        var targetCard = _pendingHandoffCard;
        _pendingHandoffCard = null;

        if (targetCard == null || !targetCard.IsLoaded) return;
        if (_isExpanded || _isFlyoutOpen || _isClosingAnimated || _isCollapsingToCompact) return;
        if (ReferenceEquals(targetCard, _activeSourceCard)) return;
        if (Visibility != Visibility.Visible) return;

        if (!TryGetCursorDipPoint(out var dipPoint)) return;
        if (IsPointInsidePreviewInteractiveSafeZone(dipPoint)) return;

        var currentNeighbor = FindUnderlyingNeighborCard(dipPoint);
        if (ReferenceEquals(currentNeighbor, targetCard))
        {
            targetCard.ActivatePreviewHandoff(this);
        }
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isExpanded) return;

        // Guard against false exits when moving between child controls inside CardBorder
        try
        {
            var pt = e.GetCurrentPoint(CardBorder).Position;
            double defaultW = _compactTargetWidth > 0 ? _compactTargetWidth : 320;
            double defaultH = _compactTargetHeight > 0 ? _compactTargetHeight : 296;
            double w = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : defaultW);
            double h = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : defaultH);
            if (pt.X >= -4 && pt.X <= (w + 4) && pt.Y >= -4 && pt.Y <= (h + 4))
            {
                _isPointerInsideHost = true;
                _exitGraceTimer.Stop();
                return;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        CancelNeighborHandoff();
        _isPointerInsideHost = false;
        _exitGraceTimer.Stop();
        _exitGraceTimer.Start();
    }

    private void OnModalDismissBackdropPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        DismissPreviewAnimated();
    }

    private void OnModalDismissBackdropTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        DismissPreviewAnimated();
    }

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Prevent background clicks inside the card bounds from leaking through to underlying gallery cards
        e.Handled = true;
    }

    public bool IsPointOverCard(Windows.Foundation.Point pointInRoot)
    {
        if (Visibility != Visibility.Visible || CardBorder == null || _isClosingAnimated)
            return false;

        if (_isExpanded)
        {
            try
            {
                var targetRoot = (App.MainWindowInstance?.Content as UIElement) ?? (UIElement)this;
                var transform = CardBorder.TransformToVisual(targetRoot);
                double w = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : 800);
                double h = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : 600);
                var bounds = transform.TransformBounds(new Rect(0, 0, w, h));
                var expandedBounds = new Rect(bounds.X - 12, bounds.Y - 12, bounds.Width + 24, bounds.Height + 24);
                return expandedBounds.Contains(pointInRoot);
            }
            catch
            {
                // When expanded, clicks inside the modal card must never be dismissed by coordinate transform exceptions
                return true;
            }
        }

        try
        {
            var targetRoot = (App.MainWindowInstance?.Content as UIElement) ?? (UIElement)this;
            var transform = CardBorder.TransformToVisual(targetRoot);
            double defaultW = 320;
            double defaultH = 296;
            double w = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : defaultW);
            double h = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : defaultH);
            var bounds = transform.TransformBounds(new Rect(0, 0, w, h));
            var expandedBounds = new Rect(bounds.X - 10, bounds.Y - 10, bounds.Width + 20, bounds.Height + 20);
            return expandedBounds.Contains(pointInRoot);
        }
        catch
        {
            double left = _currentLeft >= 0 ? _currentLeft : CardBorder.Margin.Left;
            double top = _currentTop >= 0 ? _currentTop : CardBorder.Margin.Top;
            double w = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : 320);
            double h = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : 296);

            return pointInRoot.X >= (left - 10) && pointInRoot.X <= (left + w + 10) &&
                   pointInRoot.Y >= (top - 10) && pointInRoot.Y <= (top + h + 10);
        }
    }

    private void OnExitGraceTimerTick(object? sender, object e)
    {
        _exitGraceTimer.Stop();
        if (_isExpanded || _isClosingAnimated || _isCollapsingToCompact) return;
        if (!IsCursorOverHostOrSourceCard())
        {
            DismissPreviewAnimated();
        }
    }

    private void OnWatchdogTimerTick(object? sender, object e)
    {
        if (Visibility != Visibility.Visible || _activeItem == null)
        {
            _watchdogTimer.Stop();
            return;
        }

        if (AppServices.PlaybackViewModel.IsVideoPlayerActive)
        {
            _watchdogTimer.Stop();
            ClosePreview();
            return;
        }

        if (_isExpanded || _isClosingAnimated || _isCollapsingToCompact) return;

        if (!IsCursorOverHostOrSourceCard())
        {
            _watchdogTimer.Stop();
            DismissPreviewAnimated();
        }
    }

    private bool TryGetCursorDipPoint(out Windows.Foundation.Point dipPoint)
    {
        dipPoint = default;
        var hwnd = App.MainWindowInstance != null ? WindowHelper.GetWindowHandle(App.MainWindowInstance) : IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return false;
        if (!GetCursorPos(out POINT pt) || !ScreenToClient(hwnd, ref pt)) return false;

        double scale = XamlRoot?.RasterizationScale ?? (App.MainWindowInstance?.Content?.XamlRoot?.RasterizationScale ?? 1.0);
        if (scale <= 0.0) scale = 1.0;

        dipPoint = new Windows.Foundation.Point(pt.X / scale, pt.Y / scale);
        return true;
    }

    public bool IsCursorOverCardThumbnail(MediaCard card)
    {
        if (card == null || !card.IsLoaded) return false;
        if (!TryGetCursorDipPoint(out var dipPoint)) return true;

        FrameworkElement target = (card.PosterImageElement != null && card.PosterImageElement.IsLoaded && card.PosterImageElement.ActualHeight > 0)
            ? card.PosterImageElement
            : card;
        return IsPointInsideElement(target, dipPoint, 4.0);
    }

    private bool IsCursorOverHostOrSourceCard()
    {
        var retention = HoverIntentPolicy.EvaluateRetentionBeforeHitTest(
            isVisible: Visibility == Visibility.Visible,
            isClosingAnimated: _isClosingAnimated,
            isFlyoutOpen: _isFlyoutOpen,
            isExpanded: _isExpanded,
            isCollapsingToCompact: _isCollapsingToCompact,
            elapsedSinceOpenMs: (DateTime.UtcNow - _previewOpenTime).TotalMilliseconds);
        if (retention.HasValue)
        {
            return retention.Value;
        }

        try
        {
            if (!TryGetCursorDipPoint(out var dipPoint)) return _isPointerInsideHost;

            // Fast direct check against CardBorder known margin coordinates
            if (_currentLeft >= 0 && _currentTop >= 0)
            {
                double bw = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : 320;
                double bh = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : 296;
                if (dipPoint.X >= (_currentLeft - 16) && dipPoint.X <= (_currentLeft + bw + 16) &&
                    dipPoint.Y >= (_currentTop - 16) && dipPoint.Y <= (_currentTop + bh + 16))
                {
                    _isPointerInsideHost = true;
                    return true;
                }
            }

            bool overHost = IsPointInsideElement(CardBorder, dipPoint, 16);
            if (overHost)
            {
                _isPointerInsideHost = true;
                return true;
            }

            var sourceCard = _activeSourceCard;
            bool overCard = sourceCard != null && sourceCard.IsLoaded && IsPointInsideElement(sourceCard, dipPoint, 20);
            if (overCard)
            {
                return true;
            }

            _isPointerInsideHost = false;
            return false;
        }
        catch
        {
            return _isPointerInsideHost;
        }
    }

    private static bool IsPointInsideElement(FrameworkElement element, Windows.Foundation.Point dipPoint, double buffer)
    {
        if (element == null) return false;

        double w = element.ActualWidth > 0 ? element.ActualWidth : (!double.IsNaN(element.Width) && element.Width > 0 ? element.Width : 0);
        double h = element.ActualHeight > 0 ? element.ActualHeight : (!double.IsNaN(element.Height) && element.Height > 0 ? element.Height : 0);
        if (w <= 0 || h <= 0) return false;

        try
        {
            UIElement? root = App.MainWindowInstance?.Content ?? element.XamlRoot?.Content;
            GeneralTransform transform;
            try
            {
                transform = root != null ? element.TransformToVisual(root) : element.TransformToVisual(null);
            }
            catch
            {
                transform = element.TransformToVisual(null);
            }

            var topLeft = transform.TransformPoint(new Windows.Foundation.Point(0, 0));

            double minX = topLeft.X - buffer;
            double minY = topLeft.Y - buffer;
            double maxX = topLeft.X + w + buffer;
            double maxY = topLeft.Y + h + buffer;

            return dipPoint.X >= minX && dipPoint.X <= maxX && dipPoint.Y >= minY && dipPoint.Y <= maxY;
        }
        catch
        {
            return false;
        }
    }

    private void OnPlayerMediaEnded(MediaPlayer sender, object args)
    {
        App.MainDispatcher?.TryEnqueue(() =>
        {
            FadeVideoToPoster();
        });
    }

    private void FadeVideoToPoster()
    {
        if (_isExpanded) return;
        if (_isPreviewPlaybackFinished) return;
        _isPreviewPlaybackFinished = true;

        try
        {
            _loopTimer.Stop();
            LoopProgressBar.Visibility = Visibility.Collapsed;
            LoopProgressBar.Value = 0;

            try
            {
                _sharedPlayer?.Pause();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            EnsureHardwareRoundedClip();
            PreviewPosterBorder.Opacity = 1.0;
            var surface = ActivePreviewVideoSurface;

            var visual = ElementCompositionPreview.GetElementVisual(surface);
            if (visual != null && visual.Compositor != null)
            {
                var fadeAnim = visual.Compositor.CreateScalarKeyFrameAnimation();
                fadeAnim.Duration = TimeSpan.FromMilliseconds(220);
                fadeAnim.InsertKeyFrame(0.0f, 1.0f);
                fadeAnim.InsertKeyFrame(1.0f, 0.0f);
                visual.StartAnimation("Opacity", fadeAnim);
            }
            else
            {
                surface.Opacity = 0.0;
            }
        }
        catch
        {
            ActivePreviewVideoSurface.Opacity = 0.0;
            PreviewPosterBorder.Opacity = 1.0;
        }
    }

    private void DetachPlayerEvents(MediaPlayer? player)
    {
        if (player == null) return;
        try
        {
            var opened = Interlocked.Exchange(ref _activeMediaOpenedHandler, null);
            if (opened != null)
            {
                player.MediaOpened -= opened;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            var failed = Interlocked.Exchange(ref _activeMediaFailedHandler, null);
            if (failed != null)
            {
                player.MediaFailed -= failed;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            player.MediaEnded -= OnPlayerMediaEnded;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void CleanupActiveSources()
    {
        Interlocked.Increment(ref _playbackLoadGeneration);
        try
        {
            if (_sharedPlayer != null)
            {
                try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            try { _activeMediaSource?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _activeMediaSource = null;

            if (_activeRandomAccessStream != null)
            {
                try { _activeRandomAccessStream.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _activeRandomAccessStream = null;
            }

            if (_activeFileStream != null)
            {
                try { _activeFileStream.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _activeFileStream = null;
            }
            _currentlyLoadedPath = null;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void HidePreview() => ClosePreview();
    public void DismissPreview() => DismissPreviewAnimated();

    public void DismissPreviewAnimated()
    {
        if (Visibility != Visibility.Visible || _activeItem == null)
        {
            ClosePreview();
            return;
        }

        if (_isClosingAnimated)
        {
            return;
        }

        if (!ThemeHelper.IsAnimationEnabled)
        {
            ClosePreview();
            return;
        }

        try
        {
            CancelNeighborHandoff();
            _isClosingAnimated = true;
            _isCollapsingToCompact = false;
            _waitingForVideoFrameFadeIn = false;
            EnsureCardHitTestEnabled(false);

            var oldCts = _loadCts;
            _loadCts = null;
            try { oldCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try { _episodeHoverDebounceTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _pendingHoverEpisode = null;

            _videoStartTimer.Stop();
            _watchdogTimer.Stop();
            _loopTimer.Stop();
            _exitGraceTimer.Stop();

            lock (_playerLock)
            {
                if (_sharedPlayer != null)
                {
                    try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            }
            if (LoopProgressBar != null)
            {
                LoopProgressBar.Visibility = Visibility.Collapsed;
            }

            if (_activeSourceCard != null)
            {
                try { _activeSourceCard.SetHoveredTitleHidden(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            Services.Display.LumenUiBackdropService.Instance.SetActiveMaskRect(null);

            double curW = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : (!double.IsNaN(CardBorder.Width) && CardBorder.Width > 0 ? CardBorder.Width : 320.0);
            double curH = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : (!double.IsNaN(CardBorder.Height) && CardBorder.Height > 0 ? CardBorder.Height : 296.0);
            double curLeft = _currentLeft >= 0 ? _currentLeft : CardBorder.Margin.Left;
            double curTop = _currentTop >= 0 ? _currentTop : CardBorder.Margin.Top;
            if (_isExpanded && _expandedLayoutWidth > 0 && _expandedLayoutHeight > 0)
            {
                curW = _expandedLayoutWidth;
                curH = _expandedLayoutHeight;
                curLeft = _expandedLayoutLeft;
                curTop = _expandedLayoutTop;
            }

            float targetZ = GetTargetShadowTranslationZ();
            var startTrans = new Vector3(0f, 0f, targetZ);
            var startScale = Vector3.One;
            var startClipOff = Vector2.Zero;
            var startClipSize = new Vector2((float)curW, (float)curH);

            if (_activeMorphState.IsActive &&
                TryEvaluateActiveMorphAtNow(out var liveTrans, out var liveScale, out var liveClipOff, out var liveClipSize))
            {
                startTrans = liveTrans;
                startScale = liveScale;
                if (_activeMorphState.HasClip && liveClipSize.X > 1f && liveClipSize.Y > 1f)
                {
                    startClipOff = liveClipOff;
                    startClipSize = liveClipSize;
                }
            }

            float endScaleVal = 0.84f;
            float endDeltaX = 0f;
            float endDeltaY = 0f;
            Vector2 endClipOff = new((float)curW * 0.08f, (float)curH * 0.08f);
            Vector2 endClipSize = new((float)curW * 0.84f, (float)curH * 0.84f);

            if (Parent is FrameworkElement parent && TryGetSourceMediaRect(_activeSourceCard, parent, out Rect sourceAnchor))
            {
                float floor = _isExpanded ? 0.50f : 0.78f;
                var morphed = ComputeClippedMorphFromTarget(
                    sourceAnchor,
                    curLeft,
                    curTop,
                    curW,
                    curH,
                    minScaleFloor: floor,
                    pinTop: true);
                endScaleVal = morphed.Scale;
                endDeltaX = morphed.DeltaX;
                endDeltaY = morphed.DeltaY;
                endClipOff = morphed.ClipOffset;
                endClipSize = morphed.ClipSize;
            }

            bool wasExpanded = _isExpanded;
            RunCardCompositionMorph(new CardMorphSpec
            {
                Duration = TimeSpan.FromMilliseconds(wasExpanded ? 195 : 170),
                CenterPoint = new Vector3((float)(curW * 0.5), (float)(curH * 0.5), 0f),
                StartTranslation = startTrans,
                EndTranslation = new Vector3(endDeltaX, endDeltaY, targetZ),
                StartScale = startScale,
                EndScale = new Vector3(endScaleVal, endScaleVal, 1.0f),
                StartOpacity = 1.0f,
                EndOpacity = 0.0f,
                OpacityDuration = TimeSpan.FromMilliseconds(wasExpanded ? 185 : 160),
                StartClipOffset = startClipOff,
                EndClipOffset = endClipOff,
                StartClipSize = startClipSize,
                EndClipSize = endClipSize,
                ClipCornerRadius = Vector2.Zero,
                UseClip = true,
                UseCollapseEase = true,
                CoordinateExtraAnimations = (compositor, ease) =>
                {
                    if (wasExpanded && ModalDismissBackdrop != null && ModalDismissBackdrop.Visibility == Visibility.Visible)
                    {
                        var backdropVisual = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                        if (backdropVisual != null)
                        {
                            backdropVisual.StopAnimation("Opacity");
                            var fadeOutBd = compositor.CreateScalarKeyFrameAnimation();
                            fadeOutBd.Duration = TimeSpan.FromMilliseconds(185);
                            fadeOutBd.InsertKeyFrame(0.0f, Math.Clamp(backdropVisual.Opacity, 0.0f, 1.0f));
                            fadeOutBd.InsertKeyFrame(1.0f, 0.0f, ease);
                            backdropVisual.StartAnimation("Opacity", fadeOutBd);
                        }
                    }
                },
                OnCompleted = () => ClosePreview()
            });
        }
        catch
        {
            ClosePreview();
        }
    }

    public void ClosePreview()
    {
        _transitionGeneration++;
        _isClosingAnimated = false;
        _isCollapsingToCompact = false;
        _waitingForVideoFrameFadeIn = false;
        _activeMorphState.IsActive = false;
        CancelNeighborHandoff();
        DetachPendingBackdropBitmapHandlers();
        ClearGhostOverlay();
        _expandedLayoutLeft = -1;
        _expandedLayoutTop = -1;
        _expandedLayoutWidth = -1;
        _expandedLayoutHeight = -1;
        EnsureCardHitTestEnabled(true);

        CardBorder.RenderTransform = null;
        CardBorder.Translation = System.Numerics.Vector3.Zero;

        var oldCts = _loadCts;
        _loadCts = null;
        try { oldCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try { _episodeHoverDebounceTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _pendingHoverEpisode = null;
        _currentlyLoadedPath = null;

        _videoStartTimer.Stop();
        _watchdogTimer.Stop();
        _loopTimer.Stop();
        _exitGraceTimer.Stop();

        if (_activeSourceCard != null)
        {
            try { _activeSourceCard.SetHoveredTitleHidden(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _activeSourceCard.SelectionChanged -= OnSourceCardSelectionChanged;
        }
        Services.Display.LumenUiBackdropService.Instance.SetActiveMaskRect(null);
        _isFlyoutOpen = false;
        _isPreviewPlaybackFinished = false;

        _activeSourceCard = null;
        _activeItem = null;
        _activePreviewEpisode = null;
        _effectiveParentSeries = null;
        _isPointerInsideHost = false;
        _currentLeft = -1;
        _currentTop = -1;
        _originalTop = -1;
        _originalLeft = -1;
        _compactTargetWidth = 320.0;
        _compactTargetHeight = 296.0;
        _compactMediaHeight = 180.0;
        _isExpanded = false;

        if (EpisodesDropdownIcon != null)
        {
            EpisodesDropdownIcon.Glyph = "\uE70D";
            EpisodesDropdownIcon.RenderTransform = null;
        }
        if (EpisodesDropdownButton != null) EpisodesDropdownButton.Visibility = Visibility.Collapsed;
        if (EpisodesSectionBorder != null)
        {
            EpisodesSectionBorder.Visibility = Visibility.Collapsed;
            EpisodesSectionBorder.Opacity = 1.0;
            try
            {
                var epVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                if (epVisual != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(epVisual, EpisodesSectionBorder, "Opacity", "Translation");
                    epVisual.Opacity = 1.0f;
                    EpisodesSectionBorder.Translation = System.Numerics.Vector3.Zero;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        ClearEpisodesList();
        ApplyHoverCornerGeometry();
        if (MetadataContainerBorder != null)
        {
            MetadataContainerBorder.Opacity = 1.0;
            try
            {
                var metaVisual = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                if (metaVisual != null)
                {
                    metaVisual.StopAnimation("Opacity");
                    metaVisual.Opacity = 1.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (MediaRowDefinition != null) MediaRowDefinition.Height = new GridLength(180);
        if (TitleText != null) TitleText.FontSize = 13;
        if (DurationText != null) DurationText.FontSize = 11;
        if (QualityPillText != null) QualityPillText.FontSize = 9;
        if (HdrPillText != null) HdrPillText.FontSize = 9;
        if (ScrollEpisodesLeftButton != null) ScrollEpisodesLeftButton.Visibility = Visibility.Collapsed;
        if (ScrollEpisodesRightButton != null) ScrollEpisodesRightButton.Visibility = Visibility.Collapsed;
        if (ModalDismissBackdrop != null)
        {
            ModalDismissBackdrop.Visibility = Visibility.Collapsed;
            ModalDismissBackdrop.Opacity = 1.0;
            try
            {
                var bdVisual = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                if (bdVisual != null)
                {
                    bdVisual.StopAnimation("Opacity");
                    bdVisual.Opacity = 1.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Margin = new Thickness(0);
        Width = double.NaN;
        Height = double.NaN;

        CardBorder.HorizontalAlignment = HorizontalAlignment.Left;
        CardBorder.VerticalAlignment = VerticalAlignment.Top;
        CardBorder.Margin = new Thickness(0);
        CardBorder.Width = 320;
        CardBorder.Height = 296;

        try
        {
            _roundedPreviewPresenter?.SetActive(false);
            var activeSurface = ActivePreviewVideoSurface;
            if (ReferenceEquals(activeSurface, PreviewVideoPlayer))
            {
                PreviewVideoPlayer.Visibility = Visibility.Visible;
            }
            else if (PreviewVideoPlayer != null)
            {
                PreviewVideoPlayer.Visibility = Visibility.Collapsed;
            }
            lock (_playerLock)
            {
                if (_sharedPlayer != null)
                {
                    DetachPlayerEvents(_sharedPlayer);
                    try { _sharedPlayer.MediaEnded -= OnPlayerMediaEnded; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    try { _sharedPlayer.Pause(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    try { _sharedPlayer.Source = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            }
            if (PreviewVideoPlayer != null) PreviewVideoPlayer.Opacity = 0.0;
            if (PreviewVideoSwapChainPanel != null) PreviewVideoSwapChainPanel.Opacity = 0.0;
            PreviewPosterBrush.ImageSource = null;
            PreviousPosterBrush.ImageSource = null;
            PreviousPosterBorder.Opacity = 0.0;
            PreviewPosterBorder.Opacity = 1.0;
            LoopProgressBar.Visibility = Visibility.Collapsed;
            LoopProgressBar.Value = 0;
            CardBorder.Translation = System.Numerics.Vector3.Zero;
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(CardBorder);
                ClearCardClip(visual);
                if (visual != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(visual, CardBorder, "Scale", "Translation", "Offset", "Opacity");
                    visual.Scale = System.Numerics.Vector3.One;
                    visual.CenterPoint = System.Numerics.Vector3.Zero;
                    visual.Opacity = 1.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            UpdateSelectionVisuals(false);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        CleanupActiveSources();
        UpdateBottomGlassRefractionHost(false);

        Visibility = Visibility.Collapsed;
        if (_sharedPlayer != null)
        {
            _idlePlayerDisposeTimer.Stop();
            _idlePlayerDisposeTimer.Start();
        }
    }

    private void OnLoopTimerTick(object? sender, object e)
    {
        if (_sharedPlayer == null || _activeItem == null)
        {
            _loopTimer.Stop();
            return;
        }

        try
        {
            var session = _sharedPlayer.PlaybackSession;
            if (session == null || session.PlaybackState == MediaPlaybackState.None)
            {
                return;
            }

            var pos = session.Position;
            if (_waitingForVideoFrameFadeIn &&
                session.PlaybackState == MediaPlaybackState.Playing)
            {
                bool useSwapChain = _roundedPreviewPresenter != null && !_roundedPreviewPresenter.IsUsingFallback;
                bool ready = useSwapChain
                    ? _roundedPreviewPresenter!.HasRenderedFirstFrame
                    : (pos >= (_previewStart - TimeSpan.FromMilliseconds(250)) ||
                       (DateTime.UtcNow - _previewPlayInitiatedUtc).TotalMilliseconds >= 650);
                if (ready)
                {
                    _waitingForVideoFrameFadeIn = false;
                    FadeInVideoPlayer();
                }
            }

            var loopDuration = (_previewEnd - _previewStart).TotalSeconds;

            if (loopDuration > 0 && pos >= _previewStart)
            {
                var progress = Math.Clamp((pos - _previewStart).TotalSeconds / loopDuration, 0.0, 1.0);
                LoopProgressBar.Value = progress * 100.0;
            }

            TimeSpan maxDuration = (_activePreviewEpisode != null && _activePreviewEpisode.Duration > TimeSpan.Zero)
                ? _activePreviewEpisode.Duration
                : (_activeItem.Duration > TimeSpan.Zero ? _activeItem.Duration : TimeSpan.Zero);

            // Handle preview boundary reached
            if (pos >= _previewEnd || (maxDuration > TimeSpan.Zero && pos >= maxDuration))
            {
                if (_isExpanded)
                {
                    // Seamlessly loop the preview in the expanded modal
                    try
                    {
                        session.Position = _previewStart;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                else
                {
                    FadeVideoToPoster();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VideoHoverPreview] LoopTimer tick error: {ex.Message}");
        }
    }

    private void OnMediaBannerTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
        OnPlayClicked(sender, e);
    }

    private void OnPlayClicked(object sender, RoutedEventArgs e)
    {
        var itemToPlay = (_isExpanded && _effectiveParentSeries != null) ? _effectiveParentSeries : _activeItem;
        ClosePreview();

        if (itemToPlay != null)
        {
            try
            {
                if (itemToPlay.IsLumexStream)
                {
                    _ = PlayLumexFromPreviewAsync(itemToPlay);
                }
                else if (itemToPlay.IsVideo)
                {
                    AppServices.VideoViewModel.PlayVideo(itemToPlay);
                    if (App.MainWindowInstance?.ContentFrame?.CurrentSourcePageType != typeof(Pages.VideoPage))
                    {
                        AppServices.Navigation.NavigateTo(PageKeys.Videos);
                    }
                }
                else
                {
                    AppServices.PlaybackViewModel.PlayTrack(itemToPlay);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[VideoHoverPreview] Failed to play: {ex.Message}");
            }
        }
    }

    private static async Task PlayLumexFromPreviewAsync(MediaItem itemToPlay, MediaItem? specificEpisode = null)
    {
        try
        {
            await AppServices.LumexPlayback.PlayFromHoverPreviewAsync(itemToPlay, specificEpisode).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VideoHoverPreview] Failed to play Lumex item: {ex.Message}");
        }
    }

    private async void OnLumexRemoveClicked(object sender, RoutedEventArgs e)
    {
        var item = _activeItem;
        ClosePreview();
        if (item == null) return;

        try
        {
            await AppServices.LumexViewModel.RemovePooledCardByMediaAsync(item);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VideoHoverPreview] Failed to remove Lumex item: {ex.Message}");
        }
    }

    private void OnEpisodesDropdownClicked(object sender, RoutedEventArgs e)
    {
        ToggleEpisodesExpansion();
    }

    private void OnEpisodesDropdownPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
    }

    private void OnEpisodesDropdownPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
    }

    private void ToggleEpisodesExpansion()
    {
        _isExpanded = !_isExpanded;
        UpdateEpisodesExpansionState();
    }

    private void UpdateEpisodesExpansionState()
    {
        double compactWidth = _compactTargetWidth > 0 ? _compactTargetWidth : 320.0;
        double compactHeight = _compactTargetHeight > 0 ? _compactTargetHeight : 296.0;

        var seriesItem = (_activeItem?.IsSeries == true && _activeItem.Episodes?.Count > 0)
            ? _activeItem
            : _effectiveParentSeries;

        if (seriesItem == null || seriesItem.Episodes == null || seriesItem.Episodes.Count == 0)
        {
            if (_activeItem != null)
            {
                if (!string.IsNullOrEmpty(_activeItem.SeriesTitle))
                {
                    seriesItem = AppServices.VideoViewModel?.FilteredVideos?.FirstOrDefault(s =>
                        s.IsSeries && string.Equals(s.Title, _activeItem.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                }
                if (seriesItem == null)
                {
                    var allConsolidated = TvShowHelper.ConsolidateVideoLibrary(MediaLibraryService.VideoTracks);
                    seriesItem = allConsolidated.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                        e.Equals(_activeItem) ||
                        (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, _activeItem.Id, StringComparison.Ordinal)) ||
                        (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, _activeItem.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);

                    if (seriesItem == null)
                    {
                        var tvInfo = TvShowHelper.ExtractTvEpisodeInfo(_activeItem);
                        if (tvInfo != null)
                        {
                            seriesItem = allConsolidated.FirstOrDefault(s => s.IsSeries && string.Equals(s.Title, tvInfo.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                }
            }
        }

        var displayItem = seriesItem ?? _activeItem;
        bool hasEpisodes = seriesItem?.Episodes?.Count > 0;

        if (_isExpanded && displayItem != null)
        {
            if (EpisodesDropdownIcon != null)
            {
                EpisodesDropdownIcon.Glyph = "\uE70E"; // Upward chevron when expanded
                EpisodesDropdownIcon.RenderTransform = null;
            }
            if (EpisodesDropdownButton != null) ToolTipService.SetToolTip(EpisodesDropdownButton, "Collapse");

            bool resumingFromCollapse = _isCollapsingToCompact && _activeMorphState.IsActive;
            _isCollapsingToCompact = false;
            _isClosingAnimated = false;
            EnsureCardHitTestEnabled(true);
            CardBorder.RenderTransform = null;

            // ── Phase 1: Capture compact card geometry BEFORE layout changes ──
            double compactLeft = _originalLeft >= 0 ? _originalLeft : (_currentLeft >= 0 ? _currentLeft : 12.0);
            double compactTop = _originalTop >= 0 ? _originalTop : (_currentTop >= 0 ? _currentTop : 12.0);
            double compactW = resumingFromCollapse
                ? compactWidth
                : (CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : compactWidth);
            double compactH = resumingFromCollapse
                ? compactHeight
                : (CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : compactHeight);

            // Calculate dynamic dimensions for a cinematic modal view
            FrameworkElement? parent = Parent as FrameworkElement;
            double parentWidth = parent?.ActualWidth > 0 ? parent.ActualWidth : 1600.0;
            double parentHeight = parent?.ActualHeight > 0 ? parent.ActualHeight : 900.0;

            double maxBottom = parentHeight - 78.0; // Reserve space for TransportBar clearance

            double expandedWidth;
            double expandedHeight;
            double videoExpandedHeight;

            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            bool isLumen = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
            bool modalHasUiSnapshot = isLumen &&
                !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
                App.MainWindowInstance?.IsVideoPlaybackActive != true &&
                Services.Display.LumenUiBackdropService.Instance.HasUiSnapshot;
            Brush modalCardBg = isLumen
                ? (modalHasUiSnapshot
                    ? (_transparentCardBrush ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent))
                    : CreateLumenPreviewAcrylicBrush(isLight))
                : new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 252, 252, 254)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 24, 24, 28));
            Brush modalSectionBg = isLumen
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : modalCardBg;
            CardBorder.Background = modalCardBg;
            UpdateBottomGlassRefractionHost(isLumen);

            if (hasEpisodes && seriesItem?.Episodes != null && seriesItem.Episodes.Count > 0)
            {
                if (_activePreviewEpisode == null || !seriesItem.Episodes.Contains(_activePreviewEpisode))
                {
                    _activePreviewEpisode = seriesItem.Episodes[0];
                }

                // Generous modal with episodes lineup at bottom
                double maxAvailableWidth = Math.Max(320.0, parentWidth - 32.0);
                double minTargetW = Math.Min(720.0, maxAvailableWidth);
                double maxTargetW = Math.Min(1180.0, maxAvailableWidth);
                expandedWidth = minTargetW <= maxTargetW ? Math.Clamp(parentWidth * 0.58, minTargetW, maxTargetW) : maxAvailableWidth;
                if (expandedWidth > maxAvailableWidth) expandedWidth = maxAvailableWidth;

                const double metadataRequiredHeight = 105.0;
                const double episodesRequiredHeight = 235.0;
                double nonVideoHeight = metadataRequiredHeight + episodesRequiredHeight; // 340px

                double maxAvailableHeight = Math.Max(340.0, maxBottom - 20.0);
                double minTargetH = Math.Min(680.0, maxAvailableHeight);
                double maxTargetH = Math.Min(880.0, maxAvailableHeight);
                expandedHeight = minTargetH <= maxTargetH ? Math.Clamp(maxBottom * 0.84, minTargetH, maxTargetH) : maxAvailableHeight;
                if (expandedHeight > maxAvailableHeight) expandedHeight = maxAvailableHeight;

                double maxVideoH = Math.Max(120.0, expandedHeight - nonVideoHeight);
                double minVideoH = Math.Min(260.0, maxVideoH);
                double maxVideoClamped = Math.Min(420.0, maxVideoH);
                videoExpandedHeight = minVideoH <= maxVideoClamped ? Math.Clamp(expandedHeight - nonVideoHeight, minVideoH, maxVideoClamped) : maxVideoH;
                expandedHeight = videoExpandedHeight + nonVideoHeight;
                if (expandedHeight > maxAvailableHeight)
                {
                    expandedHeight = maxAvailableHeight;
                    videoExpandedHeight = Math.Max(120.0, expandedHeight - nonVideoHeight);
                }

                if (MetadataContainerBorder != null)
                {
                    MetadataContainerBorder.Background = modalSectionBg;
                }

                if (EpisodesSectionBorder != null)
                {
                    EpisodesSectionBorder.Background = modalSectionBg;
                    EpisodesSectionBorder.Opacity = 1.0;
                    EpisodesSectionBorder.Visibility = Visibility.Visible;
                }
                ApplyHoverCornerGeometry();

                try
                {
                    PopulateEpisodesList(seriesItem);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                App.MainDispatcher?.TryEnqueue(() => UpdateEpisodeScrollButtons());
            }
            else
            {
                // Standalone video (16:9 widescreen presentation)
                double maxAvailableWidth = Math.Max(280.0, parentWidth - 48.0);
                double minTargetW = Math.Min(520.0, maxAvailableWidth);
                double maxTargetW = Math.Min(700.0, maxAvailableWidth);
                expandedWidth = minTargetW <= maxTargetW ? Math.Clamp(parentWidth * 0.46, minTargetW, maxTargetW) : maxAvailableWidth;
                if (expandedWidth > maxAvailableWidth) expandedWidth = maxAvailableWidth;

                const double metadataRequiredHeight = 118.0;
                videoExpandedHeight = Math.Round(expandedWidth * 9.0 / 16.0);
                expandedHeight = videoExpandedHeight + metadataRequiredHeight;

                double maxAvailableHeight = Math.Max(260.0, maxBottom - 20.0);
                if (expandedHeight > maxAvailableHeight)
                {
                    expandedHeight = maxAvailableHeight;
                    videoExpandedHeight = Math.Max(120.0, expandedHeight - metadataRequiredHeight);
                }

                if (MetadataContainerBorder != null)
                {
                    MetadataContainerBorder.Background = modalSectionBg;
                }

                if (EpisodesSectionBorder != null)
                {
                    EpisodesSectionBorder.Visibility = Visibility.Collapsed;
                }
                ApplyHoverCornerGeometry();
            }

            // Scale typography for expanded view & update title
            if (TitleText != null)
            {
                TitleText.Text = displayItem.Title;
                TitleText.FontSize = 16;
            }
            if (DurationText != null)
            {
                DurationText.Text = displayItem.DurationText;
                DurationText.FontSize = 12;
            }
            if (QualityPillText != null) QualityPillText.FontSize = 10;
            if (HdrPillText != null) HdrPillText.FontSize = 10;

            // ── Phase 2: Apply expanded layout (Dead-centre XAML layout with 39px bottom clearance) ──
            double expandedLeft = Math.Max(12.0, (parentWidth - expandedWidth) / 2.0);
            double expandedTop = Math.Max(12.0, (parentHeight - expandedHeight - 39.0) / 2.0);

            _expandedLayoutLeft = expandedLeft;
            _expandedLayoutTop = expandedTop;
            _expandedLayoutWidth = expandedWidth;
            _expandedLayoutHeight = expandedHeight;

            CardBorder.HorizontalAlignment = HorizontalAlignment.Center;
            CardBorder.VerticalAlignment = VerticalAlignment.Center;
            CardBorder.Margin = new Thickness(0, 0, 0, 39);
            CardBorder.Width = expandedWidth;
            CardBorder.Height = expandedHeight;
            _currentLeft = expandedLeft;
            _currentTop = expandedTop;

            if (MediaRowDefinition != null)
            {
                MediaRowDefinition.Height = new GridLength(videoExpandedHeight);
            }

            if (ModalDismissBackdrop != null)
            {
                ModalDismissBackdrop.Opacity = 1.0;
                ModalDismissBackdrop.Visibility = Visibility.Visible;
            }

            // Synchronize all toggle button states in expanded view
            bool inWatchlist = displayItem.Episodes?.Count > 0
                ? displayItem.Episodes.Any(ep => AppServices.Playback.Queue.Any(t => IsQueueMatch(t, ep)))
                : AppServices.Playback.Queue.Any(t => IsQueueMatch(t, displayItem));
            UpdateWatchlistVisuals(inWatchlist);
            UpdateFavoriteVisuals(displayItem.IsFavorite);
            UpdateSelectionVisuals(displayItem.IsSelected);
            UpdateMuteVisuals();

            EnsureHardwareRoundedClip();

            // Ensure preview video playback is running in the expanded modal
            _isPreviewPlaybackFinished = false;
            var activeSurface = ActivePreviewVideoSurface;
            if (activeSurface != null) activeSurface.Visibility = Visibility.Visible;
            _videoStartTimer.Stop();
            var targetForPlayback = _activePreviewEpisode ?? displayItem;
            if (targetForPlayback != null)
            {
                var targetPath = targetForPlayback.SourcePath ?? targetForPlayback.FilePath;
                if (string.IsNullOrWhiteSpace(targetPath))
                {
                    targetPath = _activeItem?.SourcePath ?? _activeItem?.FilePath;
                }

                if (!string.IsNullOrEmpty(targetPath) &&
                    string.Equals(_currentlyLoadedPath, targetPath, StringComparison.OrdinalIgnoreCase) &&
                    _sharedPlayer != null && _sharedPlayer.Source != null)
                {
                    // Already loaded: seamlessly resume or keep playing in expanded modal
                    try
                    {
                        var session = _sharedPlayer.PlaybackSession;
                        if (session != null && session.PlaybackState != MediaPlaybackState.Playing)
                        {
                            if (session.Position >= _previewEnd || session.Position < _previewStart)
                            {
                                session.Position = _previewStart;
                            }
                            _sharedPlayer.Play();
                        }
                        _loopTimer.Start();
                        EnsureHardwareRoundedClip();
                        FadeInVideoPlayer();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                else
                {
                    _ = StartPreviewPlaybackAsync(targetForPlayback, _loadCts?.Token ?? CancellationToken.None);
                }
            }

            // ── Phase 3: Pure Composition Connected-Morph (Translation + Uniform Scale + Clip + Backdrop) ──
            PlayExpandAnimation(compactLeft, compactTop, compactW, compactH, expandedWidth, expandedHeight, expandedLeft, expandedTop, resumingFromCollapse);
        }
        else
        {
            _isExpanded = false;
            if (EpisodesDropdownIcon != null)
            {
                EpisodesDropdownIcon.Glyph = "\uE70D"; // Downward chevron when minimized
                EpisodesDropdownIcon.RenderTransform = null;
            }
            if (EpisodesDropdownButton != null) ToolTipService.SetToolTip(EpisodesDropdownButton, "Expand");

            CardBorder.RenderTransform = null;

            double expandedW = _expandedLayoutWidth > 0
                ? _expandedLayoutWidth
                : (CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : CardBorder.Width);
            double expandedH = _expandedLayoutHeight > 0
                ? _expandedLayoutHeight
                : (CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : CardBorder.Height);

            FrameworkElement? parentElem = Parent as FrameworkElement;
            double pWidth = parentElem?.ActualWidth > 0 ? parentElem.ActualWidth : (ActualWidth > 0 ? ActualWidth : 1600.0);
            double pHeight = parentElem?.ActualHeight > 0 ? parentElem.ActualHeight : (ActualHeight > 0 ? ActualHeight : 900.0);

            double expandedLeft = _expandedLayoutLeft >= 0 ? _expandedLayoutLeft : Math.Max(12.0, (pWidth - expandedW) / 2.0);
            double expandedTop = _expandedLayoutTop >= 0 ? _expandedLayoutTop : Math.Max(12.0, (pHeight - expandedH - 39.0) / 2.0);

            double targetLeft = _originalLeft >= 0 ? _originalLeft : 12.0;
            double targetTop = _originalTop >= 0 ? _originalTop : 12.0;

            if (!ThemeHelper.IsAnimationEnabled)
            {
                ApplyCompactModalState(targetLeft, targetTop, compactWidth, compactHeight, fadeInMetadata: false);
                return;
            }

            // Keep the expanded layout intact during the GPU collapse morph so zero layout rebuild or
            // episode-list teardown blocks frame 0; ApplyCompactModalState commits atomically in OnCompleted.
            _isCollapsingToCompact = true;
            PlayCollapseAnimation(expandedLeft, expandedTop, expandedW, expandedH,
                compactWidth, compactHeight, targetLeft, targetTop);
        }
    }

    private void ApplyCompactModalState(double targetLeft, double targetTop, double compactWidth, double compactHeight, bool fadeInMetadata)
    {
        _isCollapsingToCompact = false;
        _activeMorphState.IsActive = false;

        if (TitleText != null)
        {
            TitleText.Text = _activeItem?.Title ?? string.Empty;
            TitleText.FontSize = 13;
        }
        if (DurationText != null)
        {
            DurationText.Text = _activeItem?.DurationText ?? string.Empty;
            DurationText.FontSize = 11;
        }
        if (QualityPillText != null) QualityPillText.FontSize = 9;
        if (HdrPillText != null) HdrPillText.FontSize = 9;

        if (ModalDismissBackdrop != null)
        {
            ModalDismissBackdrop.Visibility = Visibility.Collapsed;
            ModalDismissBackdrop.Opacity = 1.0;
            try
            {
                var bdVisual = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                if (bdVisual != null)
                {
                    bdVisual.StopAnimation("Opacity");
                    bdVisual.Opacity = 1.0f;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        CardBorder.HorizontalAlignment = HorizontalAlignment.Left;
        CardBorder.VerticalAlignment = VerticalAlignment.Top;
        CardBorder.Margin = new Thickness(targetLeft, targetTop, 0, 0);
        CardBorder.Width = compactWidth;
        CardBorder.Height = compactHeight;
        _currentLeft = targetLeft;
        _currentTop = targetTop;
        _expandedLayoutLeft = -1;
        _expandedLayoutTop = -1;
        _expandedLayoutWidth = -1;
        _expandedLayoutHeight = -1;

        if (MediaRowDefinition != null)
        {
            MediaRowDefinition.Height = new GridLength(_compactMediaHeight > 0 ? _compactMediaHeight : 180.0);
        }

        if (EpisodesSectionBorder != null)
        {
            EpisodesSectionBorder.Visibility = Visibility.Collapsed;
            EpisodesSectionBorder.Opacity = 1.0;
            ClearEpisodesList();
            try
            {
                var epVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                if (epVisual != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(epVisual, EpisodesSectionBorder, "Opacity", "Translation");
                    epVisual.Opacity = 1.0f;
                    EpisodesSectionBorder.Translation = System.Numerics.Vector3.Zero;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        ApplyBackdropTheming();
        EnsureHardwareRoundedClip();
        try { CardBorder.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (MetadataContainerBorder != null)
        {
            var metaVisual = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
            if (metaVisual != null)
            {
                metaVisual.StopAnimation("Opacity");
                if (fadeInMetadata && ThemeHelper.IsAnimationEnabled)
                {
                    var compositor = metaVisual.Compositor;
                    var ease = CreateFluentDecelerateEase(compositor);
                    var metaIn = compositor.CreateScalarKeyFrameAnimation();
                    metaIn.Duration = TimeSpan.FromMilliseconds(120);
                    metaIn.InsertKeyFrame(0.0f, 0.35f);
                    metaIn.InsertKeyFrame(1.0f, 1.0f, ease);
                    metaVisual.Opacity = 0.35f;
                    metaVisual.StartAnimation("Opacity", metaIn);
                }
                else
                {
                    metaVisual.Opacity = 1.0f;
                }
            }
        }
    }

    /// <summary>
    /// ConnectedAnimation-style expand morph: animates the card from its compact footprint
    /// to the expanded centered modal using unified GPU Composition Translation + uniform Scale + Clip.
    /// </summary>
    private void PlayExpandAnimation(
        double compactLeft, double compactTop, double compactW, double compactH,
        double expandedW, double expandedH, double expandedLeft, double expandedTop,
        bool resumingFromCollapse = false)
    {
        try
        {
            float targetZ = GetTargetShadowTranslationZ();
            var restTranslation = targetZ > 0f ? new Vector3(0f, 0f, targetZ) : System.Numerics.Vector3.Zero;

            if (!ThemeHelper.IsAnimationEnabled)
            {
                _transitionGeneration++;
                _activeMorphState.IsActive = false;
                var v = ElementCompositionPreview.GetElementVisual(CardBorder);
                ClearCardClip(v);
                if (v != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(v, CardBorder, "Scale", "Translation", "Opacity");
                    v.CenterPoint = Vector3.Zero;
                    v.Scale = Vector3.One;
                    v.Opacity = 1.0f;
                }
                CardBorder.Translation = restTranslation;
                if (ModalDismissBackdrop != null)
                {
                    var bv = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                    if (bv != null) bv.Opacity = 1.0f;
                }
                if (EpisodesSectionBorder != null && EpisodesSectionBorder.Visibility == Visibility.Visible)
                {
                    var ev = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                    if (ev != null) ev.Opacity = 1.0f;
                }
                return;
            }

            Vector3 liveTrans = default;
            Vector3 liveScale = Vector3.One;
            Vector2 liveClipOff = Vector2.Zero;
            Vector2 liveClipSize = Vector2.Zero;
            bool hasActiveMidFlight = resumingFromCollapse &&
                                      TryEvaluateActiveMorphAtNow(out liveTrans, out liveScale, out liveClipOff, out liveClipSize);

            var (compactScale, deltaX, deltaY, compactClipOff, compactClipSize) = ComputeModalCompactMorph(
                compactLeft, compactTop, compactW, compactH,
                expandedLeft, expandedTop, expandedW, expandedH);

            Vector3 startTrans = hasActiveMidFlight ? new Vector3(liveTrans.X, liveTrans.Y, targetZ) : new Vector3(deltaX, deltaY, targetZ);
            Vector3 startScale = hasActiveMidFlight ? liveScale : new Vector3(compactScale, compactScale, 1.0f);
            Vector2 startClipOff = hasActiveMidFlight ? liveClipOff : compactClipOff;
            Vector2 startClipSize = hasActiveMidFlight ? liveClipSize : compactClipSize;

            RunCardCompositionMorph(new CardMorphSpec
            {
                Duration = TimeSpan.FromMilliseconds(280),
                CenterPoint = new Vector3((float)(expandedW * 0.5), (float)(expandedH * 0.5), 0f),
                StartTranslation = startTrans,
                EndTranslation = restTranslation,
                StartScale = startScale,
                EndScale = Vector3.One,
                StartOpacity = 1.0f,
                EndOpacity = 1.0f,
                StartClipOffset = startClipOff,
                EndClipOffset = Vector2.Zero,
                StartClipSize = startClipSize,
                EndClipSize = new Vector2((float)expandedW, (float)expandedH),
                ClipCornerRadius = Vector2.Zero,
                UseClip = true,
                TrackActiveMorph = true,
                FlushLayoutBeforeStart = true,
                CoordinateExtraAnimations = (compositor, ease) =>
                {
                    if (ModalDismissBackdrop != null)
                    {
                        var backdropVisual = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                        if (backdropVisual != null)
                        {
                            backdropVisual.StopAnimation("Opacity");
                            float bdFrom = hasActiveMidFlight ? Math.Clamp(backdropVisual.Opacity, 0f, 1f) : 0.0f;
                            var backdropFade = compositor.CreateScalarKeyFrameAnimation();
                            backdropFade.Duration = TimeSpan.FromMilliseconds(280);
                            backdropFade.InsertKeyFrame(0.0f, bdFrom);
                            backdropFade.InsertKeyFrame(1.0f, 1.0f, ease);
                            backdropVisual.Opacity = bdFrom;
                            backdropVisual.StartAnimation("Opacity", backdropFade);
                        }
                    }

                    if (MetadataContainerBorder != null)
                    {
                        var metaVisual = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                        if (metaVisual != null)
                        {
                            metaVisual.StopAnimation("Opacity");
                            var metaFade = compositor.CreateScalarKeyFrameAnimation();
                            metaFade.Duration = TimeSpan.FromMilliseconds(185);
                            metaFade.InsertKeyFrame(0.0f, 0.45f);
                            metaFade.InsertKeyFrame(1.0f, 1.0f, ease);
                            metaVisual.Opacity = 0.45f;
                            metaVisual.StartAnimation("Opacity", metaFade);
                        }
                    }

                    if (EpisodesSectionBorder != null && EpisodesSectionBorder.Visibility == Visibility.Visible)
                    {
                        EpisodesSectionBorder.Opacity = 1.0;
                        EpisodesSectionBorder.RenderTransform = null;
                        VisualDiagnosticsHelper.EnableTranslation(EpisodesSectionBorder);
                        var epVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                        if (epVisual != null)
                        {
                            VisualDiagnosticsHelper.SafeStopVisualAnimations(epVisual, EpisodesSectionBorder, "Opacity", "Translation");

                            float epFrom = hasActiveMidFlight ? Math.Clamp(epVisual.Opacity, 0f, 1f) : 0.0f;
                            var epFadeAnim = compositor.CreateScalarKeyFrameAnimation();
                            epFadeAnim.Duration = TimeSpan.FromMilliseconds(210);
                            if (!hasActiveMidFlight) epFadeAnim.DelayTime = TimeSpan.FromMilliseconds(45);
                            epFadeAnim.InsertKeyFrame(0.0f, epFrom);
                            epFadeAnim.InsertKeyFrame(1.0f, 1.0f, ease);
                            epVisual.Opacity = epFrom;
                            epVisual.StartAnimation("Opacity", epFadeAnim);

                            if (!hasActiveMidFlight)
                            {
                                EpisodesSectionBorder.Translation = new Vector3(0f, 14f, 0f);
                                var epSlide = compositor.CreateVector3KeyFrameAnimation();
                                epSlide.Duration = TimeSpan.FromMilliseconds(235);
                                epSlide.DelayTime = TimeSpan.FromMilliseconds(35);
                                epSlide.InsertKeyFrame(0.0f, new Vector3(0f, 14f, 0f));
                                epSlide.InsertKeyFrame(1.0f, Vector3.Zero, ease);
                                epVisual.StartAnimation("Translation", epSlide);
                            }
                            else
                            {
                                EpisodesSectionBorder.Translation = Vector3.Zero;
                            }
                        }
                    }
                },
                OnCompleted = () =>
                {
                    EnsureHardwareRoundedClip();
                    var activeSurface = ActivePreviewVideoSurface;
                    if (activeSurface != null)
                    {
                        activeSurface.Visibility = Visibility.Visible;
                        if (_sharedPlayer != null && (_sharedPlayer.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing || _sharedPlayer.Source != null))
                        {
                            activeSurface.Opacity = 1.0;
                            var vpVisual = ElementCompositionPreview.GetElementVisual(activeSurface);
                            if (vpVisual != null) vpVisual.Opacity = 1.0f;
                        }
                    }
                    if (EpisodesSectionBorder != null && EpisodesSectionBorder.Visibility == Visibility.Visible)
                    {
                        EpisodesSectionBorder.Opacity = 1.0;
                        EpisodesSectionBorder.Translation = Vector3.Zero;
                        var epVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                        if (epVisual != null) epVisual.Opacity = 1.0f;
                    }
                    if (ModalDismissBackdrop != null)
                    {
                        var bv = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                        if (bv != null) bv.Opacity = 1.0f;
                    }
                }
            });
        }
        catch
        {
            CardBorder.RenderTransform = null;
        }
    }

    private (float Scale, float DeltaX, float DeltaY, Vector2 ClipOffset, Vector2 ClipSize) ComputeModalCompactMorph(
        double compactLeft, double compactTop, double compactW, double compactH,
        double expandedLeft, double expandedTop, double expandedW, double expandedH)
    {
        double nonEpisodeH = Math.Max(compactH, expandedH - (EpisodesSectionBorder?.Visibility == Visibility.Visible ? 235.0 : 0.0));
        float compactScaleFloor = Math.Clamp((float)(compactH / nonEpisodeH), 0.54f, 0.85f);
        return ComputeClippedMorphFromTarget(
            new Rect(compactLeft, compactTop, compactW, compactH),
            expandedLeft,
            expandedTop,
            expandedW,
            expandedH,
            minScaleFloor: compactScaleFloor,
            pinTop: true);
    }

    /// <summary>
    /// ConnectedAnimation-style collapse morph: shrinks and clips the expanded modal cleanly back
    /// to its compact card anchor on GPU Composition before swapping back to the 320x296 layout.
    /// </summary>
    private void PlayCollapseAnimation(
        double expandedLeft, double expandedTop, double expandedW, double expandedH,
        double compactW, double compactH, double compactLeft, double compactTop)
    {
        try
        {
            if (!ThemeHelper.IsAnimationEnabled)
            {
                _transitionGeneration++;
                _activeMorphState.IsActive = false;
                var v = ElementCompositionPreview.GetElementVisual(CardBorder);
                ClearCardClip(v);
                if (v != null)
                {
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(v, CardBorder, "Scale", "Translation", "Opacity");
                    v.Scale = Vector3.One;
                    v.CenterPoint = Vector3.Zero;
                    v.Opacity = 1.0f;
                }
                ApplyCompactModalState(compactLeft, compactTop, compactW, compactH, fadeInMetadata: false);
                return;
            }

            float targetZ = GetTargetShadowTranslationZ();
            var restTranslation = targetZ > 0f ? new Vector3(0f, 0f, targetZ) : System.Numerics.Vector3.Zero;

            bool hasActiveMidFlight = TryEvaluateActiveMorphAtNow(out Vector3 liveTrans, out Vector3 liveScale, out Vector2 liveClipOff, out Vector2 liveClipSize);

            var (compactScale, deltaX, deltaY, compactClipOff, compactClipSize) = ComputeModalCompactMorph(
                compactLeft, compactTop, compactW, compactH,
                expandedLeft, expandedTop, expandedW, expandedH);

            Vector3 startTrans = hasActiveMidFlight ? new Vector3(liveTrans.X, liveTrans.Y, targetZ) : restTranslation;
            Vector3 startScale = hasActiveMidFlight ? liveScale : Vector3.One;
            Vector2 startClipOff = hasActiveMidFlight ? liveClipOff : Vector2.Zero;
            Vector2 startClipSize = hasActiveMidFlight ? liveClipSize : new Vector2((float)expandedW, (float)expandedH);

            RunCardCompositionMorph(new CardMorphSpec
            {
                Duration = TimeSpan.FromMilliseconds(230),
                CenterPoint = new Vector3((float)(expandedW * 0.5), (float)(expandedH * 0.5), 0f),
                StartTranslation = startTrans,
                EndTranslation = new Vector3(deltaX, deltaY, targetZ),
                StartScale = startScale,
                EndScale = new Vector3(compactScale, compactScale, 1.0f),
                StartOpacity = 1.0f,
                EndOpacity = 1.0f,
                StartClipOffset = startClipOff,
                EndClipOffset = compactClipOff,
                StartClipSize = startClipSize,
                EndClipSize = compactClipSize,
                ClipCornerRadius = Vector2.Zero,
                UseClip = true,
                UseCollapseEase = true,
                TrackActiveMorph = true,
                FlushLayoutBeforeStart = false,
                CoordinateExtraAnimations = (compositor, ease) =>
                {
                    if (EpisodesSectionBorder != null && EpisodesSectionBorder.Visibility == Visibility.Visible)
                    {
                        var episodesVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                        if (episodesVisual != null)
                        {
                            episodesVisual.StopAnimation("Opacity");
                            float epFrom = Math.Clamp(episodesVisual.Opacity, 0f, 1f);
                            var fadeOutEp = compositor.CreateScalarKeyFrameAnimation();
                            fadeOutEp.Duration = TimeSpan.FromMilliseconds(110);
                            fadeOutEp.InsertKeyFrame(0.0f, epFrom);
                            fadeOutEp.InsertKeyFrame(1.0f, 0.0f, ease);
                            episodesVisual.StartAnimation("Opacity", fadeOutEp);
                        }
                    }

                    if (ModalDismissBackdrop != null)
                    {
                        var backdropVisual = ElementCompositionPreview.GetElementVisual(ModalDismissBackdrop);
                        if (backdropVisual != null)
                        {
                            backdropVisual.StopAnimation("Opacity");
                            float bdFrom = Math.Clamp(backdropVisual.Opacity, 0f, 1f);
                            var fadeOutBd = compositor.CreateScalarKeyFrameAnimation();
                            fadeOutBd.Duration = TimeSpan.FromMilliseconds(210);
                            fadeOutBd.InsertKeyFrame(0.0f, bdFrom);
                            fadeOutBd.InsertKeyFrame(1.0f, 0.0f, ease);
                            backdropVisual.StartAnimation("Opacity", fadeOutBd);
                        }
                    }

                    if (MetadataContainerBorder != null)
                    {
                        var metaVisual = ElementCompositionPreview.GetElementVisual(MetadataContainerBorder);
                        if (metaVisual != null)
                        {
                            metaVisual.StopAnimation("Opacity");
                            float metaFrom = Math.Clamp(metaVisual.Opacity, 0f, 1f);
                            var fadeMeta = compositor.CreateScalarKeyFrameAnimation();
                            fadeMeta.Duration = TimeSpan.FromMilliseconds(180);
                            fadeMeta.InsertKeyFrame(0.0f, metaFrom);
                            fadeMeta.InsertKeyFrame(1.0f, 0.35f, ease);
                            metaVisual.StartAnimation("Opacity", fadeMeta);
                        }
                    }
                },
                OnCompleted = () =>
                {
                    var cardVis = ElementCompositionPreview.GetElementVisual(CardBorder);
                    if (cardVis != null)
                    {
                        cardVis.Scale = Vector3.One;
                        cardVis.CenterPoint = Vector3.Zero;
                        cardVis.Opacity = 1.0f;
                    }
                    ApplyCompactModalState(compactLeft, compactTop, compactW, compactH, fadeInMetadata: true);
                }
            });
        }
        catch
        {
            ApplyCompactModalState(compactLeft, compactTop, compactW, compactH, fadeInMetadata: false);
        }
    }

    private void PopulateEpisodesList(MediaItem series)
    {
        try
        {
            var targetSeries = series;
            if ((targetSeries?.Episodes == null || targetSeries.Episodes.Count == 0) && _effectiveParentSeries?.Episodes?.Count > 0)
            {
                targetSeries = _effectiveParentSeries;
            }
            if ((targetSeries?.Episodes == null || targetSeries.Episodes.Count == 0) && _activeItem != null)
            {
                if (!string.IsNullOrEmpty(_activeItem.SeriesTitle))
                {
                    targetSeries = AppServices.VideoViewModel?.FilteredVideos?.FirstOrDefault(s =>
                        s.IsSeries && string.Equals(s.Title, _activeItem.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                }
                if (targetSeries == null)
                {
                    var allConsolidated = TvShowHelper.ConsolidateVideoLibrary(MediaLibraryService.VideoTracks);
                    targetSeries = allConsolidated.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                        e.Equals(_activeItem) ||
                        (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, _activeItem.Id, StringComparison.Ordinal)) ||
                        (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, _activeItem.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);

                    if (targetSeries == null)
                    {
                        var tvInfo = TvShowHelper.ExtractTvEpisodeInfo(_activeItem);
                        if (tvInfo != null)
                        {
                            targetSeries = allConsolidated.FirstOrDefault(s => s.IsSeries && string.Equals(s.Title, tvInfo.SeriesTitle, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                }
            }

            if (EpisodesListPanel == null || targetSeries?.Episodes == null || targetSeries.Episodes.Count == 0)
            {
                if (EpisodesSectionBorder != null) EpisodesSectionBorder.Visibility = Visibility.Collapsed;
                return;
            }

            if (EpisodesSectionBorder != null)
            {
                EpisodesSectionBorder.Visibility = Visibility.Visible;
                EpisodesSectionBorder.Opacity = 1.0;
                var epVisual = ElementCompositionPreview.GetElementVisual(EpisodesSectionBorder);
                if (epVisual != null)
                {
                    epVisual.Opacity = 1.0f;
                }
            }

            ClearEpisodesList();
            _episodesThumbnailCts = new CancellationTokenSource();
            var epCt = _episodesThumbnailCts.Token;

            int totalSeasons = targetSeries.Episodes.Select(e => e.SeasonNumber).Distinct().Count();
            if (EpisodesCountSubtitle != null)
            {
                EpisodesCountSubtitle.Text = totalSeasons > 1
                    ? $"{totalSeasons} Seasons • {targetSeries.Episodes.Count} Episodes"
                    : (targetSeries.Episodes.Count == 1 ? "1 Episode" : $"{targetSeries.Episodes.Count} Episodes");
            }

            for (int i = 0; i < targetSeries.Episodes.Count; i++)
            {
                var ep = targetSeries.Episodes[i];
                var card = CreateEpisodeCard(ep, i + 1, epCt);
                EpisodesListPanel.Children.Add(card);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ClearEpisodesList()
    {
        try { _episodesThumbnailCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _episodesThumbnailCts = null;
        try { _episodeHoverDebounceTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _pendingHoverEpisode = null;

        if (EpisodesListPanel != null)
        {
            foreach (var child in EpisodesListPanel.Children)
            {
                if (child is Button btn && btn.Content is Grid grid)
                {
                    foreach (var gridChild in grid.Children)
                    {
                        if (gridChild is Border b && b.Child is Grid tg)
                        {
                            foreach (var tgChild in tg.Children)
                            {
                                if (tgChild is Image img) img.Source = null;
                            }
                        }
                    }
                }
            }
            EpisodesListPanel.Children.Clear();
        }
    }

    private FrameworkElement CreateEpisodeCard(MediaItem episode, int index, CancellationToken ct)
    {
        try
        {
            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            var defaultBorderBrush = new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(35, 0, 0, 0)
                : Microsoft.UI.ColorHelper.FromArgb(45, 255, 255, 255));
            var defaultBgBrush = new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 36));

            var cardButton = new Button
            {
                Width = 240,
                Height = 180,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = defaultBgBrush,
                BorderBrush = defaultBorderBrush,
                BorderThickness = new Thickness(1),
                Tag = episode,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };

            var contentGrid = new Grid
            {
                IsHitTestVisible = false
            };
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(122) });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Thumbnail container
            var thumbBorder = new Border
            {
                CornerRadius = new CornerRadius(7, 7, 0, 0),
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 18, 18, 22))
            };

            var thumbGrid = new Grid();

            var image = new Image
            {
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            string? thumbUrl = !string.IsNullOrEmpty(episode.EpisodeStillUrl) ? episode.EpisodeStillUrl : episode.PosterUrl;
            if (!string.IsNullOrEmpty(thumbUrl))
            {
                image.Source = ImageBindHelper.SafeImageFromUrl(thumbUrl, 400);
            }
            else if (episode.Artwork != null)
            {
                image.Source = episode.Artwork;
            }
            else if (!string.IsNullOrEmpty(episode.SourcePath))
            {
                _ = LoadEpisodeThumbnailAsync(episode, image, ct);
            }

            thumbGrid.Children.Add(image);

            // Duration pill
            if (episode.Duration > TimeSpan.Zero)
            {
                var durationPill = new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(200, 0, 0, 0)),
                    Padding = new Thickness(5, 2, 5, 2),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 6, 6),
                    Child = new TextBlock
                    {
                        Text = episode.Duration.TotalHours >= 1
                            ? $"{(int)episode.Duration.TotalHours}h {episode.Duration.Minutes}m"
                            : $"{episode.Duration.Minutes}m",
                        FontSize = 10,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                    }
                };
                thumbGrid.Children.Add(durationPill);
            }

            // Single Center Play Button Overlay (Authentic Fluent Design)
            var playOverlay = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(180, 16, 16, 20)),
                BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(130, 255, 255, 255)),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = "\uF5B0", // PlaySolid (filled play triangle)
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 14,
                    Margin = new Thickness(2, 0, 0, 0),
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                }
            };
            thumbGrid.Children.Add(playOverlay);

            // Interactive hover accent glow for card border and center play button + episode preview switching
            cardButton.PointerEntered += (s, e) =>
            {
                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                    ?? new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings.Current.AccentColor));
                cardButton.BorderBrush = accentBrush;
                playOverlay.Background = accentBrush;
                playOverlay.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

                OnEpisodeCardHovered(episode);
            };
            cardButton.PointerExited += (s, e) =>
            {
                cardButton.BorderBrush = defaultBorderBrush;
                playOverlay.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(180, 16, 16, 20));
                playOverlay.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(130, 255, 255, 255));
            };

            thumbBorder.Child = thumbGrid;
            Grid.SetRow(thumbBorder, 0);
            contentGrid.Children.Add(thumbBorder);

            // Title & metadata area (full card width without duplicate button)
            var textGrid = new Grid
            {
                Padding = new Thickness(10, 8, 10, 8)
            };

            var titleStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 2
            };

            string rawTitle = !string.IsNullOrWhiteSpace(episode.EpisodeTitle)
                ? episode.EpisodeTitle.Trim()
                : $"Episode {episode.EpisodeNumber}";

            var match = System.Text.RegularExpressions.Regex.Match(rawTitle, @"^(.*?)(?:\s+(?:E\d+|\d{1,4}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
            {
                rawTitle = match.Groups[1].Value.Trim();
            }

            string displayTitle = $"{episode.EpisodeNumber}. {rawTitle}";

            var titleBlock = new TextBlock
            {
                Text = displayTitle,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Foreground = isLight
                    ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(240, 20, 20, 24))
                    : new SolidColorBrush(Microsoft.UI.Colors.White)
            };

            string subText = $"S{episode.SeasonNumber}:E{episode.EpisodeNumber}";
            if (episode.Duration > TimeSpan.Zero)
            {
                subText += episode.Duration.TotalHours >= 1
                    ? $" • {(int)episode.Duration.TotalHours}h {episode.Duration.Minutes}m"
                    : $" • {episode.Duration.Minutes}m";
            }

            var subBlock = new TextBlock
            {
                Text = subText,
                FontSize = 11,
                Foreground = isLight
                    ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(200, 90, 90, 95))
                    : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(200, 200, 200, 200))
            };

            titleStack.Children.Add(titleBlock);
            titleStack.Children.Add(subBlock);
            textGrid.Children.Add(titleStack);

            Grid.SetRow(textGrid, 1);
            contentGrid.Children.Add(textGrid);

            cardButton.Content = contentGrid;
            cardButton.Click += (s, e) => PlayEpisode(episode);
            return cardButton;
        }
        catch
        {
            return new Grid();
        }
    }

    private void OnEpisodeCardHovered(MediaItem episode)
    {
        if (episode == null || ReferenceEquals(_activePreviewEpisode, episode)) return;

        _pendingHoverEpisode = episode;
        if (_episodeHoverDebounceTimer == null)
        {
            _episodeHoverDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentPolicy.EpisodeHoverDebounceMs) };
            _episodeHoverDebounceTimer.Tick += (s, e) =>
            {
                _episodeHoverDebounceTimer.Stop();
                if (_pendingHoverEpisode != null && _isExpanded)
                {
                    var target = _pendingHoverEpisode;
                    _pendingHoverEpisode = null;
                    SwitchActiveEpisodePreview(target);
                }
            };
        }
        _episodeHoverDebounceTimer.Stop();
        _episodeHoverDebounceTimer.Start();
    }

    private void SwitchActiveEpisodePreview(MediaItem episode)
    {
        if (episode == null) return;
        _activePreviewEpisode = episode;

        if (DurationText != null && episode.Duration > TimeSpan.Zero)
        {
            DurationText.Text = episode.Duration.TotalHours >= 1
                ? $"{(int)episode.Duration.TotalHours}h {episode.Duration.Minutes}m"
                : $"{episode.Duration.Minutes}m";
        }

        string? thumbUrl = !string.IsNullOrEmpty(episode.EpisodeStillUrl) ? episode.EpisodeStillUrl : episode.PosterUrl;
        if (!string.IsNullOrEmpty(thumbUrl))
        {
            PreviewPosterBrush.ImageSource = ImageBindHelper.SafeImageFromUrl(thumbUrl, 400);
        }
        else if (episode.Artwork != null)
        {
            PreviewPosterBrush.ImageSource = episode.Artwork;
        }

        PreviewPosterBorder.Opacity = 1.0;
        _isPreviewPlaybackFinished = false;
        _ = StartPreviewPlaybackAsync(episode, _loadCts?.Token ?? CancellationToken.None);
    }

    private void PlayEpisode(MediaItem episode)
    {
        if (episode == null) return;
        var activeSeries = (_activeItem?.IsSeries == true && _activeItem.Episodes?.Count > 0) ? _activeItem : (_effectiveParentSeries ?? _activeItem);
        ClosePreview();
        if (episode.IsLumexStream || activeSeries?.IsLumexStream == true)
        {
            _ = PlayLumexFromPreviewAsync(activeSeries ?? episode, episode);
            return;
        }
        if (AppServices.VideoViewModel != null)
        {
            AppServices.VideoViewModel.PlayEpisodeFromSeries(activeSeries, episode);
            if (App.MainWindowInstance?.ContentFrame?.CurrentSourcePageType != typeof(Pages.VideoPage))
            {
                AppServices.Navigation.NavigateTo(PageKeys.Videos);
            }
        }
    }

    private static Task LoadEpisodeThumbnailAsync(MediaItem episode, Image targetImage, CancellationToken ct) =>
        PreviewPlaybackCoordinator.LoadEpisodeThumbnailAsync(episode, targetImage, ct);

    private void OnEpisodesScrollViewerPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (EpisodesScrollViewer == null) return;
        ResetAllEpisodeHoverStates();
        var delta = e.GetCurrentPoint(EpisodesScrollViewer).Properties.MouseWheelDelta;
        EpisodesScrollViewer.ChangeView(EpisodesScrollViewer.HorizontalOffset - delta, null, null);
        UpdateEpisodeScrollButtons();
        e.Handled = true;
    }

    private void OnEpisodesScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        ResetAllEpisodeHoverStates();
        UpdateEpisodeScrollButtons();
    }

    private void ResetAllEpisodeHoverStates()
    {
        if (EpisodesListPanel == null) return;
        var defaultBorder = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush")
            ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));

        foreach (var child in EpisodesListPanel.Children)
        {
            if (child is Button cardBtn)
            {
                cardBtn.BorderBrush = defaultBorder;
                if (cardBtn.Content is Grid contentGrid && contentGrid.Children.Count > 0 && contentGrid.Children[0] is Border thumbBorder && thumbBorder.Child is Grid thumbGrid)
                {
                    foreach (var elem in thumbGrid.Children)
                    {
                        if (elem is Border playOverlay && playOverlay.Width == 40)
                        {
                            playOverlay.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(180, 16, 16, 20));
                            playOverlay.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(130, 255, 255, 255));
                        }
                    }
                }
            }
        }
    }

    private void UpdateEpisodeScrollButtons()
    {
        if (EpisodesScrollViewer == null) return;
        double offset = EpisodesScrollViewer.HorizontalOffset;
        double max = EpisodesScrollViewer.ScrollableWidth;

        if (ScrollEpisodesLeftButton != null)
        {
            ScrollEpisodesLeftButton.Visibility = offset > 10.0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScrollEpisodesRightButton != null)
        {
            ScrollEpisodesRightButton.Visibility = (max > 0 && offset < max - 10.0) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnScrollEpisodesLeftClicked(object sender, RoutedEventArgs e)
    {
        if (EpisodesScrollViewer == null) return;
        double target = Math.Max(0, EpisodesScrollViewer.HorizontalOffset - 254.0);
        EpisodesScrollViewer.ChangeView(target, null, null);
        UpdateEpisodeScrollButtons();
    }

    private void OnScrollEpisodesRightClicked(object sender, RoutedEventArgs e)
    {
        if (EpisodesScrollViewer == null) return;
        double target = Math.Min(EpisodesScrollViewer.ScrollableWidth, EpisodesScrollViewer.HorizontalOffset + 254.0);
        EpisodesScrollViewer.ChangeView(target, null, null);
        UpdateEpisodeScrollButtons();
    }

    private void OnMuteToggleClicked(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        if (_sharedPlayer != null)
        {
            _sharedPlayer.IsMuted = _isMuted;
            _sharedPlayer.Volume = _isMuted ? 0.0 : 0.45;
        }

        UpdateMuteVisuals();
    }

    private void OnMuteToggleButtonTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void UpdateMuteVisuals()
    {
        if (MuteIcon == null) return;
        bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        MuteIcon.Glyph = _isMuted ? "\uE74F" : "\uE767";

        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (!_isMuted)
        {
            if (MuteToggleButton != null)
            {
                if (useGlassControls)
                {
                    var (activeBg, activeBorder) = GetPreviewActiveAccentGlassColors();
                    MuteToggleButton.Background = activeBg;
                    MuteToggleButton.BorderBrush = activeBorder;
                }
                else
                {
                    var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                        ?? new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault));
                    MuteToggleButton.Background = accentBrush;
                    MuteToggleButton.BorderBrush = ThemeResourceHelper.GetThemeBrush("AccentControlElevationBorderBrush") ?? accentBrush;
                }
            }
            MuteIcon.Foreground = useGlassControls
                ? new SolidColorBrush(Microsoft.UI.Colors.White)
                : (ThemeResourceHelper.GetThemeBrush("TextOnAccentFillColorPrimaryBrush")
                    ?? new SolidColorBrush(Microsoft.UI.Colors.White));
        }
        else
        {
            if (MuteToggleButton != null)
            {
                var (muteBtnBg, muteBtnBorder) = GetPreviewMuteButtonColors(isLight);
                MuteToggleButton.Background = muteBtnBg;
                MuteToggleButton.BorderBrush = muteBtnBorder;
            }
            MuteIcon.Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush")
                ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 77, 77));
        }

        if (MuteToggleButton != null)
        {
            ToolTipService.SetToolTip(MuteToggleButton, _isMuted ? "Unmute" : "Mute");
        }
    }

    private void OnWatchlistClicked(object sender, RoutedEventArgs e)
    {
        var targetSeries = (_activeItem?.IsSeries == true && _activeItem.Episodes?.Count > 0)
            ? _activeItem
            : (_effectiveParentSeries?.Episodes?.Count > 0 ? _effectiveParentSeries : null);

        if (targetSeries != null && targetSeries.Episodes != null && targetSeries.Episodes.Count > 0)
        {
            bool anyInQueue = targetSeries.Episodes.Any(ep => AppServices.Playback.Queue.Any(q => IsQueueMatch(q, ep)));
            if (!anyInQueue)
            {
                foreach (var ep in targetSeries.Episodes)
                {
                    if (!AppServices.Playback.Queue.Any(q => IsQueueMatch(q, ep)))
                    {
                        AppServices.Playback.AddToQueue(ep);
                    }
                }
                UpdateWatchlistVisuals(true);
            }
            else
            {
                var queueList = AppServices.Playback.Queue.ToList();
                for (int i = queueList.Count - 1; i >= 0; i--)
                {
                    var qItem = queueList[i];
                    if (targetSeries.Episodes.Any(ep => IsQueueMatch(ep, qItem)))
                    {
                        AppServices.Playback.RemoveFromQueueAt(i);
                    }
                }
                UpdateWatchlistVisuals(false);
            }
        }
        else if (_activeItem != null)
        {
            bool inQueue = AppServices.Playback.Queue.Any(t => IsQueueMatch(t, _activeItem));
            if (!inQueue)
            {
                AppServices.Playback.AddToQueue(_activeItem);
                UpdateWatchlistVisuals(true);
            }
            else
            {
                var idx = AppServices.Playback.Queue.ToList().FindIndex(t => IsQueueMatch(t, _activeItem));
                if (idx >= 0)
                {
                    AppServices.Playback.RemoveFromQueueAt(idx);
                    UpdateWatchlistVisuals(false);
                }
            }
        }
    }

    private void UpdateWatchlistVisuals(bool inWatchlist)
    {
        if (WatchlistButton == null || WatchlistIcon == null) return;
        bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        var (actionBtnBg, actionBtnBorder) = GetPreviewActionButtonColors(isLight);

        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (inWatchlist)
        {
            if (useGlassControls)
            {
                var (activeBg, activeBorder) = GetPreviewActiveAccentGlassColors();
                WatchlistButton.Background = activeBg;
                WatchlistButton.BorderBrush = activeBorder;
            }
            else
            {
                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                    ?? new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault));
                WatchlistButton.Background = accentBrush;
                WatchlistButton.BorderBrush = ThemeResourceHelper.GetThemeBrush("AccentControlElevationBorderBrush") ?? accentBrush;
            }
            WatchlistIcon.Glyph = "\uE73E"; // CheckMark
            WatchlistIcon.Foreground = useGlassControls
                ? new SolidColorBrush(Microsoft.UI.Colors.White)
                : (ThemeResourceHelper.GetThemeBrush("TextOnAccentFillColorPrimaryBrush")
                    ?? new SolidColorBrush(Microsoft.UI.Colors.White));
            ToolTipService.SetToolTip(WatchlistButton, "In Watchlist (Click to remove)");
        }
        else
        {
            WatchlistButton.Background = actionBtnBg;
            WatchlistButton.BorderBrush = actionBtnBorder;
            WatchlistIcon.Glyph = "\uE710"; // Plus
            WatchlistIcon.Foreground = GetPreviewDefaultIconBrush(isLight, useGlassControls);
            ToolTipService.SetToolTip(WatchlistButton, "Add to Watchlist");
        }
    }

    private void OnFavoriteClicked(object sender, RoutedEventArgs e)
    {
        var targetSeries = (_activeItem?.IsSeries == true && _activeItem.Episodes?.Count > 0)
            ? _activeItem
            : (_effectiveParentSeries?.Episodes?.Count > 0 ? _effectiveParentSeries : null);

        if (targetSeries != null)
        {
            bool newFav = !targetSeries.IsFavorite;
            targetSeries.IsFavorite = newFav;
            MediaLibraryService.SetFavorite(targetSeries, newFav);
            if (targetSeries.Episodes != null)
            {
                foreach (var ep in targetSeries.Episodes)
                {
                    ep.IsFavorite = newFav;
                    MediaLibraryService.SetFavorite(ep, newFav);
                }
            }
            if (_activeItem != null && !ReferenceEquals(_activeItem, targetSeries))
            {
                _activeItem.IsFavorite = newFav;
                MediaLibraryService.SetFavorite(_activeItem, newFav);
            }
            if (_activeSourceCard?.Item != null)
            {
                _activeSourceCard.Item.IsFavorite = newFav;
            }
            UpdateFavoriteVisuals(newFav);
        }
        else if (_activeItem != null)
        {
            MediaLibraryService.ToggleFavorite(_activeItem);
            if (_activeSourceCard?.Item != null)
            {
                _activeSourceCard.Item.IsFavorite = _activeItem.IsFavorite;
            }
            UpdateFavoriteVisuals(_activeItem.IsFavorite);
        }
    }

    private void UpdateFavoriteVisuals(bool isFavorite)
    {
        if (FavoriteButton == null || FavoriteIcon == null) return;
        bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        var (actionBtnBg, actionBtnBorder) = GetPreviewActionButtonColors(isLight);

        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (isFavorite)
        {
            if (useGlassControls)
            {
                s_glassLikedFill ??= CreateVerticalGradient(
                    Microsoft.UI.ColorHelper.FromArgb(108, 255, 72, 72),
                    Microsoft.UI.ColorHelper.FromArgb(56, 255, 48, 48),
                    Microsoft.UI.ColorHelper.FromArgb(44, 140, 20, 20));
                s_glassLikedBorder ??= CreateFresnelRimGradient(
                    Microsoft.UI.ColorHelper.FromArgb(230, 255, 160, 160),
                    Microsoft.UI.ColorHelper.FromArgb(148, 255, 72, 72),
                    Microsoft.UI.ColorHelper.FromArgb(118, 200, 40, 40),
                    Microsoft.UI.ColorHelper.FromArgb(190, 255, 128, 128));
                FavoriteButton.Background = s_glassLikedFill;
                FavoriteButton.BorderBrush = s_glassLikedBorder;
            }
            else
            {
                FavoriteButton.Background = new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(45, 255, 68, 68)
                    : Microsoft.UI.ColorHelper.FromArgb(70, 255, 68, 68));
                FavoriteButton.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(140, 255, 68, 68));
            }
            FavoriteIcon.Glyph = "\uEB52"; // Filled heart
            FavoriteIcon.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 75, 75));
            ToolTipService.SetToolTip(FavoriteButton, "Liked (Click to unlike)");
        }
        else
        {
            FavoriteButton.Background = actionBtnBg;
            FavoriteButton.BorderBrush = actionBtnBorder;
            FavoriteIcon.Glyph = "\uEB51"; // Outline heart
            FavoriteIcon.Foreground = GetPreviewDefaultIconBrush(isLight, useGlassControls);
            ToolTipService.SetToolTip(FavoriteButton, "Like");
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _activeSourceCard?.SuppressDwellUntilExit();
        DismissPreviewAnimated();
    }

    private void OnPreviewSelectClicked(object sender, RoutedEventArgs e)
    {
        if (_activeItem == null) return;
        var targetSeries = (_activeItem.IsSeries && _activeItem.Episodes?.Count > 0)
            ? _activeItem
            : (_effectiveParentSeries?.Episodes?.Count > 0 ? _effectiveParentSeries : null);

        bool newSelected = targetSeries != null ? !targetSeries.IsSelected : !_activeItem.IsSelected;

        if (targetSeries != null)
        {
            targetSeries.IsSelected = newSelected;
            if (targetSeries.Episodes != null)
            {
                foreach (var ep in targetSeries.Episodes)
                {
                    ep.IsSelected = newSelected;
                }
            }
        }
        _activeItem.IsSelected = newSelected;

        if (_activeSourceCard != null)
        {
            _activeSourceCard.IsSelected = newSelected;
        }

        UpdateSelectionVisuals(newSelected);
        NotifySelectionRibbons();
    }

    private void OnSourceCardSelectionChanged(object? sender, EventArgs e)
    {
        if (_activeSourceCard != null)
        {
            UpdateSelectionVisuals(_activeSourceCard.IsSelected);
        }
    }

    private void NotifySelectionRibbons()
    {
        try
        {
            var frame = App.MainWindowInstance?.ContentFrame;
            if (frame?.Content is Pages.VideoPage vp)
            {
                vp.DispatcherQueue.TryEnqueue(() =>
                {
                    vp.NotifySelectionChanged();
                });
            }
            else if (frame?.Content is Pages.HomePage hp)
            {
                hp.DispatcherQueue.TryEnqueue(() =>
                {
                    hp.NotifySelectionChanged();
                });
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UpdateSelectionVisuals(bool isSelected)
    {
        if (PreviewSelectButton == null || PreviewSelectIcon == null) return;
        bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        var (actionBtnBg, actionBtnBorder) = GetPreviewActionButtonColors(isLight);

        bool useGlassControls = AppServices.Settings?.Current?.BackdropType == Models.AppThemeBackdrop.Lumen;
        if (isSelected)
        {
            if (useGlassControls)
            {
                var (activeBg, activeBorder) = GetPreviewActiveAccentGlassColors();
                PreviewSelectButton.Background = activeBg;
                PreviewSelectButton.BorderBrush = activeBorder;
            }
            else
            {
                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                    ?? new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault));
                PreviewSelectButton.Background = accentBrush;
                PreviewSelectButton.BorderBrush = ThemeResourceHelper.GetThemeBrush("AccentControlElevationBorderBrush") ?? accentBrush;
            }
            PreviewSelectIcon.Glyph = "\uE73E"; // Fluent CheckMark glyph
            PreviewSelectIcon.Foreground = useGlassControls
                ? new SolidColorBrush(Microsoft.UI.Colors.White)
                : (ThemeResourceHelper.GetThemeBrush("TextOnAccentFillColorPrimaryBrush")
                    ?? new SolidColorBrush(Microsoft.UI.Colors.White));
            ToolTipService.SetToolTip(PreviewSelectButton, "Selected (Click to deselect)");
        }
        else
        {
            PreviewSelectButton.Background = actionBtnBg;
            PreviewSelectButton.BorderBrush = actionBtnBorder;
            PreviewSelectIcon.Glyph = "\uE762"; // Fluent MultiSelect checklist glyph
            PreviewSelectIcon.Foreground = GetPreviewDefaultIconBrush(isLight, useGlassControls);
            ToolTipService.SetToolTip(PreviewSelectButton, "Select");
        }
    }

    private void OnMoreOptionsClicked(object sender, RoutedEventArgs e)
    {
        var itemForFlyout = (_isExpanded && _effectiveParentSeries != null) ? _effectiveParentSeries : _activeItem;
        if (itemForFlyout == null) return;
        var target = sender as FrameworkElement ?? CardBorder;
        _isFlyoutOpen = true;
        var flyout = MediaFlyoutHelper.CreateMediaFlyout(itemForFlyout, target, () =>
        {
            if (_activeSourceCard != null && _activeItem != null)
            {
                _activeSourceCard.IsSelected = _activeItem.IsSelected;
            }
            UpdateSelectionVisuals(itemForFlyout?.IsSelected == true);
            UpdateFavoriteVisuals(itemForFlyout?.IsFavorite == true);
            NotifySelectionRibbons();
        });
        EventHandler<object>? onClosed = null;
        onClosed = (s, args) =>
        {
            try { flyout.Closed -= onClosed; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _isFlyoutOpen = false;
        };
        flyout.Closed += onClosed;
        flyout.ShowAt(target);
    }

    private void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        var itemForFlyout = (_isExpanded && _effectiveParentSeries != null) ? _effectiveParentSeries : _activeItem;
        if (itemForFlyout == null) return;
        _isFlyoutOpen = true;
        var flyout = MediaFlyoutHelper.CreateMediaFlyout(itemForFlyout, this, () =>
        {
            if (_activeSourceCard != null && _activeItem != null)
            {
                _activeSourceCard.IsSelected = _activeItem.IsSelected;
            }
            UpdateSelectionVisuals(itemForFlyout?.IsSelected == true);
            UpdateFavoriteVisuals(itemForFlyout?.IsFavorite == true);
            NotifySelectionRibbons();
        });
        EventHandler<object>? onRightClosed = null;
        onRightClosed = (s, args) =>
        {
            try { flyout.Closed -= onRightClosed; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _isFlyoutOpen = false;
        };
        flyout.Closed += onRightClosed;
        flyout.ShowAt(this, e.GetPosition(this));
    }


    private void UpdateResolutionBadge(uint width, uint height)
    {
        if (QualityPillBorder == null || QualityPillText == null) return;
        if (width == 0 || height == 0) return;

        bool is4K = width >= 3200 || height >= 1800;
        bool isHd = !is4K && (width >= 1200 || height >= 700);

        if (is4K)
        {
            QualityPillBorder.Visibility = Visibility.Visible;
            QualityPillText.Text = "4K";
        }
        else if (isHd)
        {
            QualityPillBorder.Visibility = Visibility.Visible;
            QualityPillText.Text = "HD";
        }
        else
        {
            QualityPillBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateResolutionBadgeFromString(string? resolution)
    {
        if (QualityPillBorder == null || QualityPillText == null) return;

        if (string.IsNullOrWhiteSpace(resolution) || resolution.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            QualityPillBorder.Visibility = Visibility.Collapsed;
            return;
        }

        // 1. Keyword check for 4K / UHD
        if (resolution.Contains("4K", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("2160", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("UHD", StringComparison.OrdinalIgnoreCase))
        {
            QualityPillBorder.Visibility = Visibility.Visible;
            QualityPillText.Text = "4K";
            return;
        }

        // 2. Numerical WxH parsing (e.g. 1920x800, 3840x1600, 1280x720, 1920x1080p)
        var parts = resolution.Split(new[] { 'x', 'X', '×', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            var p0 = parts[0].TrimEnd('p', 'P', 'i', 'I');
            var p1 = parts[1].TrimEnd('p', 'P', 'i', 'I');
            if (uint.TryParse(p0, out uint w) && uint.TryParse(p1, out uint h))
            {
                UpdateResolutionBadge(w, h);
                return;
            }
        }

        // 3. Keyword check for HD standards
        if (resolution.Contains("1080", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("720", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("1440", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("FHD", StringComparison.OrdinalIgnoreCase) ||
            resolution.Contains("QHD", StringComparison.OrdinalIgnoreCase))
        {
            QualityPillBorder.Visibility = Visibility.Visible;
            QualityPillText.Text = "HD";
            return;
        }

        QualityPillBorder.Visibility = Visibility.Collapsed;
    }

    private static bool IsQueueMatch(MediaItem a, MediaItem b) =>
        ReferenceEquals(a, b) ||
        a.Equals(b) ||
        (!string.IsNullOrEmpty(a.Id) && !string.IsNullOrEmpty(b.Id) && string.Equals(a.Id, b.Id, StringComparison.Ordinal)) ||
        (!string.IsNullOrEmpty(a.SourcePath) && !string.IsNullOrEmpty(b.SourcePath) && string.Equals(a.SourcePath, b.SourcePath, StringComparison.OrdinalIgnoreCase));

    private static string GetVideoContentType(string path) =>
        PreviewPlaybackCoordinator.GetVideoContentType(path);
}

internal static class HoverPreviewGeometryHelper
{
    internal static (double Width, double Height, double MediaHeight, double TopOffset) ComputeCompactPreviewDimensions(
        bool isHorizontal,
        double availableWidth,
        double availableHeight)
    {
        double width = Math.Min(320.0, Math.Max(240.0, availableWidth - 24.0));
        double maxHeight = isHorizontal ? 272.0 : 296.0;
        double height = Math.Min(maxHeight, Math.Max(220.0, availableHeight - 90.0));
        double mediaHeight = isHorizontal ? 166.0 : 180.0;
        double topOffset = isHorizontal ? -12.0 : -18.0;
        return (width, height, mediaHeight, topOffset);
    }

    internal static (float MinScaleFloor, float StartOpacity, int OpacityDurationMs) ComputeEntranceMorphParams(
        bool isHorizontalSource,
        bool isCardSwitch,
        float recoverOpacity)
    {
        float minScaleFloor = isHorizontalSource ? 0.82f : 0.64f;
        float startOpacity = isCardSwitch ? MathF.Max(recoverOpacity, 0.78f) : recoverOpacity;
        int opacityDurationMs = isCardSwitch ? 95 : 140;
        return (minScaleFloor, startOpacity, opacityDurationMs);
    }

    internal static int SelectNextGhostSlotIndex(bool primaryActive, bool secondaryActive, ref int roundRobinCursor)
    {
        if (!primaryActive) return 0;
        if (!secondaryActive) return 1;
        int chosen = roundRobinCursor & 1;
        roundRobinCursor = (chosen + 1) & 1;
        return chosen;
    }
}
