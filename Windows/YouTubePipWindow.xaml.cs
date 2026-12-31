using System;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace LumiereMediaPlayer;

/// <summary>
/// Standalone always-on-top YouTube Picture-in-Picture window honoring YouTube API ToS
/// (visible player viewport strictly >= 200x200, zero overlays, clean pause on minimize/close).
/// Leaves <c>MainWindow.Pip.cs</c> completely untouched.
/// </summary>
public sealed partial class YouTubePipWindow : Window
{
    private const double HeaderHeightDip = 32.0;
    private const double MinPlayerWidthDip = 240.0;
    private const double MinPlayerHeightDip = 200.0;
    private readonly AppWindow? _appWindow;
    private readonly IntPtr _hwnd;
    private readonly string _videoId;
    private readonly string? _playlistId;
    private bool _isDark;
    private readonly bool _ccForce;
    private readonly string? _ccLang;
    private readonly double _playbackRate;
    private double _dpiScale;
    private int _lastKnownSeconds;
    private bool _initialLoadStarted;
    private bool _closedRaised;
    private bool _isClosingForCapture;
    private EventHandler<(double CurrentSeconds, double DurationSeconds)>? _playbackTimeHandler;

    public string VideoId => _videoId;
    public double LastPlaybackRate { get; private set; }
    public event EventHandler<int>? PipClosed;

