using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Infrastructure.Streaming.Storage;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace LumiereMediaPlayer.Pages;

public sealed partial class LumexPage : Page
{
    private bool _subscribed;
    private bool _isPerfFlyoutOpen;
    private DispatcherTimer? _hostTelemetryTimer;
    private EventHandler? _settingsChangedHandler;
    private LumenPageSceneHost? _sceneHost;

    public LumexViewModel ViewModel { get; }

    public LumexPage()
    {
        ViewModel = AppServices.LumexViewModel;
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        _sceneHost = new LumenPageSceneHost(this, PageGlassUnderlayHost, () => LumexScrollViewer);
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
            _sceneHost?.Attach();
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
        _sceneHost?.Detach();
        DetachRepeaters();
        try { App.MainWindowInstance?.VideoHoverPreviewControl?.ClosePreview(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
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
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void DetachRepeaters()
    {
        try
        {
            if (PooledItemsRepeater != null) PooledItemsRepeater.ItemsSource = null;
            if (TrustedPeersRepeater != null) TrustedPeersRepeater.ItemsSource = null;
            if (ActiveViewersRepeater != null) ActiveViewersRepeater.ItemsSource = null;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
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
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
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
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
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
                ("4K (35 Mbps)", StreamQualityPreference.Locked4K),
                ("1440p High (24 Mbps)", StreamQualityPreference.Locked1440pHigh),
                ("1440p Balanced (16 Mbps)", StreamQualityPreference.Locked1440pBalanced),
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

            if (card.LocalVirtualMediaId != Guid.Empty && ViewModel.TryGetCardGroup(card) is not { IsSeries: true })
            {
                var prepareItem = new MenuFlyoutItem
                {
                    Text = "Prepare Adaptive Copy…",
                    Icon = new FontIcon { Glyph = "\uE896" },
                    IsEnabled = !ViewModel.IsPreOptimizing
                };
                prepareItem.Click += (_, _) => _ = RunUiActionSafeAsync(() => ShowPreOptimizeDialogAsync(card));
                flyout.Items.Add(prepareItem);

                if (ViewModel.GetCachedProfileIds(card).Count > 0)
                {
                    var removeCacheItem = new MenuFlyoutItem
                    {
                        Text = "Remove Adaptive Copy",
                        Icon = new FontIcon { Glyph = "\uE75C" }
                    };
                    removeCacheItem.Click += (_, _) => _ = RunUiActionSafeAsync(async () =>
                    {
                        bool confirmed = await MediaFlyoutHelper.ConfirmDestructiveAsync(
                            XamlRoot,
                            "Remove Adaptive Copy?",
                            $"Delete cached pre-optimized copies for \"{card.DisplayMedia.Title}\"? Your original file will not be modified.",
                            "Delete Copy");
                        if (!confirmed) return;
                        await ViewModel.DeleteOptimizedCopyAsync(card);
                    });
                    flyout.Items.Add(removeCacheItem);
                }
            }

            var removeItem = new MenuFlyoutItem
            {
                Text = "Remove from Lumex Shares",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            removeItem.Click += (_, _) => _ = RunUiActionSafeAsync(async () =>
            {
                bool confirmed = await MediaFlyoutHelper.ConfirmDestructiveAsync(
                    XamlRoot,
                    "Remove from Lumex Shares?",
                    $"Stop sharing \"{card.DisplayMedia.Title}\" over Lumex? Files on disk will not be deleted.");
                if (!confirmed) return;
                await ViewModel.RemovePooledCardCommand.ExecuteAsync(card);
            });
            flyout.Items.Add(removeItem);
        }

        flyout.ShowAt(element, e.GetPosition(element));
    }

    private async System.Threading.Tasks.Task ShowPreOptimizeDialogAsync(PooledItemCardModel card)
    {
        var existing = new HashSet<string>(ViewModel.GetCachedProfileIds(card), StringComparer.OrdinalIgnoreCase);
        var duration = card.Entry.PrimaryItem.Duration;
        int sourceHeight = card.Entry.PrimaryItem.Height;

        var panel = new StackPanel { Spacing = 8, MinWidth = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = "Pre-build smooth streaming copies locally using Windows Media Foundation. Full Quality Direct always streams your untouched original file.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextStyle"]
        });

        var checkBoxes = new List<(CheckBox Box, AbrProfile Profile)>();
        var estimateText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextStyle"],
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        void UpdateEstimate()
        {
            var selected = checkBoxes.Where(x => x.Box.IsChecked == true).Select(x => x.Profile).ToList();
            long estBytes = LocalAdaptiveSegmentCache.EstimateBytes(duration, selected);
            var usage = ViewModel.GetAdaptiveCacheUsage();
            string text = $"Estimated disk usage: ~{LumexViewModel.FormatBytes(estBytes)}";
            if (usage != null && usage.CapBytes > 0 && usage.TotalBytes + estBytes > usage.CapBytes)
            {
                text += $" (exceeds {LumexViewModel.FormatBytes(usage.CapBytes)} cap)";
            }
            estimateText.Text = text;
        }

        foreach (var profile in AbrProfile.StandardLadder.Reverse())
        {
            bool tooHigh = sourceHeight > 0 && profile.MaxHeight > sourceHeight &&
                           !(sourceHeight < 480 && string.Equals(profile.Id, "480p", StringComparison.OrdinalIgnoreCase));
            string label = profile.Label;
            if (existing.Contains(profile.Id)) label += " (Cached)";
            else if (tooHigh) label += $" (Above {sourceHeight}p source)";

            var cb = new CheckBox
            {
                Content = label,
                IsEnabled = !tooHigh,
                IsChecked = !tooHigh && string.Equals(profile.Id, "1080p_bal", StringComparison.OrdinalIgnoreCase)
            };
            cb.Checked += (_, _) => UpdateEstimate();
            cb.Unchecked += (_, _) => UpdateEstimate();
            checkBoxes.Add((cb, profile));
            panel.Children.Add(cb);
        }

        panel.Children.Add(estimateText);
        UpdateEstimate();

        var dialog = new ContentDialog
        {
            Title = $"Prepare Adaptive Copy — {card.Title}",
            Content = panel,
            PrimaryButtonText = "Prepare Copy",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var chosen = checkBoxes.Where(x => x.Box.IsChecked == true && x.Box.IsEnabled).Select(x => x.Profile).ToList();
        if (chosen.Count == 0)
        {
            return;
        }

        _ = RunUiActionSafeAsync(() => ViewModel.PreOptimizeMediaAsync(card, chosen));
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
        System.ComponentModel.PropertyChangedEventHandler? pairPropHandler = null;
        try
        {
            static Microsoft.UI.Xaml.Media.Brush LookupBrush(string key, Microsoft.UI.Xaml.Media.Brush fallback) =>
                Application.Current?.Resources?.TryGetValue(key, out object? val) == true && val is Microsoft.UI.Xaml.Media.Brush b ? b : fallback;

            static Style? LookupStyle(string key) =>
                Application.Current?.Resources?.TryGetValue(key, out object? val) == true ? val as Style : null;

            static CornerRadius LookupCornerRadius(string key, double fallback) =>
                Application.Current?.Resources?.TryGetValue(key, out object? val) == true && val is CornerRadius cr
                    ? cr
                    : new CornerRadius(fallback);

            var cardBg = LookupBrush("CardBackgroundFillColorDefaultBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent));
            var statusBg = LookupBrush("CardBackgroundFillColorSecondaryBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent));
            var cardBorder = LookupBrush("CardStrokeColorDefaultBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray));
            var primaryFg = LookupBrush("TextFillColorPrimaryBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White));
            var subtleFg = LookupBrush("TextFillColorSecondaryBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray));
            var accentFg = LookupBrush("AccentFillColorDefaultBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.DodgerBlue));
            var successFg = LookupBrush("SystemFillColorSuccessBrush", accentFg);
            var errorFg = LookupBrush("SystemFillColorCriticalBrush", new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed));
            var controlRadius = LookupCornerRadius("ControlCornerRadius", 4);
            var overlayRadius = LookupCornerRadius("OverlayCornerRadius", 8);
            var monoFont = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
            var bodyFont = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Variable Text");

            var intro = new TextBlock
            {
                Text = "Pair two PCs once to share videos privately. Generate a code on one PC and enter it on the other.",
                Style = LookupStyle("CaptionTextStyle"),
                Foreground = subtleFg,
                TextWrapping = TextWrapping.Wrap
            };

            var codeDisplay = new TextBox
            {
                IsReadOnly = true,
                PlaceholderText = "Code appears here",
                Text = ViewModel.ActiveInviteCode,
                Height = 32,
                MinHeight = 32,
                CornerRadius = controlRadius,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(codeDisplay, "Generated invite code");

            var copyBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE8C8", FontSize = 14, Foreground = primaryFg },
                Width = 34,
                Height = 32,
                MinHeight = 32,
                Padding = new Thickness(0),
                CornerRadius = controlRadius,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !string.IsNullOrWhiteSpace(ViewModel.ActiveInviteCode),
                Style = LookupStyle("DefaultButtonStyle")
            };
            ToolTipService.SetToolTip(copyBtn, "Copy invite code");
            AutomationProperties.SetName(copyBtn, "Copy invite code");
            copyBtn.Click += async (_, _) =>
            {
                string code = codeDisplay.Text?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(code)) return;
                try
                {
                    var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    pkg.SetText(code);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                    copyBtn.Content = new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = successFg };
                    await System.Threading.Tasks.Task.Delay(1500);
                    copyBtn.Content = new FontIcon { Glyph = "\uE8C8", FontSize = 14, Foreground = primaryFg };
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            };

            var codeRow = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(codeDisplay, 0);
            Grid.SetColumn(copyBtn, 1);
            codeRow.Children.Add(codeDisplay);
            codeRow.Children.Add(copyBtn);

            var joinInput = new TextBox
            {
                PlaceholderText = "e.g. A7K9P2QX",
                Text = ViewModel.JoinInviteCode,
                MaxLength = 8,
                Height = 32,
                MinHeight = 32,
                CornerRadius = controlRadius,
                CharacterCasing = CharacterCasing.Upper,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(joinInput, "8-character invite code from the other PC");

            var statusIcon = new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 14,
                Foreground = subtleFg,
                VerticalAlignment = VerticalAlignment.Center
            };
            var statusRing = new ProgressRing
            {
                Width = 14,
                Height = 14,
                IsActive = false,
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center
            };
            var statusLabel = new TextBlock
            {
                Style = LookupStyle("CaptionTextStyle"),
                Foreground = subtleFg,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetLiveSetting(statusLabel, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

            var statusRow = new Grid { ColumnSpacing = 8 };
            statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var iconHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(statusIcon);
            iconHost.Children.Add(statusRing);
            Grid.SetColumn(iconHost, 0);
            Grid.SetColumn(statusLabel, 1);
            statusRow.Children.Add(iconHost);
            statusRow.Children.Add(statusLabel);

            var statusBorder = new Border
            {
                Background = statusBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = controlRadius,
                Padding = new Thickness(12, 8, 12, 8),
                Child = statusRow
            };

            var generateBtn = new Button
            {
                Content = string.IsNullOrWhiteSpace(ViewModel.ActiveInviteCode) ? "Generate Code" : "Generate New Code",
                Height = 32,
                MinHeight = 32,
                CornerRadius = controlRadius,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = LookupStyle("AccentButtonStyle")
            };
            AutomationProperties.SetName(generateBtn, "Generate a one-time pairing invite code");

            var joinBtn = new Button
            {
                Content = "Pair Computer",
                Height = 32,
                MinHeight = 32,
                CornerRadius = controlRadius,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = !string.IsNullOrWhiteSpace(joinInput.Text),
                Style = LookupStyle("DefaultButtonStyle")
            };
            AutomationProperties.SetName(joinBtn, "Pair with another computer using the entered code");

            void ApplyInputTypography(TextBox box)
            {
                bool hasText = !string.IsNullOrEmpty(box.Text);
                box.FontFamily = hasText ? monoFont : bodyFont;
                box.CharacterSpacing = hasText ? 80 : 0;
                box.FontWeight = hasText ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }

            void SyncPairingUi()
            {
                string activeCode = ViewModel.ActiveInviteCode ?? string.Empty;
                codeDisplay.Text = activeCode;
                ApplyInputTypography(codeDisplay);
                ApplyInputTypography(joinInput);
                copyBtn.IsEnabled = !string.IsNullOrWhiteSpace(activeCode);
                generateBtn.Content = string.IsNullOrWhiteSpace(activeCode) ? "Generate Code" : "Generate New Code";
                joinBtn.IsEnabled = !string.IsNullOrWhiteSpace(joinInput.Text?.Trim());

                string status = ViewModel.PairingStatusText ?? string.Empty;
                bool isEmpty = string.IsNullOrWhiteSpace(status);
                statusBorder.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
                statusLabel.Text = status;

                bool isError = status.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) ||
                               status.StartsWith("Invite code not found", StringComparison.OrdinalIgnoreCase) ||
                               status.StartsWith("Pairing error", StringComparison.OrdinalIgnoreCase) ||
                               status.StartsWith("Enter a valid", StringComparison.OrdinalIgnoreCase);
                bool isSuccess = status.StartsWith("Paired with", StringComparison.OrdinalIgnoreCase);
                bool isWaiting = !isError && !isSuccess && !string.IsNullOrWhiteSpace(activeCode) &&
                                 status.Contains("Waiting", StringComparison.OrdinalIgnoreCase);

                statusRing.IsActive = isWaiting;
                statusRing.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;
                statusIcon.Visibility = isWaiting ? Visibility.Collapsed : Visibility.Visible;

                if (isError)
                {
                    statusIcon.Glyph = "\uEA39";
                    statusIcon.Foreground = errorFg;
                    statusLabel.Foreground = primaryFg;
                    statusBorder.BorderBrush = errorFg;
                }
                else if (isSuccess)
                {
                    statusIcon.Glyph = "\uE73E";
                    statusIcon.Foreground = successFg;
                    statusLabel.Foreground = primaryFg;
                    statusBorder.BorderBrush = successFg;
                }
                else
                {
                    statusIcon.Glyph = "\uE946";
                    statusIcon.Foreground = isWaiting ? accentFg : subtleFg;
                    statusLabel.Foreground = subtleFg;
                    statusBorder.BorderBrush = cardBorder;
                }
            }

            async System.Threading.Tasks.Task SubmitJoinAsync()
            {
                if (string.IsNullOrWhiteSpace(joinInput.Text?.Trim()) || !joinBtn.IsEnabled) return;
                try
                {
                    joinBtn.IsEnabled = false;
                    ViewModel.JoinInviteCode = joinInput.Text.Trim();
                    await ViewModel.AcceptPairingCodeCommand.ExecuteAsync(null);
                    if (string.IsNullOrEmpty(ViewModel.JoinInviteCode))
                    {
                        joinInput.Text = string.Empty;
                    }
                    SyncPairingUi();
                }
                catch (Exception ex)
                {
                    statusIcon.Glyph = "\uEA39";
                    statusIcon.Foreground = errorFg;
                    statusIcon.Visibility = Visibility.Visible;
                    statusRing.IsActive = false;
                    statusRing.Visibility = Visibility.Collapsed;
                    statusLabel.Text = ex.Message;
                    statusLabel.Foreground = primaryFg;
                    statusBorder.BorderBrush = errorFg;
                    statusBorder.Visibility = Visibility.Visible;
                }
                finally
                {
                    joinBtn.IsEnabled = !string.IsNullOrWhiteSpace(joinInput.Text?.Trim());
                }
            }

            joinInput.TextChanged += (_, _) =>
            {
                ApplyInputTypography(joinInput);
                joinBtn.IsEnabled = !string.IsNullOrWhiteSpace(joinInput.Text?.Trim());
            };
            joinInput.KeyDown += (_, keyArgs) =>
            {
                if (keyArgs.Key == Windows.System.VirtualKey.Enter)
                {
                    keyArgs.Handled = true;
                    _ = SubmitJoinAsync();
                }
            };

            // Live-update dialog text when background pairing polling completes on the Host (shows the matching 6-digit verification code).
            pairPropHandler = (_, args) =>
            {
                if (args.PropertyName is nameof(ViewModel.ActiveInviteCode) or nameof(ViewModel.PairingStatusText))
                {
                    DispatcherQueue?.TryEnqueue(SyncPairingUi);
                }
            };
            ViewModel.PropertyChanged += pairPropHandler;

            generateBtn.Click += async (_, _) =>
            {
                try
                {
                    generateBtn.IsEnabled = false;
                    await ViewModel.CreatePairingCodeCommand.ExecuteAsync(null);
                    SyncPairingUi();
                }
                catch (Exception ex)
                {
                    statusIcon.Glyph = "\uEA39";
                    statusIcon.Foreground = errorFg;
                    statusIcon.Visibility = Visibility.Visible;
                    statusRing.IsActive = false;
                    statusRing.Visibility = Visibility.Collapsed;
                    statusLabel.Text = ex.Message;
                    statusLabel.Foreground = primaryFg;
                    statusBorder.BorderBrush = errorFg;
                    statusBorder.Visibility = Visibility.Visible;
                }
                finally
                {
                    generateBtn.IsEnabled = true;
                }
            };

            joinBtn.Click += (_, _) => _ = SubmitJoinAsync();

            static Border BuildPairCard(
                string iconGlyph,
                string title,
                string description,
                FrameworkElement inputElement,
                FrameworkElement actionButton,
                Microsoft.UI.Xaml.Media.Brush bg,
                Microsoft.UI.Xaml.Media.Brush border,
                Microsoft.UI.Xaml.Media.Brush iconBrush,
                Microsoft.UI.Xaml.Media.Brush descBrush,
                CornerRadius radius,
                Style? titleStyle,
                Style? descStyle)
            {
                var cardGrid = new Grid { RowSpacing = 10 };
                cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                headerRow.Children.Add(new FontIcon { Glyph = iconGlyph, FontSize = 15, Foreground = iconBrush, VerticalAlignment = VerticalAlignment.Center });
                headerRow.Children.Add(new TextBlock { Text = title, Style = titleStyle, VerticalAlignment = VerticalAlignment.Center });

                var descBlock = new TextBlock
                {
                    Text = description,
                    Style = descStyle,
                    Foreground = descBrush,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Top
                };

                Grid.SetRow(headerRow, 0);
                Grid.SetRow(descBlock, 1);
                Grid.SetRow(inputElement, 2);
                Grid.SetRow(actionButton, 3);
                cardGrid.Children.Add(headerRow);
                cardGrid.Children.Add(descBlock);
                cardGrid.Children.Add(inputElement);
                cardGrid.Children.Add(actionButton);

                return new Border
                {
                    Background = bg,
                    BorderBrush = border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = radius,
                    Padding = new Thickness(16),
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Child = cardGrid
                };
            }

            var leftCard = BuildPairCard(
                "\uE8D7",
                "Share from this PC",
                "Create a one-time code and send it to your other PC.",
                codeRow,
                generateBtn,
                cardBg,
                cardBorder,
                accentFg,
                subtleFg,
                overlayRadius,
                LookupStyle("BodyStrongTextStyle"),
                LookupStyle("CaptionTextStyle"));

            var rightCard = BuildPairCard(
                "\uE71B",
                "Join another PC",
                "Enter the 8-character code shown on the other PC.",
                joinInput,
                joinBtn,
                cardBg,
                cardBorder,
                accentFg,
                subtleFg,
                overlayRadius,
                LookupStyle("BodyStrongTextStyle"),
                LookupStyle("CaptionTextStyle"));

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(leftCard, 0);
            Grid.SetColumn(rightCard, 1);
            grid.Children.Add(leftCard);
            grid.Children.Add(rightCard);

            var container = new StackPanel
            {
                Spacing = 14,
                MaxWidth = 572,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            container.Children.Add(intro);
            container.Children.Add(grid);
            container.Children.Add(statusBorder);

            SyncPairingUi();

            var dialog = new ContentDialog
            {
                Title = "Pair a Computer",
                Content = container,
                CloseButtonText = "Done",
                DefaultButton = ContentDialogButton.None,
                CornerRadius = overlayRadius,
                XamlRoot = XamlRoot
            };
            // Widen ContentDialog locally (never mutates Application.Current.Resources) so inputs have comfortable breathing room.
            dialog.Resources["ContentDialogMaxWidth"] = 620.0;

            await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
        finally
        {
            if (pairPropHandler != null)
            {
                ViewModel.PropertyChanged -= pairPropHandler;
            }
        }
    }
}
