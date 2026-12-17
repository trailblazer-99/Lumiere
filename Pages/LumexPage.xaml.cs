using System;
using System.ComponentModel;
using Lumiere.Domain.Streaming.Models;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace LumiereMediaPlayer.Pages;

public sealed partial class LumexPage : Page
{
    private bool _subscribed;
    private bool _isPerfFlyoutOpen;
    private DispatcherTimer? _hostTelemetryTimer;
    private EventHandler? _settingsChangedHandler;

    public LumexViewModel ViewModel { get; }

    public LumexPage()
    {
        ViewModel = AppServices.LumexViewModel;
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LumexViewModel.StatusMessage))
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
            });
        }
        else if (e.PropertyName == nameof(LumexViewModel.HasActiveViewers))
        {
            DispatcherQueue?.TryEnqueue(SyncHostTelemetryTimerState);
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(UpdateCardOrientationLayout);
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_subscribed)
            {
                ViewModel.PropertyChanged += OnViewModelPropertyChanged;
                _settingsChangedHandler ??= OnSettingsChanged;
                AppServices.Settings.SettingsChanged += _settingsChangedHandler;
                _subscribed = true;
            }

            AttachActiveRepeaters();
            UpdateCardOrientationLayout();
            StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
            await ViewModel.EnsureInitializedAsync();
            SyncHostTelemetryTimerState();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopHostTelemetryTimer();
        _isPerfFlyoutOpen = false;
        DetachRepeaters();
        try { App.MainWindowInstance?.VideoHoverPreviewControl?.ClosePreview(); } catch { }
        if (_subscribed)
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (_settingsChangedHandler != null)
            {
                AppServices.Settings.SettingsChanged -= _settingsChangedHandler;
            }
            _subscribed = false;
        }
    }

    private void AttachActiveRepeaters()
    {
        try
        {
            if (PooledItemsRepeater != null && !ReferenceEquals(PooledItemsRepeater.ItemsSource, ViewModel.FilteredPooledItems))
            {
                PooledItemsRepeater.ItemsSource = ViewModel.FilteredPooledItems;
            }
            if (TrustedPeersRepeater != null && !ReferenceEquals(TrustedPeersRepeater.ItemsSource, ViewModel.TrustedPeers))
            {
                TrustedPeersRepeater.ItemsSource = ViewModel.TrustedPeers;
            }
            if (ActiveViewersRepeater != null)
            {
                ActiveViewersRepeater.ItemsSource = _isPerfFlyoutOpen ? ViewModel.ActiveViewers : null;
            }
        }
        catch { }
    }

    private void DetachRepeaters()
    {
        try
        {
            if (PooledItemsRepeater != null) PooledItemsRepeater.ItemsSource = null;
            if (TrustedPeersRepeater != null) TrustedPeersRepeater.ItemsSource = null;
            if (ActiveViewersRepeater != null) ActiveViewersRepeater.ItemsSource = null;
        }
        catch { }
    }

    private void OnPooledItemElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        ExtractMediaCard(args.Element)?.ApplyOrientation(AppServices.Settings.Current.CardOrientation);
    }

    private void UpdateCardOrientationLayout()
    {
        var orientation = AppServices.Settings.Current.CardOrientation;
        bool isHorizontal = orientation == CardOrientation.Horizontal;
        double minWidth = isHorizontal ? 280.0 : 150.0;
        double minHeight = isHorizontal ? 225.0 : 290.0;

        if (PooledGridLayout != null)
        {
            PooledGridLayout.MinItemWidth = minWidth;
            PooledGridLayout.MinItemHeight = minHeight;
            PooledGridLayout.MinColumnSpacing = isHorizontal ? 16 : 12;
            PooledGridLayout.MinRowSpacing = 16;
        }

        if (PooledItemsRepeater?.ItemsSourceView == null) return;
        for (int i = 0; i < PooledItemsRepeater.ItemsSourceView.Count; i++)
        {
            ExtractMediaCard(PooledItemsRepeater.TryGetElement(i))?.ApplyOrientation(orientation);
        }
    }

    private static MediaCard? ExtractMediaCard(UIElement? element)
    {
        if (element is Grid grid)
        {
            foreach (var child in grid.Children)
            {
                if (child is Button btn && btn.Content is MediaCard card)
                {
                    return card;
                }
            }
        }
        else if (element is Button directBtn && directBtn.Content is MediaCard directCard)
        {
            return directCard;
        }

        return null;
    }

    private void OnHostPerfFlyoutOpening(object sender, object e)
    {
        _isPerfFlyoutOpen = true;
        try
        {
            if (ActiveViewersRepeater != null && !ReferenceEquals(ActiveViewersRepeater.ItemsSource, ViewModel.ActiveViewers))
            {
                ActiveViewersRepeater.ItemsSource = ViewModel.ActiveViewers;
            }
        }
        catch { }
        ViewModel.RefreshHostTelemetry();
        SyncHostTelemetryTimerState();
    }

    private void OnHostPerfFlyoutClosed(object sender, object e)
    {
        _isPerfFlyoutOpen = false;
        try
        {
            if (ActiveViewersRepeater != null)
            {
                ActiveViewersRepeater.ItemsSource = null;
            }
        }
        catch { }
        SyncHostTelemetryTimerState();
    }

    private void SyncHostTelemetryTimerState()
    {
        if (_isPerfFlyoutOpen || ViewModel.HasActiveViewers)
        {
            StartHostTelemetryTimer();
        }
        else
        {
            StopHostTelemetryTimer();
        }
    }

    private void StartHostTelemetryTimer()
    {
        if (_hostTelemetryTimer == null)
        {
            _hostTelemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _hostTelemetryTimer.Tick += (_, _) => ViewModel.RefreshHostTelemetry();
        }

        if (!_hostTelemetryTimer.IsEnabled)
        {
            _hostTelemetryTimer.Start();
        }
    }

    private void StopHostTelemetryTimer()
    {
        if (_hostTelemetryTimer != null && _hostTelemetryTimer.IsEnabled)
        {
            _hostTelemetryTimer.Stop();
        }
    }

    private async void OnKickViewerFromPerfClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: ActiveViewerDisplayModel viewer })
            {
                await ViewModel.KickViewerCommand.ExecuteAsync(viewer.ViewerPeerId);
                ViewModel.RefreshHostTelemetry();
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private void OnOpenLumexSettingsClick(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo(typeof(LumexSettingsPage), isRootNavSwitch: false);
    }

    private async void OnPlayPooledItemClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: PooledItemCardModel card })
            {
                await ViewModel.PlayPooledCardCommand.ExecuteAsync(card);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnRemovePooledItemClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: PooledItemCardModel card })
            {
                await ViewModel.RemovePooledCardCommand.ExecuteAsync(card);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPooledCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not PooledItemCardModel card)
        {
            return;
        }

        e.Handled = true;
        var flyout = new MenuFlyout();
        FlyoutHelper.SetFollowBackdrop(flyout, true);
        if (Application.Current?.Resources?.TryGetValue("CinematicMenuFlyoutPresenterStyle", out var styleObj) == true &&
            styleObj is Style cinematicStyle)
        {
            flyout.MenuFlyoutPresenterStyle = cinematicStyle;
        }

        flyout.Opening += (_, _) =>
        {
            ThemeHelper.ApplySystemBackdropToFlyout(flyout);
            ThemeHelper.ApplyDarkThemeToMenuFlyout(flyout);
            ThemeHelper.UpdateFlyoutPresenterInstance(flyout);
        };

        var seriesGroup = ViewModel.TryGetCardGroup(card);
        bool isSeries = seriesGroup is { IsSeries: true, Episodes.Count: > 0 };

        var playAuto = new MenuFlyoutItem
        {
            Text = isSeries
                ? (card.HasRemoteSource ? "Stream Series (Auto)" : "Play Series")
                : (card.HasRemoteSource ? "Stream (Auto)" : "Play"),
            Icon = new FontIcon { Glyph = "\uE768" }
        };
        playAuto.Click += (_, _) => _ = SafePlayPreferenceAsync(card, StreamQualityPreference.Auto);
        flyout.Items.Add(playAuto);

        if (isSeries && seriesGroup != null)
        {
            var episodesMenu = new MenuFlyoutSubItem
            {
                Text = $"Episodes ({seriesGroup.Episodes.Count})",
                Icon = new FontIcon { Glyph = "\uE8FD" }
            };
            FlyoutHelper.MakeSubMenuFast(episodesMenu);

            if (seriesGroup.SeasonCount > 1)
            {
                foreach (var seasonGroup in seriesGroup.Episodes.GroupBy(ep => ep.SeasonNumber).OrderBy(g => g.Key))
                {
                    var seasonSubMenu = new MenuFlyoutSubItem
                    {
                        Text = $"Season {seasonGroup.Key} ({seasonGroup.Count()})"
                    };
                    FlyoutHelper.MakeSubMenuFast(seasonSubMenu);

                    foreach (var ep in seasonGroup)
                    {
                        var capturedEp = ep;
                        var epItem = new MenuFlyoutItem
                        {
                            Text = $"E{capturedEp.EpisodeNumber:D2} · {capturedEp.EpisodeTitle}",
                            IsEnabled = capturedEp.Entry.IsAnySourceOnline
                        };
                        epItem.Click += (_, _) => _ = RunUiActionSafeAsync(() =>
                            ViewModel.PlaySeriesEpisodeAsync(capturedEp, seriesGroup.Episodes));
                        seasonSubMenu.Items.Add(epItem);
                    }

                    episodesMenu.Items.Add(seasonSubMenu);
                }
            }
            else
            {
                foreach (var ep in seriesGroup.Episodes)
                {
                    var capturedEp = ep;
                    var epItem = new MenuFlyoutItem
                    {
                        Text = LumexLibraryConsolidator.FormatEpisodeDisplayTitle(capturedEp),
                        IsEnabled = capturedEp.Entry.IsAnySourceOnline
                    };
                    epItem.Click += (_, _) => _ = RunUiActionSafeAsync(() =>
                        ViewModel.PlaySeriesEpisodeAsync(capturedEp, seriesGroup.Episodes));
                    episodesMenu.Items.Add(epItem);
                }
            }

            flyout.Items.Add(episodesMenu);
        }

        if (card.HasRemoteSource)
        {
            var playDirect = new MenuFlyoutItem
            {
                Text = "Play Full Quality (Direct)",
                Icon = new FontIcon { Glyph = "\uE968" }
            };
            playDirect.Click += (_, _) => _ = SafePlayPreferenceAsync(card, StreamQualityPreference.FullQualityDirect);
            flyout.Items.Add(playDirect);

            var qualitySubMenu = new MenuFlyoutSubItem
            {
                Text = "Stream Quality",
                Icon = new FontIcon { Glyph = "\uE9E9" }
            };
            FlyoutHelper.MakeSubMenuFast(qualitySubMenu);

            foreach (var (label, pref) in new[]
            {
                ("Auto (Adaptive)", StreamQualityPreference.Auto),
                ("Full Quality (Direct)", StreamQualityPreference.FullQualityDirect),
                ("1080p High (12 Mbps)", StreamQualityPreference.Locked1080pHigh),
                ("1080p Balanced (6 Mbps)", StreamQualityPreference.Locked1080pBalanced),
                ("720p (3.5 Mbps)", StreamQualityPreference.Locked720p),
                ("480p (1.5 Mbps)", StreamQualityPreference.Locked480p)
            })
            {
                var presetItem = new MenuFlyoutItem { Text = label };
                presetItem.Click += (_, _) => _ = SafePlayPreferenceAsync(card, pref);
                qualitySubMenu.Items.Add(presetItem);
            }

            flyout.Items.Add(qualitySubMenu);
        }

        var propertiesItem = new MenuFlyoutItem
        {
            Text = "Properties",
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        propertiesItem.Click += (_, _) => _ = RunUiActionSafeAsync(() => MediaFlyoutHelper.ShowPropertiesDialogAsync(card.DisplayMedia, XamlRoot));
        flyout.Items.Add(propertiesItem);

        if (card.CanRemoveLocal)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            var removeItem = new MenuFlyoutItem
            {
                Text = "Remove from Lumex Shares",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            removeItem.Click += (_, _) => _ = RunUiActionSafeAsync(() => ViewModel.RemovePooledCardCommand.ExecuteAsync(card));
            flyout.Items.Add(removeItem);
        }

        flyout.ShowAt(element, e.GetPosition(element));
    }

    private System.Threading.Tasks.Task SafePlayPreferenceAsync(PooledItemCardModel card, StreamQualityPreference preference)
        => RunUiActionSafeAsync(() => ViewModel.PlayCardWithPreferenceAsync(card, preference));

    private async System.Threading.Tasks.Task RunUiActionSafeAsync(Func<System.Threading.Tasks.Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnTogglePeerConnectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                await ViewModel.TogglePeerConnectionCommand.ExecuteAsync(peer.PeerId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnRevokePeerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                await ViewModel.RevokePeerCommand.ExecuteAsync(peer.PeerId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnOpenPairDialogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            static Microsoft.UI.Xaml.Media.Brush LookupBrush(string key, Microsoft.UI.Xaml.Media.Brush fallback) =>
                Application.Current?.Resources?.TryGetValue(key, out object? val) == true && val is Microsoft.UI.Xaml.Media.Brush b ? b : fallback;

            var cardBg = LookupBrush("CardBackgroundFillColorDefaultBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent));
            var cardBorder = LookupBrush("CardStrokeColorDefaultBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray));
            var subtleFg = LookupBrush("TextFillColorSecondaryBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray));

            var codeDisplay = new TextBox
            {
                IsReadOnly = true,
                Header = "Share this invite code",
                PlaceholderText = "Click Generate Code",
                Text = ViewModel.ActiveInviteCode,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var joinInput = new TextBox
            {
                Header = "Enter friend's invite code",
                PlaceholderText = "e.g. A7K9P2QX",
                Text = ViewModel.JoinInviteCode,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var statusLabel = new TextBlock
            {
                Text = ViewModel.PairingStatusText,
                FontSize = 12,
                Foreground = subtleFg,
                TextWrapping = TextWrapping.Wrap
            };

            var generateBtn = new Button
            {
                Content = "Generate 8-Char Code",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? styleObj) ? styleObj as Style : null
            };
            generateBtn.Click += async (_, _) =>
            {
                try
                {
                    await ViewModel.CreatePairingCodeCommand.ExecuteAsync(null);
                    codeDisplay.Text = ViewModel.ActiveInviteCode;
                    statusLabel.Text = ViewModel.PairingStatusText;
                }
                catch (Exception ex)
                {
                    statusLabel.Text = ex.Message;
                }
            };

            var joinBtn = new Button
            {
                Content = "Pair & Connect",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = Application.Current.Resources.TryGetValue("DefaultButtonStyle", out object? defStyleObj) ? defStyleObj as Style : null
            };
            joinBtn.Click += async (_, _) =>
            {
                try
                {
                    ViewModel.JoinInviteCode = joinInput.Text;
                    await ViewModel.AcceptPairingCodeCommand.ExecuteAsync(null);
                    statusLabel.Text = ViewModel.PairingStatusText;
                }
                catch (Exception ex)
                {
                    statusLabel.Text = ex.Message;
                }
            };

            var leftStack = new StackPanel { Spacing = 10 };
            leftStack.Children.Add(new TextBlock { Text = "Host This PC", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            leftStack.Children.Add(codeDisplay);
            leftStack.Children.Add(generateBtn);

            var leftCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Child = leftStack
            };

            var rightStack = new StackPanel { Spacing = 10 };
            rightStack.Children.Add(new TextBlock { Text = "Join Friend's PC", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            rightStack.Children.Add(joinInput);
            rightStack.Children.Add(joinBtn);

            var rightCard = new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Child = rightStack
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(leftCard, 0);
            Grid.SetColumn(rightCard, 1);
            grid.Children.Add(leftCard);
            grid.Children.Add(rightCard);

            var container = new StackPanel { Spacing = 12, MaxWidth = 500, HorizontalAlignment = HorizontalAlignment.Stretch };
            container.Children.Add(grid);
            container.Children.Add(statusLabel);

            var dialog = new ContentDialog
            {
                Title = "Pair a Trusted Computer",
                Content = container,
                CloseButtonText = "Done",
                XamlRoot = XamlRoot
            };

            await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }
}