    public YouTubePipWindow(
        string videoId,
        string title,
        int startSeconds,
        bool isDark,
        bool ccForce = false,
        string? ccLang = null,
        double playbackRate = 1.0,
        string? playlistId = null)
    {
        InitializeComponent();
        _videoId = videoId;
        _playlistId = playlistId;
        _isDark = isDark;
        _ccForce = ccForce;
        _ccLang = ccLang;
        _playbackRate = playbackRate;
        LastPlaybackRate = playbackRate;
        PipTitleText.Text = string.IsNullOrWhiteSpace(title) ? "YouTube PiP" : title;
        ToolTipService.SetToolTip(PipTitleText, PipTitleText.Text);
        Title = $"{PipTitleText.Text} — YouTube PiP";
        _lastKnownSeconds = Math.Max(0, startSeconds);

        _hwnd = WindowNative.GetWindowHandle(this);
        _dpiScale = QueryDpiScale();

        PipEmbedPlayer.SetHostWindowHandle(_hwnd);
        PipEmbedPlayer.SetCornerRadius(new CornerRadius(0, 0, 8, 8));
        _playbackTimeHandler = (_, t) => _lastKnownSeconds = (int)Math.Floor(t.CurrentSeconds);
        PipEmbedPlayer.PlaybackTimeUpdated += _playbackTimeHandler;

        WindowId id = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(id);
        try { SystemBackdrop = new MicaBackdrop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        if (_appWindow != null)
        {
            try
            {
                ExtendsContentIntoTitleBar = true;
                SetTitleBar(PipTitleBar);
                _appWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                if (_appWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.IsAlwaysOnTop = true;
                    presenter.IsMaximizable = false;
                    presenter.SetBorderAndTitleBar(true, true);
                }
            }
            int initW = (int)Math.Ceiling(512 * _dpiScale);
            int initH = (int)Math.Ceiling((288 + HeaderHeightDip) * _dpiScale);
            _appWindow.ResizeClient(new SizeInt32(initW, initH));
            _appWindow.Changed += OnAppWindowChanged;
            _appWindow.Closing += OnAppWindowClosing;
        }

        ApplyTheme(isDark);
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    private double QueryDpiScale()
    {
        uint dpi = _hwnd != IntPtr.Zero ? GetDpiForWindow(_hwnd) : 0;
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void ApplyTheme(bool isDark)
    {
        _isDark = isDark;
        ElementTheme effective = ThemeHelper.GetEffectiveElementTheme();
        bool isHc = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive;
        RootGrid.RequestedTheme = isHc ? ElementTheme.Default : (isDark ? ElementTheme.Dark : ElementTheme.Light);
        if (_appWindow != null)
        {
            try
            {
                AppWindowTitleBar tb = _appWindow.TitleBar;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = effective == ElementTheme.Light ? Color.FromArgb(255, 24, 24, 27) : Colors.White;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        PipEmbedPlayer.UpdateTheme(isDark);
    }

    private void OnWindowActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (_initialLoadStarted || _closedRaised) return;
        _initialLoadStarted = true;
        PipEmbedPlayer.SetOccluded(false);
        _ = PipEmbedPlayer.LoadVideoAsync(
            _videoId,
            playlistId: _playlistId,
            startSeconds: _lastKnownSeconds,
            loop: false,
            isDark: _isDark,
            ccForce: _ccForce,
            ccLang: _ccLang,
            playbackRate: _playbackRate);
    }

    public void UpdateTheme(bool isDark) => ApplyTheme(isDark);

    public void CloseWithoutRestore()
    {
        if (_closedRaised) return;
        _closedRaised = true;
        _isClosingForCapture = true;
        DetachWindowEvents();
        PipEmbedPlayer.DisposePlayer();
        try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void DetachWindowEvents()
    {
        Activated -= OnWindowActivated;
        if (_appWindow != null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow.Closing -= OnAppWindowClosing;
        }
        if (_playbackTimeHandler != null)
        {
            PipEmbedPlayer.PlaybackTimeUpdated -= _playbackTimeHandler;
            _playbackTimeHandler = null;
        }
        Closed -= OnWindowClosed;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange && sender.Presenter is OverlappedPresenter op)
        {
            if (op.State == OverlappedPresenterState.Minimized)
            {
                _ = PipEmbedPlayer.PauseAndOccludeAsync();
            }
            else if (!_closedRaised)
            {
                _ = PipEmbedPlayer.ResumeFromOccludeAsync(occluded: false);
            }
        }
        else if (args.DidSizeChange || args.DidPresenterChange)
        {
            _dpiScale = QueryDpiScale();
            int minW = (int)Math.Ceiling(Math.Max(320.0, MinPlayerWidthDip) * _dpiScale);
            int minH = (int)Math.Ceiling((MinPlayerHeightDip + HeaderHeightDip) * _dpiScale);
            SizeInt32 client = sender.ClientSize;
            if (client.Width > 0 && client.Height > 0 && (client.Width < minW || client.Height < minH))
            {
                sender.ResizeClient(new SizeInt32(Math.Max(minW, client.Width), Math.Max(minH, client.Height)));
            }
        }
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool isCtrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        if (e.Key == VirtualKey.Escape || (isCtrl && e.Key == VirtualKey.W))
        {
            e.Handled = true;
            OnReturnClick(sender, new RoutedEventArgs());
        }
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closedRaised || _isClosingForCapture) return;
        _isClosingForCapture = true;
        args.Cancel = true;
        try
        {
            double? cur = await PipEmbedPlayer.TryGetCurrentTimeSecondsAsync();
            if (cur.HasValue) _lastKnownSeconds = (int)Math.Floor(cur.Value);
            if (PipEmbedPlayer.CurrentPlaybackRate > 0) LastPlaybackRate = PipEmbedPlayer.CurrentPlaybackRate;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        if (!_closedRaised)
        {
            try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private async void OnReturnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            double? cur = await PipEmbedPlayer.TryGetCurrentTimeSecondsAsync();
            if (cur.HasValue) _lastKnownSeconds = (int)Math.Floor(cur.Value);
            if (PipEmbedPlayer.CurrentPlaybackRate > 0) LastPlaybackRate = PipEmbedPlayer.CurrentPlaybackRate;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _isClosingForCapture = true;
        try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_closedRaised) return;
        _closedRaised = true;
        DetachWindowEvents();
        PipEmbedPlayer.DisposePlayer();
        PipClosed?.Invoke(this, _lastKnownSeconds);
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
