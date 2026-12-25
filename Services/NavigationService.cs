using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;

namespace LumiereMediaPlayer.Services;

public class NavigationService : INavigationService
{
    private NavigationView? _navigationView;
    private Frame? _frame;
    private bool _isNavigating;

    /// <summary>
    /// Indicates whether a selection change is occurring programmatically and should not trigger navigation.
    /// </summary>
    public bool IsProgrammaticSelection { get; set; }

    private readonly Dictionary<string, Type> _pageMap = new()
    {
        { PageKeys.Home, typeof(HomePage) },
        { PageKeys.Music, typeof(MusicLibraryPage) },
        { PageKeys.Videos, typeof(VideoPage) },
        { PageKeys.Playlists, typeof(PlaylistsPage) },
        { PageKeys.NowPlaying, typeof(NowPlayingPage) },
        { PageKeys.Settings, typeof(SettingsPage) },
        { PageKeys.StreamMusic, typeof(StreamingMusicPage) },
        { PageKeys.StreamMovies, typeof(StreamingMoviesPage) },
        { PageKeys.StreamTvShows, typeof(StreamingTvShowsPage) },
        { PageKeys.StreamYouTube, typeof(StreamingYouTubePage) },
        { PageKeys.StreamTwitch, typeof(StreamingTwitchPage) },
        { PageKeys.StreamNetflix, typeof(StreamingNetflixPage) },
        { PageKeys.StreamPrimeVideo, typeof(StreamingPrimeVideoPage) },
        { PageKeys.StreamSports, typeof(StreamingSportsPage) },
        { PageKeys.Lumex, typeof(LumexPage) },
        { PageKeys.LumexSettings, typeof(LumexSettingsPage) }
    };

    public void Initialize(NavigationView navigationView, Frame frame)
    {
        if (_navigationView != null)
        {
            _navigationView.SelectionChanged -= OnSelectionChanged;
        }

        _navigationView = navigationView;
        _frame = frame;

        if (_navigationView != null)
        {
            _navigationView.SelectionChanged += OnSelectionChanged;
        }
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isNavigating || IsProgrammaticSelection || App.MainWindowInstance?.IsProgrammaticSelection == true || App.MainWindowInstance?.IsNavigating == true)
        {
            return;
        }

        if (args.IsSettingsSelected)
        {
            NavigateTo(PageKeys.Settings);
            return;
        }

