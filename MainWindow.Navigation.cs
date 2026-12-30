using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Media.Playback;
using Windows.UI;
using WinRT.Interop;
namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private bool _isNavigating;
    public bool IsNavigating => _isNavigating;

    private Type? _streamingDetailsOriginPage;

    private Type? _streamingOriginPage;

    private readonly StreamingNavigationHierarchy _streamingHierarchy = new();

    internal int StreamingHierarchyDepth => _streamingHierarchy.HierarchyDepth;

    internal void MarkPendingRootNavigation() => _streamingHierarchy.MarkPendingRootNavigation();

    internal void ClearPendingRootNavigation() => _streamingHierarchy.ClearPendingRootReset();

    internal bool CanGoBackHierarchically
    {
        get
        {
            bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
            bool webViewCanGoBack = IsActiveStreamingWebViewCanGoBack();
            return _streamingHierarchy.CanGoBackHierarchically(isStreaming, webViewCanGoBack, ContentFrame?.CanGoBack ?? false);
        }
    }

    private bool IsActiveStreamingWebViewCanGoBack() =>
        ContentFrame?.Content is IStreamingWebViewPage streamingWebViewPage && streamingWebViewPage.CanGoBack;

    private static bool IsEmbeddedStreamingWebViewPageType(Type? pageType) =>
        pageType == typeof(StreamingTwitchPage) ||
        pageType == typeof(StreamingYouTubePage) ||
        pageType == typeof(StreamingNetflixPage) ||
        pageType == typeof(StreamingPrimeVideoPage);

    private bool _isProgrammaticSelection;
    public bool IsProgrammaticSelection => _isProgrammaticSelection;

    public void NavigateToYouTube(string? initialUrl = null) =>
        NavigateToEmbeddedStreamingPage(PageKeys.StreamYouTube, typeof(StreamingYouTubePage), initialUrl);

    public void NavigateToNetflix(string? initialUrl = null) =>
        NavigateToEmbeddedStreamingPage(PageKeys.StreamNetflix, typeof(StreamingNetflixPage), initialUrl);

    public void NavigateToPrimeVideo(string? initialUrl = null) =>
        NavigateToEmbeddedStreamingPage(PageKeys.StreamPrimeVideo, typeof(StreamingPrimeVideoPage), initialUrl);

    public void NavigateToTwitch(string? initialUrl = null) =>
        NavigateToEmbeddedStreamingPage(PageKeys.StreamTwitch, typeof(StreamingTwitchPage), initialUrl);

    private void NavigateToEmbeddedStreamingPage(string navTag, Type pageType, string? initialUrl)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            DoNavigate();
        }
        else
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, DoNavigate);
        }
        void DoNavigate()
        {
            try
            {
                _isNavigating = true;
                if (RootNavigationView?.MenuItems != null)
                {
                    NavigationViewItem? navigationViewItem = RootNavigationView.MenuItems
                        .OfType<NavigationViewItem>()
                        .FirstOrDefault(i => i.Tag?.ToString() == navTag);
                    if (navigationViewItem != null)
                    {
                        RootNavigationView.SelectedItem = navigationViewItem;
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _isNavigating = false;
            }
            NavigateTo(pageType, initialUrl);
        }
    }

    public void NavigateTo(Type pageType, object? parameter = null, bool isRootNavSwitch = false)
    {
        if (ContentFrame == null || _isNavigating)
        {
            LumiereDiagnosticsLogger.Log($"[MainWindow.NavigateTo] Aborted: ContentFrame==null({ContentFrame == null}) or _isNavigating({_isNavigating}) for {pageType.Name}");
            return;
        }
        if (NavigationService.IsStreamingSection(pageType))
        {
            StopActiveVideoPlayback();
        }
        bool isSamePage = ContentFrame.CurrentSourcePageType == pageType;
        bool shouldResetDeepSubPage = isSamePage &&
            parameter == null &&
            isRootNavSwitch &&
            _streamingHierarchy.HierarchyDepth > 0;
        if (isSamePage && parameter == null && !shouldResetDeepSubPage)
        {
            return;
        }
        try
        {
            _isNavigating = true;
            if (isRootNavSwitch)
            {
                _streamingHierarchy.MarkPendingRootNavigation();
                _streamingOriginPage = null;
                _streamingDetailsOriginPage = null;
            }
            else
            {
                if (pageType == typeof(StreamingDetailsPage) && ContentFrame.Content is VideoPage)
                {
                    _streamingDetailsOriginPage = typeof(VideoPage);
                }
                if (IsEmbeddedStreamingWebViewPageType(pageType) && ContentFrame.CurrentSourcePageType != null && !IsEmbeddedStreamingWebViewPageType(ContentFrame.CurrentSourcePageType))
                {
                    _streamingOriginPage = ContentFrame.CurrentSourcePageType;
                }
                else if (!IsEmbeddedStreamingWebViewPageType(pageType) && pageType != typeof(StreamingDetailsPage) && pageType != typeof(StreamingMusicDetailsPage))
                {
                    _streamingOriginPage = null;
                }
            }
            NavigationTransitionInfo infoOverride = Helpers.ThemeHelper.GetEntranceNavigationTransition();
            if (pageType == typeof(HomePage))
            {
                ContentFrame.BackStack.Clear();
                ContentFrame.ForwardStack.Clear();
                _streamingHierarchy.ResetToRoot(0);
            }
            Type? prevPageType = ContentFrame.CurrentSourcePageType;
            bool leavingStreamingWebView = IsEmbeddedStreamingWebViewPageType(prevPageType) && !IsEmbeddedStreamingWebViewPageType(pageType);
            if (leavingStreamingWebView)
            {
                // Cross-tab PiP policy: close active PiP only when entering Web mode or another WebView2 streaming tab.
                // Leaving to Home/Library keeps 1 active PiP alive; trigger Normal trim after leaving streaming tab.
            }
            bool switchingBetweenStreamingTabs = IsEmbeddedStreamingWebViewPageType(prevPageType) &&
                                                 IsEmbeddedStreamingWebViewPageType(pageType) &&
                                                 prevPageType != pageType;
            if (switchingBetweenStreamingTabs)
            {
                LumiereMediaPlayer.Pages.StreamingTwitchPage.CloseActivePipWindow();
                LumiereMediaPlayer.Pages.StreamingYouTubePage.CloseActivePipWindow();
            }
            if (pageType != typeof(VideoPage))
            {
                MediaItem? mediaItem = _playback?.CurrentTrack;
                if ((mediaItem == null || !mediaItem.IsVideo || _playback?.IsVideoPlayerActive != true) && FloatingVideoContainer != null)
                {
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
                if (!_isInitializingWindow && !leavingStreamingWebView)
                {
                    MemoryTrimHelper.TrimAsync(MemoryTrimTier.Light, delayMs: 300);
                }
            }
            LumiereDiagnosticsLogger.Log($"[MainWindow.NavigateTo] Navigating ContentFrame to {pageType.Name} with parameter '{parameter}'");
            bool navSuccess = ContentFrame.Navigate(pageType, parameter, infoOverride);
            if (navSuccess && leavingStreamingWebView && !_isInitializingWindow)
            {
                MemoryTrimHelper.TrimAsync(MemoryTrimTier.Normal, delayMs: 350);
            }
            if (navSuccess && App.Services != null)
            {
                AppServices.MemoryDiagnostics.CaptureSnapshotAsync($"Nav:{pageType.Name}", includeChildProcesses: false);
            }
            if (!navSuccess)
            {
                _streamingHierarchy.ClearPendingRootReset();
            }
            LumiereDiagnosticsLogger.Log($"[MainWindow.NavigateTo] ContentFrame.Navigate returned {navSuccess}");
        }
        catch (Exception ex)
        {
            _streamingHierarchy.ClearPendingRootReset();
            LumiereDiagnosticsLogger.Log($"[MainWindow.NavigateTo] Exception during navigate: {ex}");
            System.Diagnostics.Debug.WriteLine($"[MainWindow.NavigateTo] Exception during navigate: {ex}");
        }
        finally
        {
            _isNavigating = false;
            EnsureSelectedNavItemMatchesCurrentPage();
        }
    }

    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        VideoHoverPreview?.ClosePreview();
        if (ReferenceEquals(args.InvokedItemContainer, StreamingNavItem) &&
            _lastStreamingChildTapTick > 0 &&
            Environment.TickCount64 - _lastStreamingChildTapTick < 250)
        {
            return;
        }
        if (args.InvokedItemContainer != StreamingNavItem)
        {
            if (RootNavigationView != null && RootNavigationView.IsPaneOpen &&
                (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||
                 RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal ||
                 RootNavigationView.DisplayMode != NavigationViewDisplayMode.Expanded))
            {
                _isUserExpandedDrawer = false;
                _isStreamingUserExpandedPane = false;
                RootNavigationView.IsPaneOpen = false;
            }
        }
        if (!_isNavigating && !_isProgrammaticSelection)
        {
            if (args.IsSettingsInvoked || args.InvokedItemContainer == SettingsNavItem)
            {
                NavigateToSettingsPage();
            }
            else if (args.InvokedItemContainer is NavigationViewItem item)
            {
                NavigateForNavItem(item);
            }
        }
    }

    private void NavigateForNavItem(NavigationViewItem item)
    {
        string? text = item.Tag?.ToString();
        if (text == null)
        {
            return;
        }
        switch (text)
        {
            case "home":
                NavigateToHome();
                break;
            case "music":
                NavigateToMusicLibrary();
                break;
            case "videos":
                NavigateToVideos();
                break;
            case "playlists":
                NavigateToPlaylists();
                break;
            case "nowPlaying":
                NavigateToNowPlaying();
                break;
            case "settings":
                NavigateToSettingsPage();
                break;
            case "streaming":
                if (!RootNavigationView.IsPaneOpen)
                {
                    ShowStreamingCompactFlyout(toggleIfOpen: false);
                }
                else
                {
                    ToggleStreamingExpandedIdempotent();
                }
                break;
            case "streamMusic":
                NavigateToStreamingOption(typeof(StreamingMusicPage));
                break;
            case "streamMovies":
                NavigateToStreamingOption(typeof(StreamingMoviesPage));
                break;
            case "streamTvShows":
                NavigateToStreamingOption(typeof(StreamingTvShowsPage));
                break;
            case "streamYouTube":
                NavigateToStreamingOption(typeof(StreamingYouTubePage));
                break;
            case "streamTwitch":
                NavigateToStreamingOption(typeof(StreamingTwitchPage));
                break;
            case "streamNetflix":
                NavigateToStreamingOption(typeof(StreamingNetflixPage));
                break;
            case "streamPrimeVideo":
                NavigateToStreamingOption(typeof(StreamingPrimeVideoPage));
                break;
            case "streamSports":
                NavigateToStreamingOption(typeof(StreamingSportsPage));
                break;
            case "lumex":
                NavigateToLumex();
                break;
        }
    }

    private void NavigateToStreamingOption(Type pageType)
    {
        StopActiveVideoPlayback();
        StreamingCompactFlyout?.Hide();
        if (StreamingNavItem != null)
        {
            StreamingNavItem.IsExpanded = false;
        }
        NavigateTo(pageType, isRootNavSwitch: true);
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Collapsed;
        }
    }

    private void OnStreamMusicFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingMusicPage));

    private void OnStreamMoviesFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingMoviesPage));

    private void OnStreamTvShowsFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingTvShowsPage));

    private void OnStreamYouTubeFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingYouTubePage));

    private void OnStreamTwitchFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingTwitchPage));

    private void OnStreamNetflixFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingNetflixPage));

    private void OnStreamPrimeVideoFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingPrimeVideoPage));

    private void OnStreamSportsFlyoutClick(object sender, RoutedEventArgs e) =>
        NavigateToStreamingOption(typeof(StreamingSportsPage));

    private void OnStreamingNavItemTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideChildNavItem(dep, StreamingNavItem))
        {
            return;
        }

        if (RootNavigationView.IsPaneOpen)
        {
            if (e.OriginalSource is DependencyObject chevronDep &&
                IsInsideNamedElement(chevronDep, StreamingNavItem, "ExpandCollapseChevron"))
            {
                // Native ExpandCollapseChevron handles its own single IsExpanded toggle; consume this press
                // so neither ItemInvoked nor Tapped flips it back shut.
                _streamingHandledHitSeq = _streamingHitSeq;
                _streamingOpenPanePressSeq = 0;
                e.Handled = true;
                return;
            }

            ToggleStreamingExpandedIdempotent();
            e.Handled = true;
            return;
        }

        e.Handled = true;
        ShowStreamingCompactFlyout(toggleIfOpen: true);
    }

    private bool _streamingNavHitHandlersHooked;
    private uint? _streamingNavPressedPointerId;
    private bool _streamingFlyoutWasOpenOnPress;
    private bool _streamingOpenPaneExpandedOnPress;
    private long _streamingOpenPanePressSeq;
    private long _streamingFlyoutClosedTick;
    private double _streamingNavPressScrollOffset;
    private long _streamingHitSeq;
    private long _streamingHandledHitSeq;
    private bool _suppressDuplicateStreamingFlyoutInFrame;
    private bool _streamingFlyoutOpenedAfterClosing;
    private long _lastStreamingChildTapTick;
    private AutoSuggestBox? _cachedAutoSuggestBox;

    private static bool IsInsideNamedElement(DependencyObject? source, DependencyObject? stopAt, string elementName)
    {
        try
        {
            DependencyObject? current = source;
            while (current != null && !ReferenceEquals(current, stopAt))
            {
                if (current is FrameworkElement fe && string.Equals(fe.Name, elementName, StringComparison.Ordinal))
                {
                    return true;
                }
                current = VisualTreeHelper.GetParent(current);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    private void ToggleStreamingExpandedIdempotent()
    {
        if (StreamingNavItem == null)
        {
            return;
        }

        long activeSeq = _streamingHitSeq;
        if (_streamingOpenPanePressSeq == activeSeq && _streamingHandledHitSeq == activeSeq && activeSeq > 0)
        {
            return;
        }

        bool desiredExpanded = (_streamingOpenPanePressSeq == activeSeq && activeSeq > 0)
            ? !_streamingOpenPaneExpandedOnPress
            : !StreamingNavItem.IsExpanded;

        _streamingHandledHitSeq = activeSeq;
        _streamingOpenPanePressSeq = 0;
        StreamingNavItem.IsExpanded = desiredExpanded;
        SyncStreamingMenuItemsHostVisibility(desiredExpanded && RootNavigationView?.IsPaneOpen == true);

        long capturedSeq = activeSeq;
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (StreamingNavItem == null || RootNavigationView == null || !RootNavigationView.IsPaneOpen)
            {
                return;
            }
            if (_streamingHandledHitSeq == capturedSeq && StreamingNavItem.IsExpanded != desiredExpanded)
            {
                StreamingNavItem.IsExpanded = desiredExpanded;
            }
            if (desiredExpanded && StreamingNavItem.IsExpanded)
            {
                SyncStreamingMenuItemsHostVisibility(expanded: true);
            }
            else
            {
                SyncStreamingMenuItemsHostVisibility(expanded: false);
            }
        });
    }

    private void EnsureStreamingNavItemHitSurface()
    {
        if (StreamingNavItem == null)
        {
            return;
        }
        if (FindVisualChild<Grid>(StreamingNavItem, "NVIRootGrid") is Grid nviRoot &&
            nviRoot.Background == null)
        {
            nviRoot.Background = s_transparentNavBrush;
        }
        var presenter = FindVisualChild<Microsoft.UI.Xaml.Controls.Primitives.NavigationViewItemPresenter>(StreamingNavItem, "NavigationViewItemPresenter");
        if (presenter != null &&
            FindVisualChild<Grid>(presenter, "LayoutRoot") is Grid layoutRoot &&
            layoutRoot.Background == null)
        {
            layoutRoot.Background = s_transparentNavBrush;
        }
    }

    private void UpdateCollapsedRailSearchVisibility(bool? isPaneOpen = null)
    {
        if (RootNavigationView == null)
        {
            return;
        }

        _cachedAutoSuggestBox ??= AppSearchBox;
        bool paneIsOpen = isPaneOpen ?? RootNavigationView.IsPaneOpen;
        bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
        bool hideCollapsedSearch = isStreaming && !paneIsOpen;

        AutoSuggestBox? targetBox = hideCollapsedSearch ? null : _cachedAutoSuggestBox;
        if (!ReferenceEquals(RootNavigationView.AutoSuggestBox, targetBox))
        {
            RootNavigationView.AutoSuggestBox = targetBox;
        }

        if (_cachedAutoSuggestBox != null)
        {
            Visibility desiredBoxVis = (!hideCollapsedSearch && paneIsOpen) ? Visibility.Visible : Visibility.Collapsed;
            if (_cachedAutoSuggestBox.Visibility != desiredBoxVis)
            {
                _cachedAutoSuggestBox.Visibility = desiredBoxVis;
            }
        }

        DependencyObject searchRoot = (DependencyObject?)_paneRoot ?? RootNavigationView;
        Button? autoSuggestBtn = FindVisualChild<Button>(searchRoot, "PaneAutoSuggestButton");
        if (autoSuggestBtn != null)
        {
            Visibility btnVis = (hideCollapsedSearch || paneIsOpen) ? Visibility.Collapsed : Visibility.Visible;
            if (autoSuggestBtn.Visibility != btnVis)
            {
                autoSuggestBtn.Visibility = btnVis;
            }
        }

        FrameworkElement? autoSuggestArea = FindVisualChild<FrameworkElement>(searchRoot, "AutoSuggestArea");
        if (autoSuggestArea != null)
        {
            Visibility areaVis = hideCollapsedSearch ? Visibility.Collapsed : Visibility.Visible;
            if (autoSuggestArea.Visibility != areaVis)
            {
                autoSuggestArea.Visibility = areaVis;
            }
        }
    }

    private void HookStreamingNavItemHitHandlers()
    {
        if (_streamingNavHitHandlersHooked || StreamingNavItem == null)
        {
            return;
        }

        EnsureStreamingNavItemHitSurface();
        StreamingNavItem.Loaded -= OnStreamingNavItemLoadedForHitSurface;
        StreamingNavItem.Loaded += OnStreamingNavItemLoadedForHitSurface;

        // NavigationViewItem's internal presenter frequently marks pointer/tap events handled
        // or drops Tapped under small cursor drift; handledEventsToo ensures collapsed rail hits always register.
        StreamingNavItem.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OnStreamingNavItemHitPointerPressed),
            handledEventsToo: true);
        StreamingNavItem.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(OnStreamingNavItemHitPointerReleased),
            handledEventsToo: true);
        StreamingNavItem.AddHandler(
            UIElement.PointerCanceledEvent,
            new PointerEventHandler(OnStreamingNavItemHitPointerCanceled),
            handledEventsToo: true);
        _streamingNavHitHandlersHooked = true;
        if (RootNavigationView != null)
        {
            RootNavigationView.Expanding += (_, args) =>
            {
                if (ReferenceEquals(args.ExpandingItemContainer, StreamingNavItem) || ReferenceEquals(args.ExpandingItem, StreamingNavItem))
                {
                    SyncStreamingMenuItemsHostVisibility(expanded: RootNavigationView.IsPaneOpen);
                }
            };
            RootNavigationView.Collapsed += (_, args) =>
            {
                if (ReferenceEquals(args.CollapsedItemContainer, StreamingNavItem) || ReferenceEquals(args.CollapsedItem, StreamingNavItem))
                {
                    SyncStreamingMenuItemsHostVisibility(expanded: false);
                }
            };
        }
        StreamingNavItem.RegisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, (_, _) =>
        {
            bool expanded = RootNavigationView?.IsPaneOpen == true && StreamingNavItem.IsExpanded;
            SyncStreamingMenuItemsHostVisibility(expanded);
        });
        EnsureStreamingMenuItemsTapFallback();
    }

    private bool _streamingChildTapFallbackHooked;

    private void EnsureStreamingMenuItemsTapFallback()
    {
        if (_streamingChildTapFallbackHooked || StreamingNavItem == null)
        {
            return;
        }
        _streamingChildTapFallbackHooked = true;
        foreach (var childObj in StreamingNavItem.MenuItems)
        {
            if (childObj is NavigationViewItem childItem)
            {
                childItem.Tapped -= OnStreamingChildNavItemTapped;
                childItem.Tapped += OnStreamingChildNavItemTapped;
            }
        }
    }

    private void OnStreamingChildNavItemTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is NavigationViewItem childItem && !_isNavigating && !_isProgrammaticSelection)
        {
            _lastStreamingChildTapTick = Environment.TickCount64;
            e.Handled = true;
            NavigateForNavItem(childItem);
        }
    }

    private void SyncStreamingMenuItemsHostVisibility(bool expanded)
    {
        if (StreamingNavItem == null)
        {
            return;
        }
        var menuHost = FindVisualChild<Microsoft.UI.Xaml.Controls.ItemsRepeater>(
            StreamingNavItem,
            "NavigationViewItemMenuItemsHost");
        if (menuHost == null)
        {
            return;
        }

        if (expanded && StreamingNavItem.MenuItems.Count > 0)
        {
            if (menuHost.ItemsSource == null)
            {
                // Windows App SDK 2.7.2 leaves NavigationViewItemMenuItemsHost.ItemsSource null when
                // realizing an inline MenuItems child collection; bind directly and apply native nesting indent.
                menuHost.ItemsSource = StreamingNavItem.MenuItems;
                menuHost.Margin = new Thickness(24.0, 0.0, 0.0, 0.0);
                EnsureStreamingMenuItemsTapFallback();
            }
            if (menuHost.Visibility != Visibility.Visible)
            {
                menuHost.Visibility = Visibility.Visible;
            }
            menuHost.InvalidateMeasure();
            StreamingNavItem.InvalidateMeasure();
        }
        else
        {
            if (menuHost.Visibility != Visibility.Collapsed)
            {
                menuHost.Visibility = Visibility.Collapsed;
            }
            menuHost.InvalidateMeasure();
            StreamingNavItem.InvalidateMeasure();
        }
    }

    private void OnStreamingNavItemLoadedForHitSurface(object sender, RoutedEventArgs e)
    {
        EnsureStreamingNavItemHitSurface();
        SyncStreamingMenuItemsForPaneState(RootNavigationView?.IsPaneOpen == true);
    }

    private void OnStreamingCompactFlyoutClosed(object? sender, object? e)
    {
        _streamingFlyoutClosedTick = Environment.TickCount64;
        LumiereMediaPlayer.Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
    }

    private void OnStreamingNavItemHitPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (StreamingNavItem == null || RootNavigationView == null)
        {
            _streamingNavPressedPointerId = null;
            return;
        }

        if (e.OriginalSource is DependencyObject dep && IsInsideChildNavItem(dep, StreamingNavItem))
        {
            _streamingNavPressedPointerId = null;
            return;
        }

        Microsoft.UI.Input.PointerPoint point = e.GetCurrentPoint(StreamingNavItem);
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
            !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _streamingHitSeq++;
        _suppressDuplicateStreamingFlyoutInFrame = false;
        _streamingNavPressedPointerId = e.Pointer.PointerId;
        _streamingNavPressScrollOffset = _menuItemsScrollViewer?.VerticalOffset ?? 0.0;
        if (RootNavigationView.IsPaneOpen)
        {
            _streamingOpenPaneExpandedOnPress = StreamingNavItem.IsExpanded;
            _streamingOpenPanePressSeq = _streamingHitSeq;
            _streamingFlyoutWasOpenOnPress = false;
        }
        else
        {
            _streamingFlyoutWasOpenOnPress = StreamingCompactFlyout?.IsOpen == true;
        }
    }

    private void OnStreamingNavItemHitPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse &&
            _streamingNavPressedPointerId == e.Pointer.PointerId)
        {
            _streamingNavPressedPointerId = null;
            _streamingFlyoutWasOpenOnPress = false;
        }
    }

    private void OnStreamingNavItemHitPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        uint? pressedId = _streamingNavPressedPointerId;
        bool wasOpenOnPress = _streamingFlyoutWasOpenOnPress;
        double pressScrollOffset = _streamingNavPressScrollOffset;
        long pressSeq = _streamingHitSeq;
        _streamingNavPressedPointerId = null;
        _streamingFlyoutWasOpenOnPress = false;

        if (StreamingNavItem == null || RootNavigationView == null)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject dep && IsInsideChildNavItem(dep, StreamingNavItem))
        {
            return;
        }

        Microsoft.UI.Input.PointerPoint point = e.GetCurrentPoint(StreamingNavItem);
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
            point.Properties.PointerUpdateKind != Microsoft.UI.Input.PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }

        if (_menuItemsScrollViewer != null &&
            Math.Abs(_menuItemsScrollViewer.VerticalOffset - pressScrollOffset) > 2.0)
        {
            return;
        }

        const double hitSlop = 8.0;
        bool isInsideHitBounds = StreamingNavItem.ActualWidth <= 0.0 ||
                                 StreamingNavItem.ActualHeight <= 0.0 ||
                                 (point.Position.X >= -hitSlop &&
                                  point.Position.X <= StreamingNavItem.ActualWidth + hitSlop &&
                                  point.Position.Y >= -hitSlop &&
                                  point.Position.Y <= StreamingNavItem.ActualHeight + hitSlop);
        if (!isInsideHitBounds)
        {
            return;
        }

        if (RootNavigationView.IsPaneOpen)
        {
            bool onChevron = e.OriginalSource is DependencyObject chevronDep &&
                IsInsideNamedElement(chevronDep, StreamingNavItem, "ExpandCollapseChevron");
            if (onChevron)
            {
                _streamingHandledHitSeq = pressSeq;
                _streamingOpenPanePressSeq = 0;
            }
            else if (pressedId == e.Pointer.PointerId)
            {
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    if (_streamingHandledHitSeq != pressSeq &&
                        StreamingNavItem != null &&
                        RootNavigationView != null &&
                        RootNavigationView.IsPaneOpen)
                    {
                        ToggleStreamingExpandedIdempotent();
                    }
                });
            }
            return;
        }

        if (pressedId != e.Pointer.PointerId)
        {
            long elapsedSinceClose = Environment.TickCount64 - _streamingFlyoutClosedTick;
            if (StreamingCompactFlyout?.IsOpen == true ||
                (_streamingFlyoutClosedTick > 0 && elapsedSinceClose >= 0 && elapsedSinceClose < 300))
            {
                MarkStreamingFlyoutInteractionHandled();
                return;
            }

            // Recover clicks whose PointerPressed was lost across window focus/reactivation while the flyout is closed.
            pressSeq = ++_streamingHitSeq;
        }

        if (wasOpenOnPress)
        {
            if (StreamingCompactFlyout?.IsOpen == true)
            {
                MarkStreamingFlyoutInteractionHandled();
                StreamingCompactFlyout.Hide();
            }
            return;
        }

        // Defer fallback open past the current PointerReleased/Tapped/capture-release cycle so WinUI
        // never prematurely dismisses the popup while NavigationViewItem finishes pointer release.
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (StreamingNavItem != null && RootNavigationView != null && !RootNavigationView.IsPaneOpen && StreamingNavItem.IsExpanded)
            {
                StreamingNavItem.IsExpanded = false;
            }
            if (_streamingHandledHitSeq != pressSeq &&
                StreamingNavItem != null &&
                RootNavigationView != null &&
                !RootNavigationView.IsPaneOpen &&
                StreamingCompactFlyout?.IsOpen != true)
            {
                _suppressDuplicateStreamingFlyoutInFrame = false;
                ShowStreamingCompactFlyout(toggleIfOpen: false);
            }
        });
    }

    private void MarkStreamingFlyoutInteractionHandled()
    {
        _streamingHandledHitSeq = _streamingHitSeq;
        _suppressDuplicateStreamingFlyoutInFrame = true;
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            _suppressDuplicateStreamingFlyoutInFrame = false;
        });
    }

    private void ShowStreamingCompactFlyout(bool toggleIfOpen)
    {
        if (StreamingCompactFlyout == null || StreamingNavItem == null || _suppressDuplicateStreamingFlyoutInFrame)
        {
            return;
        }
        UpdateStreamingFlyoutSelection();
        if (StreamingCompactFlyout.IsOpen)
        {
            if (toggleIfOpen)
            {
                MarkStreamingFlyoutInteractionHandled();
                StreamingCompactFlyout.Hide();
            }
            return;
        }

        _streamingFlyoutOpenedAfterClosing = true;
        MarkStreamingFlyoutInteractionHandled();
        EnsureMenuItemsHostResolved();
        FrameworkElement placementTarget = StreamingNavItem;
        if (_menuItemsHost != null &&
            _menuItemsHost.ActualWidth > 0.0 &&
            _menuItemsHost.ActualHeight > 0.0 &&
            ReferenceEquals(_menuItemsHost.XamlRoot, StreamingNavItem.XamlRoot))
        {
            // Anchor to the visible ScrollViewer if a short window scrolls Home above the fold;
            // otherwise anchor directly to MenuItemsHost so the flyout aligns starting from Home.
            bool hostScrolledTopOutOfView = _menuItemsScrollViewer != null &&
                                            _menuItemsScrollViewer.VerticalOffset > 1.0 &&
                                            ReferenceEquals(_menuItemsScrollViewer.XamlRoot, StreamingNavItem.XamlRoot);
            placementTarget = hostScrolledTopOutOfView
                ? (FrameworkElement)_menuItemsScrollViewer!
                : _menuItemsHost;
        }

        var showOptions = new FlyoutShowOptions
        {
            Placement = FlyoutPlacementMode.RightEdgeAlignedTop
        };

        try
        {
            StreamingCompactFlyout.ShowAt(placementTarget, showOptions);
        }
        catch (ArgumentException) when (!ReferenceEquals(placementTarget, StreamingNavItem))
        {
            try
            {
                StreamingCompactFlyout.ShowAt(StreamingNavItem, showOptions);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        catch (Exception) when (!ReferenceEquals(placementTarget, StreamingNavItem))
        {
            try
            {
                StreamingCompactFlyout.ShowAt(StreamingNavItem, showOptions);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void OnStreamingCompactFlyoutOpening(object? sender, object? e)
    {
        if (StreamingCompactFlyout != null)
        {
            ThemeHelper.ApplySystemBackdropToFlyout(StreamingCompactFlyout);
            ThemeHelper.UpdateFlyoutPresenterInstance(StreamingCompactFlyout);
        }
        UpdateStreamingFlyoutSelection();
        LumiereMediaPlayer.Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
    }

    private void OnStreamingCompactFlyoutOpened(object? sender, object? e)
    {
        if (StreamingCompactFlyout != null)
        {
            ThemeHelper.ApplySystemBackdropToFlyout(StreamingCompactFlyout);
            ThemeHelper.UpdateFlyoutPresenterInstance(StreamingCompactFlyout);
            UpdateStreamingFlyoutSelection();
            LumiereMediaPlayer.Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
            StreamingCompactFlyout.DispatcherQueue?.TryEnqueue(() =>
            {
                try
                {
                    ThemeHelper.ApplySystemBackdropToFlyout(StreamingCompactFlyout);
                    ThemeHelper.UpdateFlyoutPresenterInstance(StreamingCompactFlyout);
                    UpdateStreamingFlyoutSelection();
                    LumiereMediaPlayer.Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        }
        // Hover animations removed per user request: buttons keep static Fluent pointer-over visuals only.
    }

    private void UpdateStreamingFlyoutSelection()
    {
        Type? current = ContentFrame?.CurrentSourcePageType;
        object? obj = ContentFrame?.Content;
        bool flag = current == typeof(StreamingMusicPage) || obj is StreamingMusicPage || current == typeof(StreamingMusicDetailsPage) || obj is StreamingMusicDetailsPage || string.Equals(_currentActiveNavTag, "streamMusic", StringComparison.OrdinalIgnoreCase);
        bool flag2 = current == typeof(StreamingMoviesPage) || obj is StreamingMoviesPage || string.Equals(_currentActiveNavTag, "streamMovies", StringComparison.OrdinalIgnoreCase);
        bool flag3 = current == typeof(StreamingTvShowsPage) || obj is StreamingTvShowsPage || string.Equals(_currentActiveNavTag, "streamTvShows", StringComparison.OrdinalIgnoreCase);
        bool flag4 = current == typeof(StreamingYouTubePage) || obj is StreamingYouTubePage || string.Equals(_currentActiveNavTag, "streamYouTube", StringComparison.OrdinalIgnoreCase);
        bool flag5 = current == typeof(StreamingTwitchPage) || obj is StreamingTwitchPage || string.Equals(_currentActiveNavTag, "streamTwitch", StringComparison.OrdinalIgnoreCase);
        bool isNetflix = current == typeof(StreamingNetflixPage) || obj is StreamingNetflixPage || string.Equals(_currentActiveNavTag, "streamNetflix", StringComparison.OrdinalIgnoreCase);
        bool isPrimeVideo = current == typeof(StreamingPrimeVideoPage) || obj is StreamingPrimeVideoPage || string.Equals(_currentActiveNavTag, "streamPrimeVideo", StringComparison.OrdinalIgnoreCase);
        bool flag6 = current == typeof(StreamingSportsPage) || obj is StreamingSportsPage || string.Equals(_currentActiveNavTag, "streamSports", StringComparison.OrdinalIgnoreCase);
        Brush navAccentBrush = GetNavAccentBrush();
        Brush navNeutralBrush = GetNavNeutralBrush();
        Brush youTubeBrandBrush = GetYouTubeBrandBrush();
        Brush twitchBrandBrush = GetTwitchBrandBrush();
        Brush netflixBrandBrush = GetNetflixBrandBrush();
        Brush primeVideoBrandBrush = GetPrimeVideoBrandBrush();
        Color color = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default;
        ElementTheme effectiveElementTheme = ThemeHelper.GetEffectiveElementTheme();
        SolidColorBrush solidColorBrush = (ThemeHelper.ResolveIsLight(effectiveElementTheme) ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(32, color.R, color.G, color.B)) : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(48, color.R, color.G, color.B)));
        SolidColorBrush solidColorBrush2 = new SolidColorBrush(Colors.Transparent);
        if (FlyoutStreamMusicBtn != null)
        {
            FlyoutStreamMusicBtn.Background = (flag ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamMoviesBtn != null)
        {
            FlyoutStreamMoviesBtn.Background = (flag2 ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamTvShowsBtn != null)
        {
            FlyoutStreamTvShowsBtn.Background = (flag3 ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamYouTubeBtn != null)
        {
            FlyoutStreamYouTubeBtn.Background = (flag4 ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamTwitchBtn != null)
        {
            FlyoutStreamTwitchBtn.Background = (flag5 ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamNetflixBtn != null)
        {
            FlyoutStreamNetflixBtn.Background = (isNetflix ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamPrimeVideoBtn != null)
        {
            FlyoutStreamPrimeVideoBtn.Background = (isPrimeVideo ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutStreamSportsBtn != null)
        {
            FlyoutStreamSportsBtn.Background = (flag6 ? solidColorBrush : solidColorBrush2);
        }
        if (FlyoutMusicIndicator != null)
        {
            FlyoutMusicIndicator.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutMusicIndicator.Fill = navAccentBrush;
        }
        if (FlyoutMusicText != null)
        {
            FlyoutMusicText.Foreground = (flag ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutMusicNavIcon != null)
        {
            FlyoutMusicNavIcon.Glyph = (flag ? "\uec4f" : "\ue8d6");
            FlyoutMusicNavIcon.Foreground = (flag ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutMoviesIndicator != null)
        {
            FlyoutMoviesIndicator.Visibility = ((!flag2) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutMoviesIndicator.Fill = navAccentBrush;
        }
        if (FlyoutMoviesText != null)
        {
            FlyoutMoviesText.Foreground = (flag2 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutMoviesNavIcon != null)
        {
            FlyoutMoviesNavIcon.Glyph = "\ue8b2";
            FlyoutMoviesNavIcon.Foreground = (flag2 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutTvShowsIndicator != null)
        {
            FlyoutTvShowsIndicator.Visibility = ((!flag3) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutTvShowsIndicator.Fill = navAccentBrush;
        }
        if (FlyoutTvShowsText != null)
        {
            FlyoutTvShowsText.Foreground = (flag3 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutTvShowsNavIcon != null)
        {
            FlyoutTvShowsNavIcon.Glyph = (flag3 ? "\uec77" : "\ue7f4");
            FlyoutTvShowsNavIcon.Foreground = (flag3 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutYouTubeIndicator != null)
        {
            FlyoutYouTubeIndicator.Visibility = ((!flag4) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutYouTubeIndicator.Fill = navAccentBrush;
        }
        if (FlyoutYouTubeText != null)
        {
            FlyoutYouTubeText.Foreground = (flag4 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutYouTubeNavIcon != null)
        {
            FlyoutYouTubeNavIcon.Glyph = (flag4 ? "\uea0c" : "\ue714");
            FlyoutYouTubeNavIcon.Foreground = youTubeBrandBrush;
        }
        if (FlyoutTwitchIndicator != null)
        {
            FlyoutTwitchIndicator.Visibility = ((!flag5) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutTwitchIndicator.Fill = navAccentBrush;
        }
        if (FlyoutTwitchText != null)
        {
            FlyoutTwitchText.Foreground = (flag5 ? navAccentBrush : navNeutralBrush);
        }
        ApplyTwitchNavIcons(flag5, twitchBrandBrush, includeStreamNavIcon: false);
        if (FlyoutNetflixIndicator != null)
        {
            FlyoutNetflixIndicator.Visibility = ((!isNetflix) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutNetflixIndicator.Fill = navAccentBrush;
        }
        if (FlyoutNetflixText != null)
        {
            FlyoutNetflixText.Foreground = (isNetflix ? navAccentBrush : navNeutralBrush);
        }
        ApplyNetflixNavIcons(isNetflix, netflixBrandBrush, includeStreamNavIcon: false);
        if (FlyoutPrimeVideoIndicator != null)
        {
            FlyoutPrimeVideoIndicator.Visibility = ((!isPrimeVideo) ? Visibility.Collapsed : Visibility.Visible);
            FlyoutPrimeVideoIndicator.Fill = navAccentBrush;
        }
        if (FlyoutPrimeVideoText != null)
        {
            FlyoutPrimeVideoText.Foreground = (isPrimeVideo ? navAccentBrush : navNeutralBrush);
        }
        ApplyPrimeVideoNavIcons(isPrimeVideo, primeVideoBrandBrush, includeStreamNavIcon: false);
        if (FlyoutSportsIndicator != null)
        {
            FlyoutSportsIndicator.Visibility = (current == typeof(StreamingSportsPage)) || flag6 ? Visibility.Visible : Visibility.Collapsed;
            FlyoutSportsIndicator.Fill = navAccentBrush;
        }
        if (FlyoutSportsText != null)
        {
            FlyoutSportsText.Foreground = (flag6 ? navAccentBrush : navNeutralBrush);
        }
        if (FlyoutSportsNavIcon != null)
        {
            FlyoutSportsNavIcon.Glyph = "\uf131";
            FlyoutSportsNavIcon.Foreground = (flag6 ? navAccentBrush : navNeutralBrush);
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
    }

    public void NavigateToSettingsPage(string? target = null)
    {
        try
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                SetFullScreenMode(isFullScreen: false);
            }
            AppWindow appWindow2 = AppWindow;
            if (((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode)
            {
                TogglePipMode();
            }
            ClearUpdateNotification();
            SafeSetSelectedItem(SettingsNavItem);
            NavigateTo(typeof(SettingsPage), target, isRootNavSwitch: true);
        }
        catch (Exception)
        {
        }
    }

    private void NavigateToHome()
    {
        NavigateTo(typeof(HomePage), isRootNavSwitch: true);
    }

    private void NavigateToMusicLibrary()
    {
        NavigateTo(typeof(MusicLibraryPage), isRootNavSwitch: true);
    }

    private void NavigateToVideos()
    {
        NavigateTo(typeof(VideoPage), isRootNavSwitch: true);
    }

    private void NavigateToPlaylists()
    {
        NavigateTo(typeof(PlaylistsPage), isRootNavSwitch: true);
    }

    private void NavigateToNowPlaying()
    {
        NavigateTo(typeof(NowPlayingPage), isRootNavSwitch: true);
    }

    private void NavigateToLumex()
    {
        NavigateTo(typeof(LumexPage), isRootNavSwitch: true);
    }

    private void NavigateForTrack(MediaItem track)
    {
        Type currentSourcePageType = ContentFrame.CurrentSourcePageType;
        bool flag = currentSourcePageType == typeof(NowPlayingPage) || currentSourcePageType == typeof(VideoPage);
        if (track.IsVideo)
        {
            _playback.IsVideoPlayerActive = true;
            if (AppServices.VideoViewModel.CurrentVideo != track)
            {
                AppServices.VideoViewModel.CurrentVideo = track;
            }
            AppServices.VideoViewModel.ShowNoSourceOverlay = false;
            _isNavigating = true;
            try
            {
                SafeSetSelectedItem(FindNavItem("videos"));
            }
            finally
            {
                _isNavigating = false;
            }
            if (ContentFrame.CurrentSourcePageType != typeof(VideoPage))
            {
                NavigateTo(typeof(VideoPage));
            }
            else
            {
                SyncFloatingVideoPlayer(force: true);
            }
            return;
        }
        _playback.IsVideoPlayerActive = false;
        if (flag)
        {
            _isNavigating = true;
            try
            {
                SafeSetSelectedItem(NowPlayingNavItem);
            }
            finally
            {
                _isNavigating = false;
            }
            NavigateTo(typeof(NowPlayingPage));
        }
    }

    private void SafeSetSelectedItem(object? item)
    {
        if (item == null)
        {
            return;
        }

        _isProgrammaticSelection = true;
        var navService = AppServices.Navigation as NavigationService;
        if (navService != null)
        {
            navService.IsProgrammaticSelection = true;
        }

        try
        {
            if (item is NavigationViewItem target)
            {
                NavigationViewItem navigationViewItem = FindParentNavItem(RootNavigationView.MenuItems, target);
                if (navigationViewItem != null)
                {
                    if (RootNavigationView.IsPaneOpen)
                    {
                        if (!navigationViewItem.IsExpanded)
                        {
                            navigationViewItem.IsExpanded = true;
                        }
                    }
                    else
                    {
                        navigationViewItem.IsExpanded = false;
                        StreamingCompactFlyout?.Hide();
                    }
                }
            }
            object obj = item;
            if (item is NavigationViewItem target2 &&
                (!RootNavigationView.IsPaneOpen ||
                 (target2.Tag?.ToString()?.StartsWith("stream", StringComparison.OrdinalIgnoreCase) == true &&
                  !ReferenceEquals(target2, StreamingNavItem))))
            {
                NavigationViewItem? navigationViewItem2 = FindParentNavItem(RootNavigationView.MenuItems, target2);
                if (navigationViewItem2 != null)
                {
                    obj = navigationViewItem2;
                }
                else if (target2.Tag?.ToString()?.StartsWith("stream", StringComparison.OrdinalIgnoreCase) == true && StreamingNavItem != null)
                {
                    obj = StreamingNavItem;
                }
            }
            if (StreamingNavItem != null)
            {
                bool keepStreamingSelectable = ReferenceEquals(obj, StreamingNavItem) ||
                    NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
                StreamingNavItem.SelectsOnInvoked = keepStreamingSelectable;
            }
            if (RootNavigationView.SelectedItem != obj)
            {
                try
                {
                    RootNavigationView.SelectedItem = obj;
                }
                catch (Exception)
                {
                }
            }
            foreach (var navItem in EnumerateAllNavigationViewItems())
            {
                bool shouldBeSelected = ReferenceEquals(navItem, obj);
                if (navItem.IsSelected != shouldBeSelected)
                {
                    navItem.IsSelected = shouldBeSelected;
                }
            }
            SyncNavigationSelectionIndicators();
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SyncNavigationSelectionIndicators);
            UpdateNavigationRailItemPills();
            if (item is NavigationViewItem { Tag: not null } navigationViewItem3)
            {
                UpdateNavIconsState(navigationViewItem3.Tag.ToString());
            }
            else if (obj is NavigationViewItem { Tag: not null } navigationViewItem4)
            {
                UpdateNavIconsState(navigationViewItem4.Tag.ToString());
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            if (navService != null)
            {
                navService.IsProgrammaticSelection = false;
            }
            _isProgrammaticSelection = false;
        }
    }

    private NavigationViewItem? ResolveExpectedNavItemForCurrentPage()
    {
        object? content = ContentFrame?.Content;
        Type? pageType = ContentFrame?.CurrentSourcePageType;
        if (content is HomePage || pageType == typeof(HomePage)) return FindNavItem("home");
        if (content is MusicLibraryPage || pageType == typeof(MusicLibraryPage)) return FindNavItem("music");
        if (content is VideoPage || pageType == typeof(VideoPage)) return FindNavItem("videos");
        if (content is PlaylistsPage || pageType == typeof(PlaylistsPage)) return FindNavItem("playlists");
        if (content is NowPlayingPage || pageType == typeof(NowPlayingPage)) return NowPlayingNavItem;
        if (content is SettingsPage || pageType == typeof(SettingsPage)) return SettingsNavItem;
        if (content is LumexPage || content is LumexSettingsPage || pageType == typeof(LumexPage) || pageType == typeof(LumexSettingsPage)) return FindNavItem("lumex");
        if (NavigationService.IsStreamingSection(pageType, content)) return StreamingNavItem;
        return null;
    }

    internal void EnsureSelectedNavItemMatchesCurrentPage()
    {
        if (RootNavigationView == null || _isProgrammaticSelection)
        {
            return;
        }
        NavigationViewItem? expected = ResolveExpectedNavItemForCurrentPage();
        if (expected != null && (!ReferenceEquals(RootNavigationView.SelectedItem, expected) || !expected.IsSelected))
        {
            SafeSetSelectedItem(expected);
            return;
        }
        SyncNavigationSelectionIndicators();
    }

    internal void SyncNavigationSelectionIndicators()
    {
        if (RootNavigationView == null)
        {
            return;
        }

        object? selectedContainer = RootNavigationView.SelectedItem;
        foreach (var navItem in EnumerateAllNavigationViewItems())
        {
            bool isSelected = selectedContainer != null
                ? ReferenceEquals(navItem, selectedContainer)
                : navItem.IsSelected;

            if (navItem.IsSelected != isSelected)
            {
                navItem.IsSelected = isSelected;
            }

            var presenter = FindVisualChild<NavigationViewItemPresenter>(navItem, "NavigationViewItemPresenter");
            FrameworkElement? indicator =
                (presenter != null ? FindVisualChild<FrameworkElement>(presenter, "SelectionIndicator") : null)
                ?? FindVisualChild<FrameworkElement>(navItem, "SelectionIndicator");
            if (indicator == null)
            {
                continue;
            }

            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(indicator);
                if (isSelected)
                {
                    indicator.Visibility = Visibility.Visible;
                    indicator.Opacity = 1.0;
                    if (visual != null)
                    {
                        try { visual.StopAnimation("Opacity"); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        visual.Opacity = 1.0f;
                    }
                }
                else
                {
                    if (visual != null)
                    {
                        try { visual.StopAnimation("Opacity"); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        visual.Opacity = 0.0f;
                    }
                    indicator.Opacity = 0.0;
                    indicator.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private NavigationViewItem? FindParentNavItem(IList<object> items, NavigationViewItem target)
    {
        foreach (NavigationViewItem item in items.OfType<NavigationViewItem>())
        {
            IList<object> children = GetEffectiveNavChildItems(item);
            if (children.Contains(target))
            {
                return item;
            }
            NavigationViewItem navigationViewItem = FindParentNavItem(children, target);
            if (navigationViewItem != null)
            {
                return navigationViewItem;
            }
        }
        return null;
    }

    private NavigationViewItem? FindNavItem(string tag)
    {
        return FindNavItemRecursive(RootNavigationView.MenuItems, tag);
    }

    private NavigationViewItem? FindNavItemRecursive(IList<object> items, string tag)
    {
        foreach (NavigationViewItem item in items.OfType<NavigationViewItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                return item;
            }
            NavigationViewItem navigationViewItem = FindNavItemRecursive(GetEffectiveNavChildItems(item), tag);
            if (navigationViewItem != null)
            {
                return navigationViewItem;
            }
        }
        return null;
    }

    public void NavigateBack()
    {
        if (_isNavigating || _isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen)
        {
            return;
        }

        AppWindow appWindow = AppWindow;
        bool isFullScreen = _isStreamingFullScreen ||
                            ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) ||
                            _expectedPresenterKind == AppWindowPresenterKind.FullScreen ||
                            CurrentPresentationMode == PresentationMode.Fullscreen ||
                            IsFullscreenVideoActive ||
                            (FullscreenVideoContainer != null && FullscreenVideoContainer.Visibility == Visibility.Visible);

        if (isFullScreen)
        {
            SetFullScreenMode(isFullScreen: false);
            return;
        }

        if (ContentFrame.Content is IStreamingWebViewPage { CanGoBack: not false } streamingWebViewPage)
        {
            streamingWebViewPage.GoBack();
            return;
        }

        bool isStreaming = NavigationService.IsStreamingSection(ContentFrame.CurrentSourcePageType, ContentFrame.Content);
        if (isStreaming && _streamingHierarchy.HierarchyDepth <= 0)
        {
            // Keep hierarchical navigation bounded at the Streaming hub root unless recovering a deep origin without a BackStack entry.
            if (ContentFrame.Content is StreamingDetailsPage detailsWithoutStack && _streamingDetailsOriginPage != null)
            {
                Type origin = _streamingDetailsOriginPage;
                _streamingDetailsOriginPage = null;
                NavigateTo(origin, isRootNavSwitch: true);
            }
            else if (ContentFrame.Content is StreamingMusicDetailsPage)
            {
                NavigateTo(typeof(StreamingMusicPage), isRootNavSwitch: true);
            }
            else if (ContentFrame.Content is IStreamingWebViewPage && _streamingOriginPage != null)
            {
                Type origin = _streamingOriginPage;
                _streamingOriginPage = null;
                NavigateTo(origin, isRootNavSwitch: true);
            }
            return;
        }

        if (ContentFrame.CanGoBack)
        {
            _isNavigating = true;
            try
            {
                ContentFrame.GoBack();
                return;
            }
            catch (Exception)
            {
                return;
            }
            finally
            {
                _isNavigating = false;
            }
        }
        if (ContentFrame.Content is StreamingDetailsPage streamingDetailsPage)
        {
            if (_streamingDetailsOriginPage != null)
            {
                Type streamingDetailsOriginPage = _streamingDetailsOriginPage;
                _streamingDetailsOriginPage = null;
                NavigateTo(streamingDetailsOriginPage, isRootNavSwitch: true);
            }
            else if (string.Equals(streamingDetailsPage.CurrentTitleType, "tv_series", StringComparison.OrdinalIgnoreCase) || string.Equals(streamingDetailsPage.CurrentTitleType, "tv_miniseries", StringComparison.OrdinalIgnoreCase) || string.Equals(streamingDetailsPage.CurrentTitleType, "tv", StringComparison.OrdinalIgnoreCase))
            {
                NavigateTo(typeof(StreamingTvShowsPage), isRootNavSwitch: true);
            }
            else
            {
                NavigateTo(typeof(StreamingMoviesPage), isRootNavSwitch: true);
            }
        }
        else if (ContentFrame.Content is StreamingMusicDetailsPage)
        {
            NavigateTo(typeof(StreamingMusicPage), isRootNavSwitch: true);
        }
        else if (ContentFrame.Content is IStreamingWebViewPage)
        {
            if (_streamingOriginPage != null)
            {
                Type streamingOriginPage = _streamingOriginPage;
                _streamingOriginPage = null;
                NavigateTo(streamingOriginPage, isRootNavSwitch: true);
            }
        }
        else if (!(ContentFrame.Content is HomePage))
        {
            NavigateToHome();
        }
    }

    public void NavigateForward()
    {
        if (ContentFrame.CanGoForward)
        {
            try
            {
                ContentFrame.GoForward();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Returns true only when the NavigationView back button should be displayed for hierarchical (n+1)
    /// streaming sub-pages, active WebView history, or active video playback, avoiding top-level peer switches
    /// and never stacking a Back row above the expanded Left pane's brand header.
    /// </summary>
    internal bool ShouldShowNavigationBackButton()
    {
        if (ContentFrame == null)
        {
            return false;
        }

        AppWindow? appWindow = AppWindow;
        bool isFullScreenPresenter = appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        bool isFs = _isStreamingFullScreen ||
                    IsFullscreenVideoActive ||
                    (isFullScreenPresenter && ContentFrame.Content is IStreamingWebViewPage);
        bool isVideo = ContentFrame.Content is VideoPage && ((_playback?.CurrentTrack)?.IsVideo ?? false);
        bool isStreaming = NavigationService.IsStreamingSection(ContentFrame.CurrentSourcePageType, ContentFrame.Content);
        bool webViewCanGoBack = IsActiveStreamingWebViewCanGoBack();
        bool isExpandedLeftPane = RootNavigationView?.PaneDisplayMode == NavigationViewPaneDisplayMode.Left && RootNavigationView.IsPaneOpen;

        if (_streamingHierarchy.ShouldShowBackButton(isFs, isVideo, isStreaming, webViewCanGoBack, isExpandedLeftPane))
        {
            return true;
        }

        // Preserve visibility if entered directly into a details sub-page with explicit origin recovery.
        if (NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(
                isFullscreen: isFs,
                isExpandedLeftPane: isExpandedLeftPane,
                isDetailsPage: ContentFrame.Content is StreamingDetailsPage,
                hasOriginPage: _streamingDetailsOriginPage != null))
        {
            return true;
        }

        return false;
    }

    public void UpdateBackButtonState()
    {
        if (RootNavigationView == null || ContentFrame == null)
        {
            return;
        }

        bool isStreaming = NavigationService.IsStreamingSection(ContentFrame.CurrentSourcePageType, ContentFrame.Content);
        bool webViewCanGoBack = IsActiveStreamingWebViewCanGoBack();
        bool canShowBack = ShouldShowNavigationBackButton();
        bool canGoBack = canShowBack || _streamingHierarchy.CanGoBackHierarchically(isStreaming, webViewCanGoBack, ContentFrame.CanGoBack);
        var targetVisibility = canShowBack ? NavigationViewBackButtonVisible.Visible : NavigationViewBackButtonVisible.Collapsed;

        if (RootNavigationView.IsBackButtonVisible != targetVisibility || RootNavigationView.IsBackEnabled != canGoBack)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (RootNavigationView != null)
                    {
                        bool deferredStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
                        bool deferredWebViewBack = IsActiveStreamingWebViewCanGoBack();
                        bool deferredShowBack = ShouldShowNavigationBackButton();
                        bool deferredCanGoBack = deferredShowBack || _streamingHierarchy.CanGoBackHierarchically(deferredStreaming, deferredWebViewBack, ContentFrame?.CanGoBack ?? false);
                        var deferredVisibility = deferredShowBack ? NavigationViewBackButtonVisible.Visible : NavigationViewBackButtonVisible.Collapsed;
                        if (RootNavigationView.IsBackEnabled != deferredCanGoBack)
                        {
                            RootNavigationView.IsBackEnabled = deferredCanGoBack;
                        }
                        if (RootNavigationView.IsBackButtonVisible != deferredVisibility)
                        {
                            RootNavigationView.IsBackButtonVisible = deferredVisibility;
                        }
                        UpdateCollapsedRailIconAlignment(RootNavigationView.IsPaneOpen);
                    }
                }
                catch (System.Runtime.InteropServices.COMException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[UpdateBackButtonState] Error: {ex.Message}");
                }
            });
        }
    }

    /// <summary>
    /// Centralized deferred updater for RootNavigationView properties.
    /// Modifies structural properties only when they differ from target values, running strictly via DispatcherQueuePriority.Low
    /// to avoid 0x80004005 COMExceptions during MeasureOverride / ArrangeOverride layout passes.
    /// </summary>
    public void UpdateNavigationViewLayoutDeferred(
        NavigationViewPaneDisplayMode? targetDisplayMode = null,
        bool? targetPaneOpen = null,
        bool? targetPaneVisible = null,
        bool? targetPaneToggleButtonVisible = null,
        bool? updateBackButton = true)
    {
        if (RootNavigationView == null) return;

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                if (RootNavigationView == null) return;

                AppWindow? appWindow = AppWindow;
                bool isFullScreen = (appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _isStreamingFullScreen;
                bool isVideo = ContentFrame?.Content is VideoPage && (_playback?.CurrentTrack?.IsVideo ?? false);
                bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);

                if (isFullScreen)
                {
                    if (RootNavigationView.IsBackButtonVisible != NavigationViewBackButtonVisible.Collapsed)
                    {
                        RootNavigationView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
                    }
                    if (RootNavigationView.IsPaneToggleButtonVisible)
                    {
                        RootNavigationView.IsPaneToggleButtonVisible = false;
                    }
                    if (RootNavigationView.IsPaneVisible)
                    {
                        RootNavigationView.IsPaneVisible = false;
                    }
                    if (RootNavigationView.IsPaneOpen)
                    {
                        RootNavigationView.IsPaneOpen = false;
                    }
                    return;
                }

                // PaneDisplayMode
                NavigationViewPaneDisplayMode desiredDisplayMode = targetDisplayMode
                    ?? (NavPaneLayoutPolicy.ResolvePaneLayoutMode(isStreaming, IsAppMaximized) == NavPaneLayoutPolicy.PaneLayoutMode.Left
                        ? NavigationViewPaneDisplayMode.Left
                        : NavigationViewPaneDisplayMode.LeftCompact);
                if (!isVideo && RootNavigationView.PaneDisplayMode != desiredDisplayMode)
                {
                    RootNavigationView.PaneDisplayMode = desiredDisplayMode;
                }

                // IsPaneVisible
                bool desiredPaneVisible = targetPaneVisible ?? true;
                if (RootNavigationView.IsPaneVisible != desiredPaneVisible)
                {
                    RootNavigationView.IsPaneVisible = desiredPaneVisible;
                }

                // IsPaneToggleButtonVisible
                bool desiredToggleVisible = targetPaneToggleButtonVisible ?? true;
                if (RootNavigationView.IsPaneToggleButtonVisible != desiredToggleVisible)
                {
                    RootNavigationView.IsPaneToggleButtonVisible = desiredToggleVisible;
                }

                // IsPaneOpen
                bool desiredPaneOpen = targetPaneOpen ?? (isStreaming ? _isStreamingUserExpandedPane : (IsAppMaximized ? _isNavPaneExpanded : _isUserExpandedDrawer));
                if (RootNavigationView.IsPaneOpen != desiredPaneOpen)
                {
                    RootNavigationView.IsPaneOpen = desiredPaneOpen;
                }

                if (RootNavigationView.Margin != default(Thickness))
                {
                    RootNavigationView.Margin = new Thickness(0.0, 0.0, 0.0, 0.0);
                }

                if (updateBackButton == true)
                {
                    UpdateBackButtonState();
                }

                UpdateTitleBarLayout();
                UpdateNavigationPaneTheming();
                EnsureSelectedNavItemMatchesCurrentPage();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[UpdateNavigationViewLayoutDeferred] Error: {ex.Message}");
            }
        });
    }

    private void OnBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        NavigateBack();
    }

    private void OnContentFrameNavigating(object sender, NavigatingCancelEventArgs e)
    {
        VideoHoverPreview?.ClosePreview();
        if (e.SourcePageType != ContentFrame?.CurrentSourcePageType &&
            Services.Display.LumenUiBackdropService.Instance.IsThemeActive)
        {
            Services.Display.LumenUiBackdropService.Instance.ClearSnapshot();
        }
        if (e.SourcePageType != typeof(VideoPage))
        {
            Services.Display.LumenUiBackdropService.Instance.SetSuppressUiCapture(false);
            TvEpisodeQueueOverlay?.Hide();
            try
            {
                AppServices.HdrPipeline.SetVideoPageActive(isActive: false);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (Services.NavigationService.IsStreamingSection(e.SourcePageType))
        {
            StopActiveVideoPlayback();
            if (AppServices.Settings.Current.AutoHideTransportBarInStreaming && TransportControls != null)
            {
                TransportControls.Visibility = Visibility.Collapsed;
                UpdateTransportBarHeightSpacing();
            }
        }
    }

    private void OnContentFrameNavigationFailed(object sender, NavigationFailedEventArgs e)
    {
        _streamingHierarchy.ClearPendingRootReset();
        LumiereDiagnosticsLogger.Log($"[OnContentFrameNavigationFailed] {e.SourcePageType?.Name} failed: {e.Exception}");
        System.Diagnostics.Debug.WriteLine($"[OnContentFrameNavigationFailed] {e.SourcePageType?.Name} failed: {e.Exception}");
        e.Handled = true;
        _isNavigating = false;
    }

    private void OnContentFrameNavigated(object sender, NavigationEventArgs e)
    {
        LumiereDiagnosticsLogger.Log($"[OnContentFrameNavigated] Successfully navigated to {e.SourcePageType?.Name}");
        if (ContentFrame == null) return;
        Helpers.StartupProfiler.Mark("Navigated.Start");
        bool isHistoryStep = e.NavigationMode == NavigationMode.Back || e.NavigationMode == NavigationMode.Forward;
        _streamingHierarchy.OnNavigated(isHistoryStep, ContentFrame.BackStackDepth);
        VideoHoverPreview?.ClosePreview();
        if (Helpers.LumenAppTextStyler.IsLumenTypographyActive && ContentFrame.Content is DependencyObject navPage)
        {
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (Helpers.LumenAppTextStyler.IsLumenTypographyActive && ContentFrame?.Content is DependencyObject loadedPage)
                {
                    Helpers.LumenAppTextStyler.ApplyOrRestore(loadedPage, enable: true);
                    Helpers.LumenAppTextStyler.HookScrollViewerRefresh(loadedPage);
                }
            });
        }
        _isNavigating = true;
        try
        {
            string? activeNavTag = null;
            if (ContentFrame.Content is HomePage)
            {
                activeNavTag = "home";
                SafeSetSelectedItem(FindNavItem("home"));
            }
            else if (ContentFrame.Content is MusicLibraryPage)
            {
                activeNavTag = "music";
                SafeSetSelectedItem(FindNavItem("music"));
            }
            else if (ContentFrame.Content is VideoPage)
            {
                activeNavTag = "videos";
                SafeSetSelectedItem(FindNavItem("videos"));
            }
            else if (ContentFrame.Content is PlaylistsPage)
            {
                activeNavTag = "playlists";
                SafeSetSelectedItem(FindNavItem("playlists"));
            }
            else if (ContentFrame.Content is NowPlayingPage)
            {
                activeNavTag = "nowPlaying";
                SafeSetSelectedItem(NowPlayingNavItem);
            }
            else if (ContentFrame.Content is SettingsPage)
            {
                activeNavTag = "settings";
                ClearUpdateNotification();
                SafeSetSelectedItem(SettingsNavItem);
            }
            else if (ContentFrame.Content is StreamingMusicPage)
            {
                activeNavTag = "streamMusic";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingMoviesPage)
            {
                activeNavTag = "streamMovies";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingTvShowsPage)
            {
                activeNavTag = "streamTvShows";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingYouTubePage)
            {
                activeNavTag = "streamYouTube";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingTwitchPage)
            {
                activeNavTag = "streamTwitch";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingNetflixPage)
            {
                activeNavTag = "streamNetflix";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingPrimeVideoPage)
            {
                activeNavTag = "streamPrimeVideo";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingSportsPage)
            {
                activeNavTag = "streamSports";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingDetailsPage)
            {
                activeNavTag = _currentActiveNavTag is "streamMovies" or "streamTvShows" ? _currentActiveNavTag : "streaming";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is StreamingMusicDetailsPage)
            {
                activeNavTag = "streamMusic";
                SafeSetSelectedItem(StreamingNavItem);
                UpdateStreamingFlyoutSelection();
            }
            else if (ContentFrame.Content is LumexPage || ContentFrame.Content is LumexSettingsPage)
            {
                activeNavTag = "lumex";
                SafeSetSelectedItem(FindNavItem("lumex"));
            }
            if (!string.IsNullOrEmpty(activeNavTag))
            {
                UpdateNavIconsState(activeNavTag);
            }
            bool isStreaming = NavigationService.IsStreamingSection(ContentFrame.CurrentSourcePageType, ContentFrame.Content);
            if (isStreaming)
            {
                _isStreamingUserExpandedPane = false;
                if (RootNavigationView != null &&
                    RootNavigationView.IsPaneOpen &&
                    RootNavigationView.PaneDisplayMode != NavigationViewPaneDisplayMode.Left)
                {
                    RootNavigationView.IsPaneOpen = false;
                }
                if (AppSearchBox != null)
                {
                    AppSearchBox.Visibility = Visibility.Collapsed;
                }
                StreamingCompactFlyout?.Hide();
                if (StreamingNavItem != null && StreamingNavItem.IsExpanded)
                {
                    DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try
                        {
                            if (StreamingNavItem != null && StreamingNavItem.IsExpanded)
                            {
                                StreamingNavItem.IsExpanded = false;
                            }
                        }
                        catch (System.Runtime.InteropServices.COMException) { }
                        catch (Exception) { }
                    });
                }
            }
            else
            {
                _isStreamingUserExpandedPane = false;
            }
            if (_activeVideoStagePage != null)
            {
                _activeVideoStagePage.VideoPlayerHostLayoutChanged -= OnVideoPlayerHostLayoutChanged;
                _activeVideoStagePage = null;
            }
            if (ContentFrame.Content is Models.IVideoStagePage activeStagePage)
            {
                _activeVideoStagePage = activeStagePage;
                _activeVideoStagePage.VideoPlayerHostLayoutChanged += OnVideoPlayerHostLayoutChanged;
            }
            bool videoPageActive = ContentFrame.Content is VideoPage;
            if (videoPageActive)
            {
                EnsureFullscreenMetadataOverlayLoaded();
            }
            try
            {
                AppServices.HdrPipeline.SetVideoPageActive(videoPageActive);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            AppWindow appWindow = AppWindow;
            bool isFullScreen = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            if (_isStreamingFullScreen || (isFullScreen && ContentFrame.Content is IStreamingWebViewPage))
            {
                UpdateNavigationViewLayoutDeferred();
                if (AppSearchBox != null)
                {
                    AppSearchBox.Visibility = Visibility.Collapsed;
                }
                if (AppTitleBar != null)
                {
                    AppTitleBar.Visibility = Visibility.Collapsed;
                }
                if (TransportControls != null)
                {
                    TransportControls.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                UpdateNavigationViewLayoutDeferred();
            }
            UpdateLayoutForVideoMode();
            UpdateTransportBarVisibility();
            if (!_isInitializingWindow)
            {
                AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
                ElementTheme effectiveElementTheme = ThemeHelper.GetEffectiveElementTheme();
                if (_lastAppliedNavBackdrop != backdropType || _lastAppliedNavTheme != effectiveElementTheme)
                {
                    _lastAppliedNavBackdrop = backdropType;
                    _lastAppliedNavTheme = effectiveElementTheme;
                    ThemeHelper.ApplyBackdropTheme(backdropType, effectiveElementTheme);
                }
                if (backdropType == AppThemeBackdrop.CinematicAdaptive)
                {
                    SyncCinematicAdaptiveTransition(fromNavigation: true);
                    backdropType = AppServices.Settings.Current.BackdropType;
                    effectiveElementTheme = ThemeHelper.GetEffectiveElementTheme();
                }
                else
                {
                    UpdateNavigationPaneTheming();
                }
                UpdateTransportBarHeightSpacing();
                object content = ContentFrame.Content;
                FrameworkElement page = content as FrameworkElement;
                if ((object)page != null)
                {
                    if (page.RequestedTheme != effectiveElementTheme)
                    {
                        page.RequestedTheme = effectiveElementTheme;
                    }
                    bool isLumen = backdropType == AppThemeBackdrop.Lumen;
                    ThemeHelper.ApplyTextControlFocusedBrushes(ThemeHelper.GetAccentPalette(AppServices.Settings.Current.AccentColor));
                    Helpers.StartupProfiler.Mark("Navigated.PreSurface");
                    Services.Theme.WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType, effectiveElementTheme);
                    Helpers.StartupProfiler.Mark("Navigated.PostSurface");
                    Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(page);
                    if (isLumen)
                    {
                        Services.Theme.WindowBackdropManager.RegisterScrollViewerCapture(page, () =>
                            Services.Display.LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 28));
                        Helpers.LumenAppTextStyler.ApplyOrRestore(page, enable: true);
                        Helpers.LumenAppTextStyler.HookScrollViewerRefresh(page);
                    }
                    HookPageLoadedLumenRefresh(page);
                    page.DispatcherQueue?.TryEnqueue(() =>
                    {
                        try
                        {
                            AccessibilityHelper.ApplyToPage(page, AppServices.Settings.Current);
                            AppThemeBackdrop activeBackdrop = AppServices.Settings.Current.BackdropType;
                            ElementTheme currentTheme = ThemeHelper.GetEffectiveElementTheme();
                            Services.Theme.WindowBackdropManager.ApplyActiveSurfaceStyling(page, activeBackdrop, currentTheme);
                            Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(page);
                            if (activeBackdrop == AppThemeBackdrop.Lumen)
                            {
                                Services.Theme.WindowBackdropManager.RegisterScrollViewerCapture(page, () =>
                                    Services.Display.LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 28));
                                Helpers.LumenAppTextStyler.ApplyOrRestore(page, enable: true);
                                Helpers.LumenAppTextStyler.HookScrollViewerRefresh(page);
                            }
                            UpdateTransportBarHeightSpacing();
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        if (Services.Display.LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
                        {
                            Services.Display.LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 24);
                        }
                    });
                }
            }
            else
            {
                Helpers.StartupProfiler.Mark("Navigated.DeferredAppearance");
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
        finally
        {
            _isNavigating = false;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> _hookedLoadedPages = new();
    private static readonly object _hookedLoadedPageMarker = new();

    private void HookPageLoadedLumenRefresh(FrameworkElement page)
    {
        if (_hookedLoadedPages.TryGetValue(page, out _)) return;
        _hookedLoadedPages.Add(page, _hookedLoadedPageMarker);
        page.Loaded += (sender, _) =>
        {
            if (sender is not FrameworkElement loadedPage) return;
            try
            {
                AppThemeBackdrop activeBackdrop = AppServices.Settings.Current.BackdropType;
                ElementTheme currentTheme = ThemeHelper.GetEffectiveElementTheme();
                Services.Theme.WindowBackdropManager.ApplyActiveSurfaceStyling(loadedPage, activeBackdrop, currentTheme);
                Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(loadedPage);
                if (activeBackdrop == AppThemeBackdrop.Lumen && Helpers.LumenAppTextStyler.IsLumenTypographyActive)
                {
                    Helpers.LumenAppTextStyler.ApplyOrRestore(loadedPage, enable: true);
                    Helpers.LumenAppTextStyler.HookScrollViewerRefresh(loadedPage);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
    }

    public void SelectStreamingTabForTitleType(string? type)
    {
    }

    public async Task NavigateToStreamingDetailsAsync(string? targetId = null)
    {
        LumiereDiagnosticsLogger.Log($"[NavigateToStreamingDetailsAsync] Starting. Passed targetId='{targetId}', CurrentStreamingTargetId='{CurrentStreamingTargetId}'");
        try
        {
            // 1. Capture target and preferred region before tearing down any playback or clearing session state
            string? target = targetId ?? CurrentStreamingTargetId;
            if (string.IsNullOrWhiteSpace(target))
            {
                var cur = AppServices.PlaybackViewModel.CurrentTrack ?? (_activeVideoStagePage as VideoPage ?? ContentFrame?.Content as VideoPage)?.ViewModel.CurrentVideo;
                if (cur != null)
                {
                    var (cleanTitle, _, _) = Helpers.VideoMetadataHelper.CleanTitleAndExtractYear(cur.Title, cur.SourcePath);
                    string resolvedTitle = !string.IsNullOrWhiteSpace(cleanTitle) ? cleanTitle : cur.Title;
                    if (!string.IsNullOrWhiteSpace(resolvedTitle))
                    {
                        target = $"search:{(cur.IsSeries ? "tv" : "movie")}:{resolvedTitle}";
                    }
                }
            }

            var prefRegion = AppServices.Settings.Current.PreferredStreamingRegion;
            string region = !string.IsNullOrWhiteSpace(prefRegion)
                ? Services.Streaming.RegionHelper.NormalizeIsoRegion(prefRegion)
                : await Services.Streaming.RegionHelper.GetCurrentRegionAsync();
            object? navParam = !string.IsNullOrWhiteSpace(target)
                ? (target, region)
                : null;

            LumiereDiagnosticsLogger.Log($"[NavigateToStreamingDetailsAsync] Resolved target='{target}', region='{region}'");

            // 2. Hide all metadata overlays immediately
            HideMetadataOverlayGlobal();
            if (FullscreenInternetMetadataPoster != null) FullscreenInternetMetadataPoster.Source = null;

            // 3. Exit fullscreen if active or container is visible
            bool isFs = (AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen) ||
                        _expectedPresenterKind == AppWindowPresenterKind.FullScreen ||
                        CurrentPresentationMode == PresentationMode.Fullscreen ||
                        (FullscreenVideoContainer != null && FullscreenVideoContainer.Visibility == Visibility.Visible);

            if (isFs)
            {
                LumiereDiagnosticsLogger.Log("[NavigateToStreamingDetailsAsync] Exiting fullscreen mode...");
                await SetFullScreenModeAsync(false);
            }

            // Ensure containers and navigation views are in proper state for streaming content
            if (FullscreenVideoContainer != null)
            {
                FullscreenVideoContainer.Visibility = Visibility.Collapsed;
            }
            if (FullscreenControlsOverlay != null)
            {
                FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                FullscreenControlsOverlay.Opacity = 0.0;
            }
            if (RootNavigationView != null)
            {
                RootNavigationView.Visibility = Visibility.Visible;
                RootNavigationView.Opacity = 1.0;
                RootNavigationView.IsHitTestVisible = true;
            }
            if (AppTitleBar != null)
            {
                AppTitleBar.Visibility = Visibility.Visible;
                AppTitleBar.IsHitTestVisible = true;
            }

            // 4. Stop playback cleanly
            AppServices.Playback.Stop();
            AppServices.PlaybackViewModel.IsVideoPlayerActive = false;
            if (FloatingVideoContainer != null)
            {
                FloatingVideoContainer.Visibility = Visibility.Collapsed;
                FloatingVideoContainer.Clip = null;
            }

            // 5. Navigate to StreamingDetailsPage (or StreamingMoviesPage fallback)
            _isNavigating = false; // ensure clean navigation state
            if (navParam != null)
            {
                LumiereDiagnosticsLogger.Log($"[NavigateToStreamingDetailsAsync] Navigating to StreamingDetailsPage with parameter tuple ({target}, {region})");
                NavigateTo(typeof(StreamingDetailsPage), navParam);
            }
            else
            {
                LumiereDiagnosticsLogger.Log("[NavigateToStreamingDetailsAsync] No target found; navigating to StreamingMoviesPage fallback");
                NavigateTo(typeof(StreamingMoviesPage));
            }
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[NavigateToStreamingDetailsAsync] Exception: {ex}");
            System.Diagnostics.Debug.WriteLine($"[NavigateToStreamingDetailsAsync] Exception: {ex}");
        }
    }

}
