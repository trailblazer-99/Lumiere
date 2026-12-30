using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Helpers;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation.Collections;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Lightweight subtitle overlay rendered directly on top of the Frame-Server
/// <c>CanvasSwapChainPanel</c> whenever <see cref="MediaPlayer.IsVideoFrameServerEnabled"/> is true
/// (since <c>MediaPlayerElement</c>'s native <c>PlatformPresented</c> captions sit underneath the swapchain).
/// </summary>
internal sealed class FrameServerSubtitleOverlay : IDisposable
{
    private static readonly Regex MarkupStripRegex = new(@"<[^>]+>|\{[^}]*\}", RegexOptions.Compiled);

    private readonly Func<DispatcherQueue?> _getDispatcher;
    private readonly object _lock = new();
    private readonly List<IMediaCue> _activeCueOrder = new();
    private readonly Dictionary<IMediaCue, string> _activeCueText = new();
    private readonly List<TimedMetadataTrack> _hookedTracks = new();

    private MediaPlayer? _player;
    private MediaPlaybackItem? _hookedItem;
    private MediaPlaybackSession? _hookedSession;
    private Grid? _overlayRoot;
    private Border? _regionBox;
    private Border? _captionPill;
    private Grid? _textHostGrid;
    private TextBlock? _captionText;
    private readonly TextBlock[] _effectLayers = new TextBlock[4];
    private CaptionStyleSettings? _activeStyle;
    private Panel? _hostPanel;
    private bool _isVisible;
    private bool _disposed;

    public FrameServerSubtitleOverlay(Func<DispatcherQueue?> getDispatcher)
    {
        _getDispatcher = getDispatcher ?? throw new ArgumentNullException(nameof(getDispatcher));
    }

    public void AttachToHost(Panel? targetPanel, int insertAfterIndex, MediaPlayer? player, bool visible)
    {
        if (_disposed) return;

        EnsureVisualTree();
        BindPlayer(player);

        if (_overlayRoot == null) return;

        _isVisible = visible;
        if (!visible || targetPanel == null)
        {
            _overlayRoot.Visibility = Visibility.Collapsed;
            if (_overlayRoot.Parent is Panel prev)
            {
                prev.Children.Remove(_overlayRoot);
            }
            _hostPanel = null;
            return;
        }

        if (!ReferenceEquals(_overlayRoot.Parent, targetPanel))
        {
            if (_overlayRoot.Parent is Panel oldPanel)
            {
                oldPanel.Children.Remove(_overlayRoot);
            }
            int idx = Math.Clamp(insertAfterIndex, 0, targetPanel.Children.Count);
            targetPanel.Children.Insert(idx, _overlayRoot);
            _hostPanel = targetPanel;
        }

        _overlayRoot.Visibility = Visibility.Visible;
        ApplyCaptionStyle();
        UpdateLayoutMetrics();
        SyncActiveTracks();
    }

