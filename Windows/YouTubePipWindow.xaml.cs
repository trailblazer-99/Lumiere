using System;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace LumiereMediaPlayer;

/// <summary>
/// Standalone always-on-top YouTube Picture-in-Picture window honoring YouTube API ToS
/// (visible player viewport strictly >= 200x200, zero overlays, clean pause on minimize/close).
/// Leaves <c>MainWindow.Pip.cs</c> completely untouched.
/// </summary>
public sealed partial class YouTubePipWindow : Window
{
    private readonly AppWindow? _appWindow;
    private readonly IntPtr _hwnd;
    private readonly string _videoId;
    private readonly string? _playlistId;
    private readonly bool _isDark;
    private readonly bool _ccForce;
    private readonly string? _ccLang;
    private readonly double _playbackRate;
    private readonly double _dpiScale;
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
        _lastKnownSeconds = Math.Max(0, startSeconds);

        _hwnd = WindowNative.GetWindowHandle(this);
        uint dpi = GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0 : 1.0;

        PipEmbedPlayer.SetHostWindowHandle(_hwnd);
        PipEmbedPlayer.SetCornerRadius(new CornerRadius(0));
        _playbackTimeHandler = (_, t) => _lastKnownSeconds = (int)Math.Floor(t.CurrentSeconds);
        PipEmbedPlayer.PlaybackTimeUpdated += _playbackTimeHandler;

        WindowId id = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(id);
        if (_appWindow != null)
        {
            int initW = (int)Math.Round(512 * _dpiScale);
            int initH = (int)Math.Round(328 * _dpiScale);
            _appWindow.Resize(new SizeInt32(initW, initH));
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = true;
                presenter.IsMaximizable = false;
                presenter.SetBorderAndTitleBar(true, true);
            }
            _appWindow.Changed += OnAppWindowChanged;
            _appWindow.Closing += OnAppWindowClosing;
        }

        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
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

    public void UpdateTheme(bool isDark) => PipEmbedPlayer.UpdateTheme(isDark);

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
        else if (args.DidSizeChange)
        {
            int minW = (int)Math.Round(380 * _dpiScale);
            int minH = (int)Math.Round(270 * _dpiScale);
            if (sender.Size.Width < minW || sender.Size.Height < minH)
            {
                sender.Resize(new SizeInt32(Math.Max(minW, sender.Size.Width), Math.Max(minH, sender.Size.Height)));
            }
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
        try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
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
