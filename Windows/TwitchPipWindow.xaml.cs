using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace LumiereMediaPlayer;

/// <summary>
/// Dedicated CompactOverlay Picture-in-Picture window for official Twitch embeds.
/// Keeps MainWindow.Pip.cs untouched while enforcing >= 400x300 unobstructed player geometry.
/// </summary>
public sealed partial class TwitchPipWindow : Window
{
    private TwitchRoute? _activeRoute;
    private bool _closed;
    private bool _isClosingForRestore;

    public event EventHandler<TwitchRoute?>? Restored;

    public TwitchPipWindow()
    {
        InitializeComponent();
        PipEmbedPlayer.SetHostWindowHandle(WinRT.Interop.WindowNative.GetWindowHandle(this));
        PipEmbedPlayer.ProcessFailedOccurred += OnPipProcessFailed;
        ConfigureCompactOverlay();
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
    }

    public async Task LoadRouteAsync(TwitchRoute route, string displayTitle, bool isDark)
    {
        _activeRoute = route;
        PipTitleText.Text = string.IsNullOrWhiteSpace(displayTitle) ? "Twitch" : displayTitle;
        Title = $"{PipTitleText.Text} — Twitch PiP";
        await PipEmbedPlayer.LoadRouteAsync(route, isDark);
    }

    private void DetachWindowEvents()
    {
        try { AppWindow.Closing -= OnAppWindowClosing; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        Closed -= OnWindowClosed;
        PipEmbedPlayer.ProcessFailedOccurred -= OnPipProcessFailed;
    }

    private void OnPipProcessFailed(object? sender, EventArgs e)
    {
        LumiereMediaPlayer.Services.Diagnostics.LumiereDiagnosticsLogger.Log("[TwitchPip] Embedded process failed; user can retry or restore.");
    }

    public void CloseWithoutRestore()
    {
        if (_closed) return;
        _closed = true;
        _isClosingForRestore = true;
        DetachWindowEvents();
        PipEmbedPlayer.DisposePlayer();
        try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void ConfigureCompactOverlay()
    {
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(PipTitleBar);
            AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
            double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0) scale = 1.0;
            int w = (int)Math.Round(440.0 * scale);
            int h = (int)Math.Round(340.0 * scale);
            AppWindow.Resize(new SizeInt32(Math.Max(420, w), Math.Max(340, h)));
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RestoreAndCloseAsync();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RestoreAndCloseAsync();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public async Task RestoreAndCloseAsync()
    {
        if (_closed || _isClosingForRestore) return;
        _isClosingForRestore = true;
        TwitchRoute? routeToReturn = _activeRoute;
        if (routeToReturn?.Kind == TwitchRouteKind.Video)
        {
            double? sec = await PipEmbedPlayer.TryGetCurrentTimeSecondsAsync();
            if (sec is > 0)
            {
                routeToReturn = routeToReturn with { TimestampSeconds = (int)Math.Floor(sec.Value) };
            }
        }

        if (_closed) return;
        _closed = true;
        DetachWindowEvents();
        PipEmbedPlayer.DisposePlayer();
        Restored?.Invoke(this, routeToReturn);
        try { Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            if (_closed || _isClosingForRestore || _activeRoute?.Kind != TwitchRouteKind.Video)
            {
                return;
            }

            args.Cancel = true;
            await RestoreAndCloseAsync();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            if (!_closed)
            {
                _closed = true;
                DetachWindowEvents();
                PipEmbedPlayer.DisposePlayer();
                Restored?.Invoke(this, _activeRoute);
                try { Close(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx, isExpected: true); }
            }
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        DetachWindowEvents();
        if (_closed) return;
        _closed = true;
        PipEmbedPlayer.DisposePlayer();
        Restored?.Invoke(this, _activeRoute);
    }
}
