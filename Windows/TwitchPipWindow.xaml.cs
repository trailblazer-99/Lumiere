using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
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

namespace LumiereMediaPlayer;

/// <summary>
/// Dedicated CompactOverlay Picture-in-Picture window for official Twitch embeds.
/// Keeps MainWindow.Pip.cs untouched while enforcing >= 400x300 unobstructed player geometry.
/// </summary>
public sealed partial class TwitchPipWindow : Window
{
    private const double HeaderHeightDip = 32.0;
    private const double MinPlayerWidthDip = 400.0;
    private const double MinPlayerHeightDip = 300.0;
    private readonly IntPtr _hwnd;
    private TwitchRoute? _activeRoute;
    private bool _closed;
    private bool _isClosingForRestore;

    public event EventHandler<TwitchRoute?>? Restored;

    public TwitchPipWindow()
    {
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        PipEmbedPlayer.SetHostWindowHandle(_hwnd);
        PipEmbedPlayer.SetCornerRadius(new CornerRadius(0, 0, 8, 8));
        PipEmbedPlayer.ProcessFailedOccurred += OnPipProcessFailed;
        PipEmbedPlayer.FullscreenChanged += OnPipFullscreenChanged;
        ConfigureCompactOverlay();
        ApplyTheme(StreamingWebViewHelper.IsDarkTheme());
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
    }

    public async Task LoadRouteAsync(TwitchRoute route, string displayTitle, bool isDark)
    {
        _activeRoute = route;
        PipTitleText.Text = string.IsNullOrWhiteSpace(displayTitle) ? "Twitch" : displayTitle;
        ToolTipService.SetToolTip(PipTitleText, PipTitleText.Text);
        Title = $"{PipTitleText.Text} — Twitch PiP";
        ApplyTheme(isDark);
        await PipEmbedPlayer.LoadRouteAsync(route, isDark);
    }

    public void UpdateTheme(bool isDark)
    {
        ApplyTheme(isDark);
        PipEmbedPlayer.UpdateTheme(isDark);
    }

    private double QueryDpiScale()
    {
        uint dpi = _hwnd != IntPtr.Zero ? GetDpiForWindow(_hwnd) : 0;
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void ApplyTheme(bool isDark)
    {
        bool isHc = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive;
        RootGrid.RequestedTheme = isHc ? ElementTheme.Default : (isDark ? ElementTheme.Dark : ElementTheme.Light);
        try
        {
            AppWindowTitleBar tb = AppWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = isDark ? Colors.White : Color.FromArgb(255, 24, 24, 27);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnPipFullscreenChanged(object? sender, bool isFullScreen)
    {
        PipTitleBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool isCtrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
        if (e.Key == VirtualKey.Escape || (isCtrl && e.Key == VirtualKey.W))
        {
            e.Handled = true;
            _ = RestoreAndCloseAsync();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange || args.DidPresenterChange)
        {
            double scale = QueryDpiScale();
            int minW = (int)Math.Ceiling(MinPlayerWidthDip * scale);
            int minH = (int)Math.Ceiling((MinPlayerHeightDip + (PipTitleBar.Visibility == Visibility.Visible ? HeaderHeightDip : 0.0)) * scale);
            SizeInt32 client = sender.ClientSize;
            if (client.Width > 0 && client.Height > 0 && (client.Width < minW || client.Height < minH))
            {
                sender.ResizeClient(new SizeInt32(Math.Max(minW, client.Width), Math.Max(minH, client.Height)));
            }
        }
    }

    private void DetachWindowEvents()
    {
        try { AppWindow.Changed -= OnAppWindowChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        try { AppWindow.Closing -= OnAppWindowClosing; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        Closed -= OnWindowClosed;
        PipEmbedPlayer.ProcessFailedOccurred -= OnPipProcessFailed;
        PipEmbedPlayer.FullscreenChanged -= OnPipFullscreenChanged;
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
            SystemBackdrop = new MicaBackdrop();
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(PipTitleBar);
            AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
            double scale = QueryDpiScale();
            int w = (int)Math.Ceiling(440.0 * scale);
            int h = (int)Math.Ceiling((308.0 + HeaderHeightDip) * scale);
            AppWindow.ResizeClient(new SizeInt32(Math.Max((int)Math.Ceiling(MinPlayerWidthDip * scale), w), Math.Max((int)Math.Ceiling((MinPlayerHeightDip + HeaderHeightDip) * scale), h)));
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

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