        if (args.SelectedItemContainer is NavigationViewItem item)
        {
            var key = item.Tag?.ToString();
            if (!string.IsNullOrEmpty(key))
            {
                NavigateTo(key);
            }
        }
    }

    public void NavigateTo(string pageKey, object? parameter = null)
    {
        var dispatcher = _frame?.DispatcherQueue ?? _navigationView?.DispatcherQueue ?? App.MainDispatcher;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => NavigateTo(pageKey, parameter));
            return;
        }

        if (_frame == null) return;
        if (_isNavigating) return;

        if (_pageMap.TryGetValue(pageKey, out var pageType))
        {
            NavigateToType(pageType, parameter);
        }
    }

    private void NavigateToType(Type pageType, object? parameter)
    {
        var dispatcher = _frame?.DispatcherQueue ?? _navigationView?.DispatcherQueue ?? App.MainDispatcher;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => NavigateToType(pageType, parameter));
            return;
        }

        if (_frame == null) return;

        if (_frame.CurrentSourcePageType != pageType || parameter != null)
        {
            try
            {
                _isNavigating = true;
                App.MainWindowInstance?.MarkPendingRootNavigation();
                NavigationTransitionInfo transitionInfo = Helpers.ThemeHelper.GetEntranceNavigationTransition();

                if (IsStreamingSection(pageType))
                {
                    try
                    {
                        App.MainWindowInstance?.StopActiveVideoPlayback();
                        if (AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true || AppServices.PlaybackViewModel?.IsVideoPlayerActive == true)
                        {
                            AppServices.PlaybackViewModel.Stop();
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                _frame.Navigate(pageType, parameter, transitionInfo);

                if (_navigationView != null)
                {
                    var navView = _navigationView;
                    var queue = navView.DispatcherQueue ?? _frame?.DispatcherQueue ?? App.MainDispatcher;
                    queue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try
                        {
                            MainWindow? mainWindow = App.MainWindowInstance;
                            bool isMaximized = mainWindow?.IsAppMaximized ?? true;
                            bool isStreaming = IsStreamingSection(pageType);
                            NavigationViewPaneDisplayMode desiredMode = isStreaming
                                ? NavigationViewPaneDisplayMode.LeftCompact
                                : (isMaximized ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact);
                            if (navView.PaneDisplayMode != desiredMode)
                            {
                                navView.PaneDisplayMode = desiredMode;
                            }
                            if ((isStreaming || !isMaximized) && navView.IsPaneOpen)
                            {
                                navView.IsPaneOpen = false;
                            }
                            if (isStreaming)
                            {
                                if (navView.AutoSuggestBox != null && navView.AutoSuggestBox.Visibility != Microsoft.UI.Xaml.Visibility.Collapsed)
                                {
                                    navView.AutoSuggestBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                                }
                            }
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[NavigationService] Failed to update NavigationView pane state: {ex.Message}");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                App.MainWindowInstance?.ClearPendingRootNavigation();
                System.Diagnostics.Debug.WriteLine($"[NavigationService] Navigation to {pageType.Name} failed: {ex.Message}");
            }
            finally
            {
                _isNavigating = false;
            }
        }
    }

    public void GoBack()
    {
        var dispatcher = _frame?.DispatcherQueue ?? _navigationView?.DispatcherQueue ?? App.MainDispatcher;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => GoBack());
            return;
        }

        if (_frame != null && _frame.CanGoBack)
        {
            _frame.GoBack();
        }
    }

    /// <summary>
    /// Determines whether the specified page type, content instance, or navigation key belongs to the Streaming section.
    /// </summary>
    public static bool IsStreamingSection(Type? pageType, object? pageContent = null, string? pageKey = null)
    {
        if (!string.IsNullOrEmpty(pageKey))
        {
            if (pageKey == PageKeys.StreamMusic ||
                pageKey == PageKeys.StreamMovies ||
                pageKey == PageKeys.StreamTvShows ||
                pageKey == PageKeys.StreamYouTube ||
                pageKey == PageKeys.StreamTwitch ||
                pageKey == PageKeys.StreamNetflix ||
                pageKey == PageKeys.StreamPrimeVideo ||
                pageKey == PageKeys.StreamSports)
            {
                return true;
            }
        }

        if (pageType != null)
        {
            if (pageType == typeof(StreamingMoviesPage) ||
                pageType == typeof(StreamingTvShowsPage) ||
                pageType == typeof(StreamingMusicPage) ||
                pageType == typeof(StreamingYouTubePage) ||
                pageType == typeof(StreamingTwitchPage) ||
                pageType == typeof(StreamingNetflixPage) ||
                pageType == typeof(StreamingPrimeVideoPage) ||
                pageType == typeof(StreamingSportsPage) ||
                pageType == typeof(StreamingDetailsPage) ||
                pageType.Name.StartsWith("Streaming", StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (pageContent != null)
        {
            if (pageContent is StreamingMoviesPage ||
                pageContent is StreamingTvShowsPage ||
                pageContent is StreamingMusicPage ||
                pageContent is StreamingYouTubePage ||
                pageContent is StreamingTwitchPage ||
                pageContent is StreamingNetflixPage ||
                pageContent is StreamingPrimeVideoPage ||
                pageContent is StreamingSportsPage ||
                pageContent is StreamingDetailsPage ||
                pageContent.GetType().Name.StartsWith("Streaming", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool ShouldCenterCollapsedRailIcons(
        bool isPaneOpen,
        bool isPaneVisible,
        bool isCompactOrLeftPaneMode,
        bool isMinimalDisplayMode,
        double viewportHeight,
        double contentHeight)
    {
        bool isCollapsedCompactRail = !isPaneOpen &&
            isPaneVisible &&
            isCompactOrLeftPaneMode &&
            !isMinimalDisplayMode;
        return isCollapsedCompactRail &&
            (viewportHeight <= 0.0 ||
             contentHeight <= 0.0 ||
             viewportHeight >= contentHeight + 4.0);
    }
}
