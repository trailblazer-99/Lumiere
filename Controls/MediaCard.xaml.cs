using System;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LumiereMediaPlayer.Controls;

public sealed partial class MediaCard : UserControl
{
    public static readonly DependencyProperty CardWidthProperty =
        DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(MediaCard), new PropertyMetadata(168.0));

    public static readonly DependencyProperty CardHeightProperty =
        DependencyProperty.Register(nameof(CardHeight), typeof(double), typeof(MediaCard), new PropertyMetadata(168.0));

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(MediaCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(MediaCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty AccentColorProperty =
        DependencyProperty.Register(nameof(AccentColor), typeof(string), typeof(MediaCard),
            new PropertyMetadata(null, OnAccentColorChanged));

    public static readonly DependencyProperty ArtworkProperty =
        DependencyProperty.Register(nameof(Artwork), typeof(ImageSource), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).UpdateDisplayImage()));

    public static readonly DependencyProperty PosterUrlProperty =
        DependencyProperty.Register(nameof(PosterUrl), typeof(string), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).UpdateDisplayImage()));

    public static readonly DependencyProperty BackdropUrlProperty =
        DependencyProperty.Register(nameof(BackdropUrl), typeof(string), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).UpdateDisplayImage()));

    public static readonly DependencyProperty LogoUrlProperty =
        DependencyProperty.Register(nameof(LogoUrl), typeof(string), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).UpdateLogoVisuals()));

    public static readonly DependencyProperty CardOrientationProperty =
        DependencyProperty.Register(nameof(CardOrientation), typeof(CardOrientation), typeof(MediaCard),
            new PropertyMetadata(CardOrientation.Vertical, (d, e) => ((MediaCard)d).OnCardOrientationPropertyChanged((CardOrientation)e.NewValue)));

    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(MediaCard),
            new PropertyMetadata(false, (d, e) => ((MediaCard)d).OnIsSelectedChanged((bool)e.NewValue)));

    public static readonly DependencyProperty ItemProperty =
        DependencyProperty.Register(nameof(Item), typeof(MediaItem), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).OnItemChanged(e.NewValue as MediaItem)));

    public static readonly DependencyProperty LocationRepProperty =
        DependencyProperty.Register(nameof(LocationRep), typeof(string), typeof(MediaCard),
            new PropertyMetadata(null, (d, e) => ((MediaCard)d).RefreshLocationBindings()));

    public event EventHandler? SelectionChanged;
    public bool UseCustomContextMenu { get; set; }
    private bool _suppressSelectionChanged;

    private void RefreshLocationBindings()
    {
        try { this.Bindings?.Update(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public MediaItem? Item
    {
        get => (MediaItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public string? LocationRep
    {
        get => (string?)GetValue(LocationRepProperty);
        set => SetValue(LocationRepProperty, value);
    }

    public CardOrientation CardOrientation
    {
        get => (CardOrientation)GetValue(CardOrientationProperty);
        set => SetValue(CardOrientationProperty, value);
    }

    public string? BackdropUrl
    {
        get => (string?)GetValue(BackdropUrlProperty);
        set => SetValue(BackdropUrlProperty, value);
    }

    public string? LogoUrl
    {
        get => (string?)GetValue(LogoUrlProperty);
        set => SetValue(LogoUrlProperty, value);
    }

    public string? EffectiveLogoUrl => !string.IsNullOrWhiteSpace(LogoUrl) ? LogoUrl : Item?.LogoUrl;

    public void ApplyOrientation(CardOrientation orientation)
    {
        CardOrientation = orientation;
        if (orientation == CardOrientation.Horizontal)
        {
            CardWidth = 280.0;
            CardHeight = 158.0;
        }
        else
        {
            CardWidth = 150.0;
            CardHeight = 225.0;
        }
        UpdateDisplayImage();
        UpdateLogoVisuals();
        try { this.Bindings?.Update(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnCardOrientationPropertyChanged(CardOrientation newOrientation)
    {
        if (newOrientation == CardOrientation.Horizontal)
        {
            if (CardWidth == 150.0 || CardWidth == 260.0) CardWidth = 280.0;
            if (CardHeight == 225.0 || CardHeight == 146.0) CardHeight = 158.0;
        }
        else
        {
            if (CardWidth == 280.0 || CardWidth == 260.0) CardWidth = 150.0;
            if (CardHeight == 158.0 || CardHeight == 146.0) CardHeight = 225.0;
        }
        UpdateDisplayImage();
        UpdateLogoVisuals();
        try { this.Bindings?.Update(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public Visibility LocationRepVisibility => VisibilityHelper.FromBoolean(!string.IsNullOrWhiteSpace(LocationRep) || (Item?.HasLocationRep == true));
    public Visibility LumexBadgeVisibility => VisibilityHelper.FromBoolean(
        (Item ?? (DataContext as MediaItem)) is { IsLumexStream: true } m &&
        !string.Equals(m.Album, "Lumex Local Share", StringComparison.Ordinal));
    public string EffectiveLocationRep => !string.IsNullOrWhiteSpace(LocationRep) ? LocationRep : (Item?.LocationRep ?? string.Empty);
    public string EffectiveToolTip => Item?.SourcePath ?? EffectiveLocationRep;

    private void UpdateLumexBadgeVisuals()
    {
        if (LumexBadgeBorder != null)
        {
            LumexBadgeBorder.Visibility = LumexBadgeVisibility;
        }
    }

    private MediaItem? _subscribedItem;

    private void OnItemChanged(MediaItem? newItem)
    {
        if (_subscribedItem != null)
        {
            _subscribedItem.PropertyChanged -= OnSubscribedItemPropertyChanged;
            _subscribedItem = null;
        }

        if (newItem != null)
        {
            _subscribedItem = newItem;
            _subscribedItem.PropertyChanged += OnSubscribedItemPropertyChanged;
            _suppressSelectionChanged = true;
            try
            {
                IsSelected = newItem.IsSelected;
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
            LocationRep = newItem.LocationRep;
        }
        else
        {
            _suppressSelectionChanged = true;
            try
            {
                IsSelected = false;
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
            LocationRep = null;
        }
        RefreshLocationBindings();
        UpdateLumexBadgeVisuals();
        UpdateLogoVisuals();
        UpdateDisplayImage();
    }

    private void OnSubscribedItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MediaItem.IsSelected) && sender is MediaItem mi)
        {
            if (DispatcherQueue?.HasThreadAccess == true)
            {
                if (IsSelected != mi.IsSelected)
                {
                    IsSelected = mi.IsSelected;
                }
            }
            else
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (IsSelected != mi.IsSelected)
                    {
                        IsSelected = mi.IsSelected;
                    }
                });
            }
        }
        else if (e.PropertyName == nameof(MediaItem.BackdropUrl) ||
                 e.PropertyName == nameof(MediaItem.PosterUrl) ||
                 e.PropertyName == nameof(MediaItem.Artwork))
        {
            if (DispatcherQueue?.HasThreadAccess == true)
            {
                UpdateDisplayImage();
            }
            else
            {
                DispatcherQueue?.TryEnqueue(UpdateDisplayImage);
            }
        }
        else if (e.PropertyName == nameof(MediaItem.Album) ||
                 e.PropertyName == nameof(MediaItem.LumexVirtualMediaId) ||
                 e.PropertyName == nameof(MediaItem.Id))
        {
            if (DispatcherQueue?.HasThreadAccess == true)
            {
                UpdateLumexBadgeVisuals();
            }
            else
            {
                DispatcherQueue?.TryEnqueue(UpdateLumexBadgeVisuals);
            }
        }
        else if (e.PropertyName == nameof(MediaItem.LogoUrl))
        {
            if (DispatcherQueue?.HasThreadAccess == true)
            {
                UpdateLogoVisuals();
            }
            else
            {
                DispatcherQueue?.TryEnqueue(UpdateLogoVisuals);
            }
        }
    }

    private void OnIsSelectedChanged(bool isSelected)
    {
        if (SelectionBorder != null)
        {
            SelectionBorder.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
        }
        if (Item != null && Item.IsSelected != isSelected)
        {
            Item.IsSelected = isSelected;
        }
        else if (DataContext is MediaItem ctxItem && ctxItem.IsSelected != isSelected)
        {
            ctxItem.IsSelected = isSelected;
        }

        if (!_suppressSelectionChanged)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private MediaItem? GetAssociatedMediaItem()
    {
        if (Item != null) return Item;
        if (DataContext is MediaItem ctx) return ctx;
        return null;
    }

    private void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (UseCustomContextMenu || ContextFlyout != null)
        {
            return;
        }

        e.Handled = true;
        var mediaItem = GetAssociatedMediaItem();
        if (mediaItem == null)
        {
            mediaItem = new MediaItem
            {
                Title = this.Title,
                Artist = this.Subtitle,
                PosterUrl = this.PosterUrl,
                AccentColor = this.AccentColor
            };
        }

        var flyout = MediaFlyoutHelper.CreateMediaFlyout(mediaItem, this, () =>
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        });
        flyout.ShowAt(this, e.GetPosition(this));
    }

    public ImageSource? DisplayImage
    {
        get
        {
            if (CardOrientation == CardOrientation.Horizontal)
            {
                if (!string.IsNullOrWhiteSpace(BackdropUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(BackdropUrl, 600);
                }
                if (Item != null && !string.IsNullOrWhiteSpace(Item.BackdropUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(Item.BackdropUrl, 600);
                }
                if (Artwork != null) return Artwork;
                if (!string.IsNullOrWhiteSpace(PosterUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(PosterUrl, 600);
                }
                if (Item != null && !string.IsNullOrWhiteSpace(Item.PosterUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(Item.PosterUrl, 600);
                }
                return null;
            }
            else
            {
                if (Artwork != null) return Artwork;
                if (!string.IsNullOrWhiteSpace(PosterUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(PosterUrl, 300);
                }
                if (Item != null && !string.IsNullOrWhiteSpace(Item.PosterUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(Item.PosterUrl, 300);
                }
                if (!string.IsNullOrWhiteSpace(BackdropUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(BackdropUrl, 300);
                }
                if (Item != null && !string.IsNullOrWhiteSpace(Item.BackdropUrl))
                {
                    return ImageBindHelper.SafeImageFromUrl(Item.BackdropUrl, 300);
                }
                return null;
            }
        }
    }

    public void UpdateDisplayImage()
    {
        try
        {
            var src = DisplayImage;
            if (PosterImageElement != null)
            {
                PosterImageElement.Source = src;
            }
            if (CardPlaceholderIcon != null)
            {
                bool isVideo = (Item != null && Item.Kind == MediaKind.Video) ||
                               (DataContext is MediaItem ctxItem && ctxItem.Kind == MediaKind.Video);
                CardPlaceholderIcon.Glyph = isVideo ? "\uE714" : "\uE8D6";
                CardPlaceholderIcon.Visibility = (src == null) ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void UpdateLogoVisuals()
    {
        try
        {
            if (LogoImageElement == null || LogoGradientScrim == null) return;

            var effLogo = EffectiveLogoUrl;
            if (CardOrientation == CardOrientation.Horizontal)
            {
                LogoGradientScrim.Visibility = Visibility.Visible;
                if (!string.IsNullOrWhiteSpace(effLogo))
                {
                    LogoImageElement.Source = ImageBindHelper.SafeImageFromUrl(effLogo, 500);
                    LogoImageElement.Visibility = Visibility.Visible;
                    if (InCardTypographyContainer != null) InCardTypographyContainer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    LogoImageElement.Visibility = Visibility.Collapsed;
                    LogoImageElement.Source = null;
                    if (InCardTypographyContainer != null) InCardTypographyContainer.Visibility = Visibility.Visible;
                }
            }
            else
            {
                LogoGradientScrim.Visibility = Visibility.Collapsed;
                LogoImageElement.Visibility = Visibility.Collapsed;
                LogoImageElement.Source = null;
                if (InCardTypographyContainer != null) InCardTypographyContainer.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public FrameworkElement TitleContainerElement => TitleContainer;

    internal void SetHoveredTitleHidden(bool hidden)
    {
        double targetOpacity = hidden ? 0.0 : 1.0;
        if (TitleContainer != null)
        {
            TitleContainer.Opacity = targetOpacity;
        }
        if (LogoGradientScrim != null)
        {
            LogoGradientScrim.Opacity = targetOpacity;
        }
        if (LogoImageElement != null)
        {
            LogoImageElement.Opacity = targetOpacity;
        }
        if (InCardTypographyContainer != null)
        {
            InCardTypographyContainer.Opacity = targetOpacity;
        }
    }

    internal bool CanAcceptHoverPreviewHandoff()
    {
        if (IsScrollActive || !IsLoaded) return false;
        if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return false;
        if (!AppServices.Settings.Current.EnableHoverVideoPreview) return false;
        var mediaItem = GetAssociatedMediaItem();
        return mediaItem?.IsVideo == true;
    }

    internal bool IsPointOverThumbnail(Windows.Foundation.Point pointInCard)
    {
        double cardH = CardHeight > 0 ? CardHeight : 168;
        double cardW = ActualWidth > 0 ? ActualWidth : CardWidth;
        return pointInCard.X >= -2 && pointInCard.X <= cardW + 2 && pointInCard.Y >= -2 && pointInCard.Y < cardH;
    }

    internal void ActivatePreviewHandoff(VideoHoverPreviewHost previewControl)
    {
        if (previewControl == null || previewControl.IsExpanded) return;
        if (!CanAcceptHoverPreviewHandoff()) return;
        var mediaItem = GetAssociatedMediaItem();
        if (mediaItem == null) return;

        _previewDwellTimer?.Stop();
        _isDwellSuppressedUntilExit = false;
        _isHovered = true;

        AnimateScale(1.03);
        AnimateHoverLift(-3.5f);
        AnimateShadow(0.55, 12f, 24f);

        previewControl.ShowPreview(this, mediaItem);
    }

    internal void ResetHoverVisuals()
    {
        _isHovered = false;
        _isDwellSuppressedUntilExit = false;
        _previewDwellTimer?.Stop();
        AnimateScale(1.0);
        AnimateHoverLift(0.0f);
        AnimateShadow(0.0, 4f, 16f);
    }

    public static DateTime LastScrollActivityTime => ScrollDebounceHelper.LastScrollActivityTime;

    public static bool IsScrollActive => ScrollDebounceHelper.IsScrollActive;

    public static void NotifyScrollActivity() => ScrollDebounceHelper.NotifyScrollActivity();

    private DropShadow? _dropShadow;
    private SpriteVisual? _shadowVisual;
    private ExpressionAnimation? _bindSizeAnimation;
    private CompositionGeometricClip? _imageClip;

    public MediaCard()
    {
        InitializeComponent();
        if (PosterImageElement != null)
        {
            PosterImageElement.ImageOpened += (s, e) =>
            {
                if (CardPlaceholderIcon != null) CardPlaceholderIcon.Visibility = Visibility.Collapsed;
            };
            PosterImageElement.ImageFailed += (s, e) =>
            {
                if (CardPlaceholderIcon != null)
                {
                    bool isVideo = (Item != null && Item.Kind == MediaKind.Video) ||
                                   (DataContext is MediaItem ctxItem && ctxItem.Kind == MediaKind.Video);
                    CardPlaceholderIcon.Glyph = isVideo ? "\uE714" : "\uE8D6";
                    CardPlaceholderIcon.Visibility = Visibility.Visible;
                }
            };
        }
        this.PointerWheelChanged += (s, e) => NotifyScrollActivity();
        this.DataContextChanged += (s, e) =>
        {
            if (Item == null && e.NewValue is MediaItem dcItem)
            {
                OnItemChanged(dcItem);
            }
        };
        this.Loaded += (s, e) =>
        {
            ScrollDebounceHelper.ScrollActivityOccurred -= OnGlobalScrollActivity;
            ScrollDebounceHelper.ScrollActivityOccurred += OnGlobalScrollActivity;
            InitializeShadow();
            EnsureCardImageClip();
            UpdateDisplayImage();
            UpdateLumexBadgeVisuals();
            UpdateLogoVisuals();
            ApplyAccent(AccentColor);

            var effectiveItem = Item ?? (DataContext as MediaItem);
            if (effectiveItem != null)
            {
                if (_subscribedItem != effectiveItem)
                {
                    OnItemChanged(effectiveItem);
                }
                else
                {
                    IsSelected = effectiveItem.IsSelected;
                }
            }
        };
        this.SizeChanged += (s, e) => EnsureCardImageClip();
        this.Unloaded += (s, e) =>
        {
            ScrollDebounceHelper.ScrollActivityOccurred -= OnGlobalScrollActivity;
            CleanupShadow();
            if (_imageClip != null)
            {
                if (PosterImageElement != null)
                {
                    try
                    {
                        var visual = ElementCompositionPreview.GetElementVisual(PosterImageElement);
                        if (visual != null) visual.Clip = null;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                try { _imageClip.Geometry?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try { _imageClip.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _imageClip = null;
            }
            if (PosterImageElement != null)
            {
                PosterImageElement.Source = null;
            }
            if (_subscribedItem != null)
            {
                _subscribedItem.PropertyChanged -= OnSubscribedItemPropertyChanged;
                _subscribedItem = null;
            }
            _previewDwellTimer?.Stop();
            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl != null && ReferenceEquals(previewControl.ActiveSourceCard, this) && !previewControl.IsExpanded)
            {
                previewControl.ClosePreview();
            }
        };
    }

    private void EnsureCardImageClip()
    {
        try
        {
            if (PosterImageElement == null) return;
            var visual = ElementCompositionPreview.GetElementVisual(PosterImageElement);
            if (visual == null) return;
            var compositor = visual.Compositor;
            if (compositor == null) return;

            float w = (float)(ActualWidth > 0 ? ActualWidth : CardWidth);
            float h = (float)(CardHeight > 0 ? CardHeight : 168);
            if (w <= 0 || h <= 0) return;

            if (_imageClip != null && _imageClip.Geometry is Microsoft.UI.Composition.CompositionRoundedRectangleGeometry existingGeom)
            {
                existingGeom.Size = new System.Numerics.Vector2(w, h);
                return;
            }

            var clip = compositor.CreateGeometricClip();
            var geom = compositor.CreateRoundedRectangleGeometry();
            geom.Size = new System.Numerics.Vector2(w, h);
            geom.CornerRadius = new System.Numerics.Vector2(8f, 8f);
            clip.Geometry = geom;
            visual.Clip = clip;
            _imageClip = clip;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void DisposeCompositionObject<T>(ref T? obj) where T : class, IDisposable
    {
        if (obj != null)
        {
            try { obj.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            obj = null;
        }
    }

    private void CleanupShadow()
    {
        try
        {
            if (ShadowHost != null)
            {
                ElementCompositionPreview.SetElementChildVisual(ShadowHost, null);
            }
            DisposeCompositionObject(ref _bindSizeAnimation);
            DisposeCompositionObject(ref _dropShadow);
            DisposeCompositionObject(ref _shadowVisual);
            DisposeCompositionObject(ref _springAnimation);
            DisposeCompositionObject(ref _liftSpringAnimation);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void InitializeShadow()
    {
        if (_dropShadow != null) return;
        try
        {
            if (ShadowHost == null || AlbumArtBackground == null) return;
            var hostVisual = ElementCompositionPreview.GetElementVisual(ShadowHost);
            var artVisual = ElementCompositionPreview.GetElementVisual(AlbumArtBackground);
            var compositor = hostVisual?.Compositor;
            if (compositor == null || artVisual == null) return;

            _shadowVisual = compositor.CreateSpriteVisual();
            _dropShadow = compositor.CreateDropShadow();
            _dropShadow.BlurRadius = 16f;
            _dropShadow.Color = Windows.UI.Color.FromArgb(255, 0, 0, 0);
            _dropShadow.Opacity = 0.0f; // Hidden initially
            _dropShadow.Offset = new System.Numerics.Vector3(0, 4, 0);

            _shadowVisual.Shadow = _dropShadow;

            // Keep size synchronized
            _bindSizeAnimation = compositor.CreateExpressionAnimation("artVisual.Size");
            _bindSizeAnimation.SetReferenceParameter("artVisual", artVisual);
            _shadowVisual.StartAnimation("Size", _bindSizeAnimation);

            ElementCompositionPreview.SetElementChildVisual(ShadowHost, _shadowVisual);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void AnimateShadow(double targetOpacity, float targetOffsetZ, float targetBlurRadius = 16f)
    {
        if (_dropShadow == null) return;
        try
        {
            if (!ThemeHelper.IsAnimationEnabled)
            {
                _dropShadow.Opacity = (float)targetOpacity;
                _dropShadow.Offset = new System.Numerics.Vector3(0, targetOffsetZ / 2, targetOffsetZ);
                _dropShadow.BlurRadius = targetBlurRadius;
                return;
            }

            var compositor = _dropShadow.Compositor;
            var easing = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.2f, 0.0f),
                new System.Numerics.Vector2(0.0f, 1.0f));

            var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.InsertKeyFrame(1.0f, (float)targetOpacity, easing);
            opacityAnim.Duration = TimeSpan.FromMilliseconds(200);
            _dropShadow.StartAnimation("Opacity", opacityAnim);

            var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
            offsetAnim.InsertKeyFrame(1.0f, new System.Numerics.Vector3(0, targetOffsetZ / 2, targetOffsetZ), easing);
            offsetAnim.Duration = TimeSpan.FromMilliseconds(200);
            _dropShadow.StartAnimation("Offset", offsetAnim);

            var blurAnim = compositor.CreateScalarKeyFrameAnimation();
            blurAnim.InsertKeyFrame(1.0f, targetBlurRadius, easing);
            blurAnim.Duration = TimeSpan.FromMilliseconds(200);
            _dropShadow.StartAnimation("BlurRadius", blurAnim);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public double CardHeight
    {
        get => (double)GetValue(CardHeightProperty);
        set => SetValue(CardHeightProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string AccentColor
    {
        get => (string)GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public ImageSource Artwork
    {
        get => (ImageSource)GetValue(ArtworkProperty);
        set => SetValue(ArtworkProperty, value);
    }

    public string PosterUrl
    {
        get => (string)GetValue(PosterUrlProperty);
        set => SetValue(PosterUrlProperty, value);
    }

    private static void OnAccentColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MediaCard card)
        {
            card.ApplyAccent(e.NewValue as string);
        }
    }

    private void ApplyAccent(string? hex)
    {
        if (AlbumArtBackground != null)
        {
            try
            {
                var color = !string.IsNullOrWhiteSpace(hex)
                    ? ColorHelper.FromHex(hex)
                    : ThemeHelper.GetAccentColor(AppServices.Settings.Current.AccentColor);
                AlbumArtBackground.Background = new SolidColorBrush(color);
            }
            catch
            {
                try
                {
                    AlbumArtBackground.Background = new SolidColorBrush(ThemeHelper.GetAccentColor(AppServices.Settings.Current.AccentColor));
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
    }

    private bool _isHovered;
    private bool _isDwellSuppressedUntilExit;
    private DispatcherTimer? _previewDwellTimer;

    public void SuppressDwellUntilExit()
    {
        _isDwellSuppressedUntilExit = true;
        _previewDwellTimer?.Stop();
    }

    private void OnGlobalScrollActivity()
    {
        if (DispatcherQueue?.HasThreadAccess == true)
        {
            _previewDwellTimer?.Stop();
        }
        else
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                _previewDwellTimer?.Stop();
            });
        }
    }

    private void OnTitlePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // Suppress preview dwell when pointer enters the title area - preview should only trigger from thumbnail
        _previewDwellTimer?.Stop();
        _isDwellSuppressedUntilExit = true;
    }

    private void OnTitlePointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isDwellSuppressedUntilExit = false;
        if (_isHovered)
        {
            TryStartPreviewDwell();
        }
    }

    private void TryStartPreviewDwell()
    {
        if (IsScrollActive) return;
        var mediaItem = GetAssociatedMediaItem();
        if (_isDwellSuppressedUntilExit || mediaItem?.IsVideo != true || !AppServices.Settings.Current.EnableHoverVideoPreview) return;
        if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;

        var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
        if (previewControl?.IsExpanded == true) return;

        var mainWindow = App.MainWindowInstance;
        bool isFullscreen = mainWindow?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;
        if (!isFullscreen)
        {
            int dwellMs = (previewControl != null && (previewControl.IsPreviewActive || previewControl.IsClosingAnimated)) ? 45 : 260;
            if (_previewDwellTimer == null)
            {
                _previewDwellTimer = new DispatcherTimer();
                _previewDwellTimer.Tick += OnPreviewDwellTimerTick;
            }
            _previewDwellTimer.Interval = TimeSpan.FromMilliseconds(dwellMs);
            _previewDwellTimer.Stop();
            _previewDwellTimer.Start();
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            _isHovered = true;
            _isDwellSuppressedUntilExit = false;

            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true)
            {
                // In expanded TV show modal mode, ignore background card hover
                return;
            }

            // Immediately notify preview control to cancel exit grace timer from any previously hovered card
            previewControl?.CancelExitGraceTimer();

            AnimateScale(1.03);
            AnimateHoverLift(-3.5f);
            AnimateShadow(0.55, 12f, 24f);

            if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;

            if (previewControl != null && ReferenceEquals(previewControl.ActiveSourceCard, this))
            {
                previewControl.OnSourceCardPointerEntered(this);
            }

            // Do not start preview dwell if pointer entered directly within the title container
            var point = e.GetCurrentPoint(this).Position;
            double cardH = CardHeight > 0 ? CardHeight : 168;
            if (point.Y >= cardH)
            {
                _isDwellSuppressedUntilExit = true;
                return;
            }

            TryStartPreviewDwell();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            if (!_isHovered) _isHovered = true;

            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true) return;
            if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;

            var point = e.GetCurrentPoint(this).Position;
            double cardH = CardHeight > 0 ? CardHeight : 168;

            if (point.Y < cardH)
            {
                // Pointer is over the thumbnail
                _isDwellSuppressedUntilExit = false;

                if (previewControl != null && !previewControl.IsClosingAnimated && ReferenceEquals(previewControl.ActiveSourceCard, this))
                {
                    previewControl.OnSourceCardPointerEntered(this);
                    return;
                }

                if (previewControl?.IsPreviewActive == true)
                {
                    previewControl.CancelExitGraceTimer();
                }

                if (_previewDwellTimer?.IsEnabled != true && (previewControl == null || !previewControl.IsPreviewActive || !ReferenceEquals(previewControl.ActiveSourceCard, this)))
                {
                    TryStartPreviewDwell();
                }
            }
            else
            {
                _previewDwellTimer?.Stop();
                _isDwellSuppressedUntilExit = true;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            _isHovered = false;
            _isDwellSuppressedUntilExit = false;
            _previewDwellTimer?.Stop();

            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true)
            {
                return;
            }

            if (previewControl != null)
            {
                if (ReferenceEquals(previewControl.ActiveSourceCard, this))
                {
                    previewControl.OnSourceCardPointerExited(this);
                }
                else if (previewControl.IsPreviewActive)
                {
                    // Pointer left this card before dwell completed; restart exit grace timer for active preview
                    previewControl.StartExitGraceTimer();
                }
            }

            AnimateScale(1.0);
            AnimateHoverLift(0.0f);
            AnimateShadow(0.0, 4f, 16f);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true) return;

            AnimateScale(0.97);
            AnimateHoverLift(1.0f);
            AnimateShadow(0.35, 6f, 12f);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true) return;

            bool isInside = false;
            try
            {
                var pt = e.GetCurrentPoint(this).Position;
                isInside = pt.X >= 0 && pt.X <= ActualWidth && pt.Y >= 0 && pt.Y <= ActualHeight;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (isInside && _isHovered)
            {
                AnimateScale(1.03);
                AnimateHoverLift(-3.5f);
                AnimateShadow(0.55, 12f, 24f);
            }
            else
            {
                AnimateScale(1.0);
                AnimateHoverLift(0.0f);
                AnimateShadow(0.0, 4f, 16f);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            _isHovered = false;
            _isDwellSuppressedUntilExit = false;
            _previewDwellTimer?.Stop();

            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded != true && previewControl != null && ReferenceEquals(previewControl.ActiveSourceCard, this))
            {
                previewControl.OnSourceCardPointerExited(this);
            }

            AnimateScale(1.0);
            AnimateHoverLift(0.0f);
            AnimateShadow(0.0, 4f, 16f);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            _isHovered = false;
            _isDwellSuppressedUntilExit = false;
            _previewDwellTimer?.Stop();

            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded != true && previewControl != null && ReferenceEquals(previewControl.ActiveSourceCard, this))
            {
                previewControl.OnSourceCardPointerExited(this);
            }

            AnimateScale(1.0);
            AnimateHoverLift(0.0f);
            AnimateShadow(0.0, 4f, 16f);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPreviewDwellTimerTick(object? sender, object e)
    {
        try
        {
            _previewDwellTimer?.Stop();
            if (_isDwellSuppressedUntilExit) return;
            if (IsScrollActive)
            {
                // If scroll was active right when timer ticked, retry shortly once scroll settles
                if (_previewDwellTimer != null)
                {
                    _previewDwellTimer.Interval = TimeSpan.FromMilliseconds(120);
                    _previewDwellTimer.Start();
                }
                return;
            }
            if (AppServices.PlaybackViewModel.IsVideoPlayerActive) return;
            var previewControl = App.MainWindowInstance?.VideoHoverPreviewControl;
            if (previewControl?.IsExpanded == true) return;
            var mediaItem = GetAssociatedMediaItem();
            if (_isHovered && mediaItem?.IsVideo == true && AppServices.Settings.Current.EnableHoverVideoPreview)
            {
                previewControl ??= App.MainWindowInstance?.EnsureVideoHoverPreviewControl();
                if (previewControl != null && !previewControl.IsCursorOverCardThumbnail(this))
                {
                    _isHovered = false;
                    return;
                }
                previewControl?.ShowPreview(this, mediaItem);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaCard] OnPreviewDwellTimerTick exception: {ex.Message}");
        }
    }

    private SpringVector3NaturalMotionAnimation? _springAnimation;
    private SpringVector3NaturalMotionAnimation? _liftSpringAnimation;

    private void AnimateScale(double targetScale)
    {
        if (AlbumArtBackground == null) return;
        try
        {
            var artVisual = ElementCompositionPreview.GetElementVisual(AlbumArtBackground);
            var selectionVisual = SelectionBorder != null ? ElementCompositionPreview.GetElementVisual(SelectionBorder) : null;
            if (artVisual == null) return;

            float w = (float)(AlbumArtBackground.ActualWidth > 0 ? AlbumArtBackground.ActualWidth : CardWidth);
            float h = (float)(AlbumArtBackground.ActualHeight > 0 ? AlbumArtBackground.ActualHeight : CardHeight);
            var centerPoint = new System.Numerics.Vector3(w / 2f, h / 2f, 0f);
            artVisual.CenterPoint = centerPoint;
            if (selectionVisual != null)
            {
                selectionVisual.CenterPoint = centerPoint;
            }

            if (!ThemeHelper.IsAnimationEnabled)
            {
                artVisual.Scale = new System.Numerics.Vector3((float)targetScale, (float)targetScale, 1.0f);
                if (selectionVisual != null)
                {
                    selectionVisual.Scale = new System.Numerics.Vector3((float)targetScale, (float)targetScale, 1.0f);
                }
                return;
            }

            var compositor = artVisual.Compositor;
            if (compositor == null) return;

            if (_springAnimation == null)
            {
                _springAnimation = compositor.CreateSpringVector3Animation();
                _springAnimation.Target = "Scale";
                _springAnimation.DampingRatio = 0.68f;
                _springAnimation.Period = TimeSpan.FromMilliseconds(160);
            }

            _springAnimation.FinalValue = new System.Numerics.Vector3((float)targetScale, (float)targetScale, 1.0f);

            artVisual.StartAnimation("Scale", _springAnimation);
            selectionVisual?.StartAnimation("Scale", _springAnimation);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void AnimateHoverLift(float targetLiftY)
    {
        if (AlbumArtBackground == null) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(AlbumArtBackground, true);
            if (SelectionBorder != null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(SelectionBorder, true);
            }

            var artVisual = ElementCompositionPreview.GetElementVisual(AlbumArtBackground);
            var selectionVisual = SelectionBorder != null ? ElementCompositionPreview.GetElementVisual(SelectionBorder) : null;
            if (artVisual == null) return;

            if (!ThemeHelper.IsAnimationEnabled)
            {
                artVisual.Offset = new System.Numerics.Vector3(0, targetLiftY, 0);
                if (selectionVisual != null) selectionVisual.Offset = new System.Numerics.Vector3(0, targetLiftY, 0);
                return;
            }

            var compositor = artVisual.Compositor;
            if (compositor == null) return;

            if (_liftSpringAnimation == null)
            {
                _liftSpringAnimation = compositor.CreateSpringVector3Animation();
                _liftSpringAnimation.Target = "Offset";
                _liftSpringAnimation.DampingRatio = 0.68f;
                _liftSpringAnimation.Period = TimeSpan.FromMilliseconds(160);
            }

            _liftSpringAnimation.FinalValue = new System.Numerics.Vector3(0, targetLiftY, 0);

            artVisual.StartAnimation("Offset", _liftSpringAnimation);
            selectionVisual?.StartAnimation("Offset", _liftSpringAnimation);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