    public void ApplyCaptionStyle()
    {
        _activeStyle = WindowsCaptionHelper.GetCurrentCaptionStyle();
        if (_captionText == null || _captionPill == null || _regionBox == null) return;

        CaptionStyleSettings style = _activeStyle;

        // 1. Text color + opacity
        var (fgR, fgG, fgB) = WindowsCaptionHelper.ResolveCaptionColor(style.CaptionColorCode, isForeground: true);
        double fgAlpha = WindowsCaptionHelper.ResolveCaptionOpacity(style.CaptionOpacityCode, defaultAlpha: 1.0);
        _captionText.Foreground = new SolidColorBrush(Color.FromArgb((byte)Math.Round(fgAlpha * 255), fgR, fgG, fgB));

        // 2. Font family + Small Caps
        var font = new FontFamily(WindowsCaptionHelper.ResolveCaptionFontFamily(style.CaptionFontStyleCode));
        FontCapitals capitals = WindowsCaptionHelper.IsSmallCapsFontStyle(style.CaptionFontStyleCode)
            ? FontCapitals.SmallCaps
            : FontCapitals.Normal;
        _captionText.FontFamily = font;
        Typography.SetCapitals(_captionText, capitals);

        // 3. Text background pill color + opacity
        var (bgR, bgG, bgB) = WindowsCaptionHelper.ResolveCaptionColor(style.BackgroundColorCode, isForeground: false);
        double bgAlpha = WindowsCaptionHelper.ResolveCaptionOpacity(style.BackgroundOpacityCode, defaultAlpha: 0.75);
        _captionPill.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(bgAlpha * 255), bgR, bgG, bgB));
        _captionPill.Padding = bgAlpha > 0.01 ? new Thickness(14.0, 6.0, 14.0, 6.0) : new Thickness(4.0, 2.0, 4.0, 2.0);

        // 4. Outer window / region box color + opacity
        var (regR, regG, regB) = WindowsCaptionHelper.ResolveCaptionColor(style.RegionColorCode, isForeground: false);
        double regAlpha = WindowsCaptionHelper.ResolveCaptionOpacity(style.RegionOpacityCode, defaultAlpha: 0.0);
        _regionBox.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(regAlpha * 255), regR, regG, regB));
        _regionBox.Padding = regAlpha > 0.01 ? new Thickness(10.0, 4.0, 10.0, 4.0) : new Thickness(0.0);

        // 5. Edge effect layers (0=Default, 1=None, 2=Raised, 3=Depressed, 4=Uniform outline, 5=Drop shadow)
        byte effAlpha = (byte)Math.Round(Math.Max(0.55, fgAlpha) * 235);
        Color darkEffect = Color.FromArgb(effAlpha, 0, 0, 0);
        Color lightEffect = Color.FromArgb(effAlpha, 255, 255, 255);

        (bool Visible, double X, double Y, Color Color)[] configs = style.CaptionEdgeEffectCode switch
        {
            2 => [(true, -1.2, -1.2, lightEffect), (true, 1.2, 1.2, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect)],
            3 => [(true, 1.2, 1.2, lightEffect), (true, -1.2, -1.2, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect)],
            4 => [(true, -1.5, 0, darkEffect), (true, 1.5, 0, darkEffect), (true, 0, -1.5, darkEffect), (true, 0, 1.5, darkEffect)],
            5 => [(true, 2.0, 2.0, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect)],
            _ => [(false, 0, 0, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect), (false, 0, 0, darkEffect)]
        };

        for (int i = 0; i < _effectLayers.Length; i++)
        {
            TextBlock layer = _effectLayers[i];
            if (layer == null) continue;
            var cfg = configs[i];
            layer.Visibility = cfg.Visible ? Visibility.Visible : Visibility.Collapsed;
            layer.FontFamily = font;
            Typography.SetCapitals(layer, capitals);
            layer.Foreground = new SolidColorBrush(cfg.Color);
            layer.RenderTransform = new TranslateTransform { X = cfg.X, Y = cfg.Y };
            layer.Text = _captionText.Text;
        }

        UpdateLayoutMetrics();
    }

    public void DetachAndHide()
    {
        _isVisible = false;
        if (_overlayRoot != null)
        {
            _overlayRoot.Visibility = Visibility.Collapsed;
            if (_overlayRoot.Parent is Panel prev)
            {
                prev.Children.Remove(_overlayRoot);
            }
        }
        _hostPanel = null;
        UnhookTracks();
        ClearActiveCuesOnUi();
    }

    public void UpdateLayoutMetrics()
    {
        if (_overlayRoot == null || _regionBox == null || _captionPill == null || _captionText == null) return;

        bool isFullscreen = ThemeHelper.IsFullscreenPresentationActive;
        double hostW = _hostPanel?.ActualWidth ?? _overlayRoot.ActualWidth;
        bool isTinyMini = hostW > 1 && hostW < 280;
        if (isTinyMini)
        {
            _regionBox.Visibility = Visibility.Collapsed;
            return;
        }

        double baseSize = isFullscreen ? 26.0 : (hostW >= 900 ? 20.0 : 16.0);
        double sizeScale = WindowsCaptionHelper.ResolveCaptionSizeScale(_activeStyle?.CaptionSizeCode ?? 2);
        double scaledSize = Math.Clamp(baseSize * sizeScale, 11.0, 60.0);
        _captionText.FontSize = scaledSize;
        for (int i = 0; i < _effectLayers.Length; i++)
        {
            if (_effectLayers[i] != null) _effectLayers[i].FontSize = scaledSize;
        }

        _regionBox.Margin = new Thickness(24.0, 0.0, 24.0, isFullscreen ? 104.0 : 28.0);
        _regionBox.MaxWidth = hostW > 120 ? Math.Max(220.0, hostW * 0.85) : 960.0;

        lock (_lock)
        {
            if (_activeCueOrder.Count > 0)
            {
                _regionBox.Visibility = Visibility.Visible;
            }
        }
    }

    private void EnsureVisualTree()
    {
        if (_overlayRoot != null) return;

        _textHostGrid = new Grid { IsHitTestVisible = false };
        for (int i = 0; i < _effectLayers.Length; i++)
        {
            var layer = new TextBlock
            {
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _effectLayers[i] = layer;
            _textHostGrid.Children.Add(layer);
        }

        _captionText = new TextBlock
        {
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeights.Medium,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false
        };
        _textHostGrid.Children.Add(_captionText);

        _captionPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0)),
            CornerRadius = new CornerRadius(6.0),
            Padding = new Thickness(14.0, 6.0, 14.0, 6.0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = _textHostGrid
        };

        _regionBox = new Border
        {
            CornerRadius = new CornerRadius(8.0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(24.0, 0.0, 24.0, 28.0),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = _captionPill
        };

        _overlayRoot = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        _overlayRoot.Children.Add(_regionBox);
        _overlayRoot.SizeChanged += (_, _) => UpdateLayoutMetrics();
        ApplyCaptionStyle();
    }

    private void BindPlayer(MediaPlayer? player)
    {
        if (ReferenceEquals(_player, player))
        {
            SyncPlaybackItem();
            return;
        }

        UnhookPlayer();
        _player = player;
        if (_player == null) return;

        try
        {
            _player.SourceChanged += OnPlayerSourceChanged;
            _hookedSession = _player.PlaybackSession;
            if (_hookedSession != null)
            {
                _hookedSession.SeekCompleted += OnSeekCompleted;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        SyncPlaybackItem();
    }

    private void UnhookPlayer()
    {
        UnhookTracks();
        if (_hookedItem != null)
        {
            try { _hookedItem.TimedMetadataTracksChanged -= OnTimedMetadataTracksChanged; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _hookedItem = null;
        }
        if (_hookedSession != null)
        {
            try { _hookedSession.SeekCompleted -= OnSeekCompleted; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _hookedSession = null;
        }
        if (_player != null)
        {
            try { _player.SourceChanged -= OnPlayerSourceChanged; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _player = null;
        }
    }

    private void OnPlayerSourceChanged(MediaPlayer sender, object args)
    {
        EnqueueUi(() =>
        {
            if (_disposed) return;
            SyncPlaybackItem();
            SyncActiveTracks();
        });
    }

    private void OnSeekCompleted(MediaPlaybackSession sender, object args)
    {
        // Clear stale cues across seeks so exited cues from the prior timestamp never linger on screen.
        ClearActiveCuesOnUi();
    }

    private void SyncPlaybackItem()
    {
        MediaPlaybackItem? nextItem = null;
        try { nextItem = _player?.Source as MediaPlaybackItem; }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

        if (ReferenceEquals(_hookedItem, nextItem)) return;

        UnhookTracks();
        if (_hookedItem != null)
        {
            try { _hookedItem.TimedMetadataTracksChanged -= OnTimedMetadataTracksChanged; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        _hookedItem = nextItem;
        if (_hookedItem != null)
        {
            try { _hookedItem.TimedMetadataTracksChanged += OnTimedMetadataTracksChanged; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        ClearActiveCuesOnUi();
    }

    private void OnTimedMetadataTracksChanged(MediaPlaybackItem sender, IVectorChangedEventArgs args)
    {
        EnqueueUi(() =>
        {
            if (_disposed) return;
            SyncActiveTracks();
        });
    }

    public void SyncActiveTracks()
    {
        UnhookTracks();
        if (_disposed || !_isVisible || _hookedItem == null || _player == null)
        {
            ClearActiveCuesOnUi();
            return;
        }

        try
        {
            var tracks = _hookedItem.TimedMetadataTracks;
            bool hookedAny = false;
            for (uint i = 0; i < tracks.Count; i++)
            {
                var track = tracks[(int)i];
                if (tracks.GetPresentationMode(i) == TimedMetadataTrackPresentationMode.ApplicationPresented)
                {
                    track.CueEntered += OnCueEntered;
                    track.CueExited += OnCueExited;
                    _hookedTracks.Add(track);
                    hookedAny = true;
                }
            }
            if (!hookedAny)
            {
                ClearActiveCuesOnUi();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UnhookTracks()
    {
        for (int i = 0; i < _hookedTracks.Count; i++)
        {
            try
            {
                _hookedTracks[i].CueEntered -= OnCueEntered;
                _hookedTracks[i].CueExited -= OnCueExited;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        _hookedTracks.Clear();
    }

    private void OnCueEntered(TimedMetadataTrack sender, MediaCueEventArgs args)
    {
        if (_disposed || args?.Cue == null) return;
        string text = ExtractCueText(args.Cue);
        if (string.IsNullOrWhiteSpace(text)) return;

        lock (_lock)
        {
            if (!_activeCueText.ContainsKey(args.Cue))
            {
                _activeCueOrder.Add(args.Cue);
            }
            _activeCueText[args.Cue] = text;
        }
        PushCombinedTextToUi();
    }

    private void OnCueExited(TimedMetadataTrack sender, MediaCueEventArgs args)
    {
        if (_disposed || args?.Cue == null) return;
        bool removed;
        lock (_lock)
        {
            removed = _activeCueText.Remove(args.Cue);
            if (removed)
            {
                _activeCueOrder.Remove(args.Cue);
            }
        }
        if (removed)
        {
            PushCombinedTextToUi();
        }
    }

    private static string ExtractCueText(IMediaCue cue)
    {
        if (cue is not TimedTextCue textCue || textCue.Lines == null || textCue.Lines.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(textCue.Lines.Count);
        foreach (var line in textCue.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            string cleaned = MarkupStripRegex.Replace(line.Text, string.Empty).Trim();
            if (!string.IsNullOrEmpty(cleaned))
            {
                parts.Add(cleaned);
            }
        }
        return string.Join("\n", parts);
    }

    private void PushCombinedTextToUi()
    {
        string combined;
        lock (_lock)
        {
            if (_activeCueOrder.Count == 0)
            {
                combined = string.Empty;
            }
            else
            {
                var lines = new List<string>(_activeCueOrder.Count);
                foreach (var cue in _activeCueOrder)
                {
                    if (_activeCueText.TryGetValue(cue, out string? t) && !string.IsNullOrWhiteSpace(t))
                    {
                        lines.Add(t);
                    }
                }
                combined = string.Join("\n", lines);
            }
        }

        EnqueueUi(() =>
        {
            if (_disposed || _regionBox == null || _captionText == null) return;
            double hostW = _hostPanel?.ActualWidth ?? _overlayRoot?.ActualWidth ?? 0;
            bool isTinyMini = hostW > 1 && hostW < 280;
            if (string.IsNullOrWhiteSpace(combined) || !_isVisible || isTinyMini)
            {
                _captionText.Text = string.Empty;
                for (int i = 0; i < _effectLayers.Length; i++)
                {
                    if (_effectLayers[i] != null) _effectLayers[i].Text = string.Empty;
                }
                _regionBox.Visibility = Visibility.Collapsed;
                return;
            }
            _captionText.Text = combined;
            for (int i = 0; i < _effectLayers.Length; i++)
            {
                if (_effectLayers[i] != null) _effectLayers[i].Text = combined;
            }
            _regionBox.Visibility = Visibility.Visible;
        });
    }

    private void ClearActiveCuesOnUi()
    {
        lock (_lock)
        {
            _activeCueOrder.Clear();
            _activeCueText.Clear();
        }
        PushCombinedTextToUi();
    }

    private void EnqueueUi(Action action)
    {
        var dq = _getDispatcher();
        if (dq == null) return;
        if (dq.HasThreadAccess)
        {
            action();
        }
        else
        {
            dq.TryEnqueue(() => action());
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachAndHide();
        UnhookPlayer();
    }
}
