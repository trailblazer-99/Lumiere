using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TwitchMultiStreamPanel : UserControl
{
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly SolidColorBrush ActiveAccentBrush = new(Color.FromArgb(255, 145, 70, 255));
    private static readonly SolidColorBrush MutedBorderBrush = new(Color.FromArgb(90, 145, 70, 255));
    private static readonly SolidColorBrush MutedIconBrush = new(Color.FromArgb(150, 160, 160, 168));
    private static readonly SolidColorBrush DarkHeaderBrush = new(Color.FromArgb(255, 24, 24, 27));
    private static readonly SolidColorBrush LightHeaderBrush = new(Color.FromArgb(255, 242, 242, 245));

    private sealed class TileHost
    {
        public required TwitchStreamItem Stream { get; init; }
        public required Border Root { get; init; }
        public required Border HeaderBorder { get; init; }
        public required FontIcon AudioIcon { get; init; }
        public required TwitchEmbedPlayerControl Player { get; init; }
        public required Button FocusButton { get; init; }
        public required Button RemoveButton { get; init; }
        public required RoutedEventHandler FocusClickHandler { get; init; }
        public required RoutedEventHandler RemoveClickHandler { get; init; }
        public bool DesiredMuted { get; set; }
        public EventHandler? ReadyHandler { get; set; }
        public EventHandler? ProcessFailedHandler { get; set; }
    }

    private readonly List<TileHost> _tiles = [];
    private IntPtr _hostWindowHandle;
    private TwitchMultiStreamMode _mode = TwitchMultiStreamMode.TwoUp;
    private string _focusedLogin = string.Empty;
    private bool _isDark = true;
    private bool _isOccluded;
    private int _syncGeneration;
    private Brush? _headerSurfaceBrush;
    private Brush? _borderSurfaceBrush;

    public event EventHandler<TwitchStreamItem>? FocusChannelRequested;
    public event EventHandler<string>? RemoveSlotRequested;
    public event EventHandler? ReturnToSingleRequested;

    public TwitchMultiStreamPanel()
    {
        InitializeComponent();
        Unloaded += OnControlUnloaded;
    }

    public void SetHostWindowHandle(IntPtr hwnd)
    {
        _hostWindowHandle = hwnd;
        foreach (TileHost tile in _tiles)
        {
            tile.Player.SetHostWindowHandle(hwnd);
        }
    }

    private void OnControlUnloaded(object sender, RoutedEventArgs e) => DisposeAll();

    public void ApplySurfaceBrushes(Brush headerBackground, Brush border)
    {
        _headerSurfaceBrush = headerBackground;
        _borderSurfaceBrush = border;
        foreach (TileHost tile in _tiles)
        {
            tile.HeaderBorder.Background = headerBackground;
        }
        UpdateAudioFocusVisuals();
    }

    public async Task SyncSlotsAsync(IReadOnlyList<TwitchStreamItem> streams, TwitchMultiStreamMode mode, bool isDark)
    {
        int syncGen = ++_syncGeneration;
        _mode = mode;
        _isDark = isDark;

        if (mode == TwitchMultiStreamMode.Single || streams.Count == 0)
        {
            DisposeAll();
            return;
        }

        if (string.IsNullOrEmpty(_focusedLogin) || !streams.Any(s => string.Equals(s.UserLogin, _focusedLogin, StringComparison.OrdinalIgnoreCase)))
        {
            _focusedLogin = streams[0].UserLogin;
        }

        // Remove stale tiles
        for (int i = _tiles.Count - 1; i >= 0; i--)
        {
            if (!streams.Any(s => string.Equals(s.UserLogin, _tiles[i].Stream.UserLogin, StringComparison.OrdinalIgnoreCase)))
            {
                DisposeTile(_tiles[i]);
                TilesGrid.Children.Remove(_tiles[i].Root);
                _tiles.RemoveAt(i);
            }
        }

        // Add all missing tiles (max 4) and lay them out BEFORE awaiting WebView2 loads
        List<TileHost> addedTiles = [];
        foreach (TwitchStreamItem stream in streams.Take(4))
        {
            if (_tiles.Any(t => string.Equals(t.Stream.UserLogin, stream.UserLogin, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            TileHost tile = CreateTileHost(stream);
            _tiles.Add(tile);
            addedTiles.Add(tile);
            TilesGrid.Children.Add(tile.Root);
        }

        RelayoutTiles();
        UpdateAudioFocusVisuals();

        if (addedTiles.Count == 0)
        {
            return;
        }

        // Stagger tile WebView2 creation (150ms spacing) to avoid a 4-way simultaneous Chromium boot spike.
        for (int i = 0; i < addedTiles.Count; i++)
        {
            TileHost tile = addedTiles[i];
            if (syncGen != _syncGeneration || !_tiles.Contains(tile)) return;
            bool muted = !string.Equals(tile.Stream.UserLogin, _focusedLogin, StringComparison.OrdinalIgnoreCase);
            tile.DesiredMuted = muted;
            await tile.Player.LoadRouteAsync(
                new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: tile.Stream.UserLogin),
                isDark,
                initialMuted: muted);
            if (syncGen != _syncGeneration || !_tiles.Contains(tile)) return;
            await tile.Player.SetMutedAsync(tile.DesiredMuted);
            if (i + 1 < addedTiles.Count)
            {
                await Task.Delay(150);
            }
        }
    }

    public void UpdateTheme(bool isDark)
    {
        _isDark = isDark;
        Brush headerBg = ResolveThemeBrush("CardBackgroundFillColorDefaultBrush", isDark ? DarkHeaderBrush : LightHeaderBrush);
        _headerSurfaceBrush = headerBg;
        foreach (TileHost tile in _tiles)
        {
            tile.HeaderBorder.Background = headerBg;
            tile.Player.UpdateTheme(isDark);
        }
        UpdateAudioFocusVisuals();
    }

    private Brush ResolveThemeBrush(string key, Brush fallback)
    {
        ElementTheme effective = ActualTheme == ElementTheme.Default
            ? ThemeHelper.GetEffectiveElementTheme()
            : ActualTheme;
        string dictKey = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive
            ? "HighContrast"
            : (effective == ElementTheme.Light ? "Light" : "Default");
        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(dictKey, out object? dObj) &&
            dObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out object? val) &&
            val is Brush b)
        {
            return b;
        }
        return fallback;
    }

    public void SetOccluded(bool occluded)
    {
        _isOccluded = occluded;
        foreach (TileHost tile in _tiles)
        {
            tile.Player.SetOccluded(occluded);
        }
    }

    public Task PauseAndOccludeAllAsync()
    {
        _isOccluded = true;
        return Task.WhenAll(_tiles.Select(t => t.Player.PauseAndOccludeAsync()));
    }

    public Task ResumeFromOccludeAllAsync()
    {
        _isOccluded = false;
        return Task.WhenAll(_tiles.Select(t => t.Player.ResumeFromOccludeAsync(occluded: false)));
    }

    private static void DisposeTile(TileHost tile)
    {
        tile.FocusButton.Click -= tile.FocusClickHandler;
        tile.RemoveButton.Click -= tile.RemoveClickHandler;
        if (tile.ReadyHandler != null)
        {
            tile.Player.EmbedReady -= tile.ReadyHandler;
            tile.ReadyHandler = null;
        }
        if (tile.ProcessFailedHandler != null)
        {
            tile.Player.ProcessFailedOccurred -= tile.ProcessFailedHandler;
            tile.ProcessFailedHandler = null;
        }
        tile.Player.DisposePlayer();
    }

    public void DisposeAll()
    {
        _syncGeneration++;
        _isOccluded = false;
        foreach (TileHost tile in _tiles)
        {
            DisposeTile(tile);
        }
        _tiles.Clear();
        TilesGrid.Children.Clear();
        TilesGrid.RowDefinitions.Clear();
        TilesGrid.ColumnDefinitions.Clear();
        SizeGuardBanner.Visibility = Visibility.Collapsed;
    }

    private TileHost CreateTileHost(TwitchStreamItem stream)
    {
        var audioIcon = new FontIcon
        {
            Glyph = "\uE767",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerGrid = new Grid
        {
            Height = Math.Max(32.0, TwitchMultiStreamLayoutMath.TileHeaderHeightDip),
            Padding = new Thickness(8, 0, 4, 0),
            ColumnSpacing = 4
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerBorder = new Border
        {
            CornerRadius = new CornerRadius(9, 9, 0, 0),
            Background = _headerSurfaceBrush ?? ResolveThemeBrush("CardBackgroundFillColorDefaultBrush", _isDark ? DarkHeaderBrush : LightHeaderBrush),
            Child = headerGrid
        };

        var focusBtn = new Button
        {
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 2, 6, 2),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    audioIcon,
                    new TextBlock
                    {
                        Text = stream.UserName,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        MaxLines = 1,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            }
        };
        AutomationProperties.SetName(focusBtn, $"Focus audio and chat on {stream.UserName}");
        Grid.SetColumn(focusBtn, 0);
        RoutedEventHandler focusHandler = async (_, _) =>
        {
            try { await FocusTileAsync(stream); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        };
        focusBtn.Click += focusHandler;

        var removeBtn = new Button
        {
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }
        };
        ToolTipService.SetToolTip(removeBtn, "Remove stream");
        AutomationProperties.SetName(removeBtn, $"Remove {stream.UserName} from multi-stream");
        Grid.SetColumn(removeBtn, 1);
        RoutedEventHandler removeHandler = (_, _) => RemoveSlotRequested?.Invoke(this, stream.UserLogin);
        removeBtn.Click += removeHandler;

        headerGrid.Children.Add(focusBtn);
        headerGrid.Children.Add(removeBtn);

        var player = new TwitchEmbedPlayerControl
        {
            MinWidth = TwitchMultiStreamLayoutMath.MinTileWidthDip,
            MinHeight = TwitchMultiStreamLayoutMath.MinTileHeightDip,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        if (_hostWindowHandle != IntPtr.Zero) player.SetHostWindowHandle(_hostWindowHandle);
        player.SetCornerRadius(new CornerRadius(0, 0, 9, 9));
        if (_isOccluded) player.SetOccluded(true);

        var contentGrid = new Grid();
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(headerBorder, 0);
        Grid.SetRow(player, 1);
        contentGrid.Children.Add(headerBorder);
        contentGrid.Children.Add(player);

        var root = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = _borderSurfaceBrush ?? MutedBorderBrush,
            Child = contentGrid
        };

        var tileHost = new TileHost
        {
            Stream = stream,
            Root = root,
            HeaderBorder = headerBorder,
            AudioIcon = audioIcon,
            Player = player,
            FocusButton = focusBtn,
            RemoveButton = removeBtn,
            FocusClickHandler = focusHandler,
            RemoveClickHandler = removeHandler
        };
        EventHandler readyHandler = async (_, _) =>
        {
            try
            {
                if (_tiles.Contains(tileHost))
                {
                    await tileHost.Player.SetMutedAsync(tileHost.DesiredMuted);
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        };
        EventHandler processFailedHandler = (_, _) =>
        {
            LumiereMediaPlayer.Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                $"[TwitchMultiStream] Tile process failed for {stream.UserLogin}; keeping slot recoverable.");
        };
        tileHost.ReadyHandler = readyHandler;
        tileHost.ProcessFailedHandler = processFailedHandler;
        player.EmbedReady += readyHandler;
        player.ProcessFailedOccurred += processFailedHandler;
        return tileHost;
    }

    private async Task FocusTileAsync(TwitchStreamItem target)
    {
        _focusedLogin = target.UserLogin;
        UpdateAudioFocusVisuals();
        TileHost[] snapshot = _tiles.ToArray();
        foreach (TileHost tile in snapshot)
        {
            if (!_tiles.Contains(tile)) continue;
            bool isFocused = string.Equals(tile.Stream.UserLogin, _focusedLogin, StringComparison.OrdinalIgnoreCase);
            tile.DesiredMuted = !isFocused;
            await tile.Player.SetMutedAsync(tile.DesiredMuted);
        }
        FocusChannelRequested?.Invoke(this, target);
    }

    private void UpdateAudioFocusVisuals()
    {
        bool isHc = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive;
        Brush activeBrush = isHc
            ? ResolveThemeBrush("SystemColorHighlightColorBrush", ActiveAccentBrush)
            : ResolveThemeBrush("AccentFillColorDefaultBrush", ActiveAccentBrush);
        if (!isHc) activeBrush = ActiveAccentBrush;
        Brush inactiveIcon = isHc
            ? ResolveThemeBrush("SystemColorWindowTextColorBrush", MutedIconBrush)
            : ResolveThemeBrush("TextFillColorSecondaryBrush", MutedIconBrush);
        Brush inactiveBorder = isHc
            ? ResolveThemeBrush("SystemColorWindowTextColorBrush", MutedBorderBrush)
            : (_borderSurfaceBrush ?? ResolveThemeBrush("CardStrokeColorDefaultBrush", MutedBorderBrush));
        foreach (TileHost tile in _tiles)
        {
            bool focused = string.Equals(tile.Stream.UserLogin, _focusedLogin, StringComparison.OrdinalIgnoreCase);
            tile.AudioIcon.Glyph = focused ? "\uE767" : "\uE74F";
            tile.AudioIcon.Foreground = focused ? activeBrush : inactiveIcon;
            tile.Root.BorderBrush = focused ? activeBrush : inactiveBorder;
            string stateLabel = focused
                ? $"{tile.Stream.UserName} — audio focused"
                : $"Focus audio and chat on {tile.Stream.UserName} (currently muted)";
            AutomationProperties.SetName(tile.FocusButton, stateLabel);
            ToolTipService.SetToolTip(tile.FocusButton, stateLabel);
        }
    }

    private void RelayoutTiles()
    {
        TilesGrid.RowDefinitions.Clear();
        TilesGrid.ColumnDefinitions.Clear();

        bool fourUp = _mode == TwitchMultiStreamMode.FourUp && _tiles.Count > 2;
        bool allowed = fourUp
            ? TwitchMultiStreamLayoutMath.CanUseFourUp(ActualWidth, ActualHeight)
            : TwitchMultiStreamLayoutMath.CanUseTwoUp(ActualWidth, ActualHeight);

        SizeGuardBanner.Visibility = ActualWidth > 0 && !allowed ? Visibility.Visible : Visibility.Collapsed;

        TilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (_tiles.Count >= 2)
        {
            TilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        TilesGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (fourUp)
        {
            TilesGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < _tiles.Count; i++)
        {
            int col = i % 2;
            int row = fourUp ? i / 2 : 0;
            Grid.SetColumn(_tiles[i].Root, col);
            Grid.SetRow(_tiles[i].Root, row);
        }
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_tiles.Count > 0)
        {
            RelayoutTiles();
        }
    }

    private void OnReturnSingleClick(object sender, RoutedEventArgs e) => ReturnToSingleRequested?.Invoke(this, EventArgs.Empty);
}
