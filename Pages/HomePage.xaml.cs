using System;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;

namespace LumiereMediaPlayer.Pages;

public sealed partial class HomePage : Page, IGlassyOverlayRefreshable
{
    public HomeViewModel ViewModel { get; } = AppServices.HomeViewModel;

    public HomePage()
    {
        StartupProfiler.Mark("HomePage.Start");
        InitializeComponent();
        StartupProfiler.Mark("HomePage.InitComp");
        AppIconHelper.RegisterBrandIcon(HomeBrandIcon);
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        HomeScrollViewer.ViewChanging += (s, e) => Controls.MediaCard.NotifyScrollActivity();
        HomeScrollViewer.ViewChanged += (s, e) => Controls.MediaCard.NotifyScrollActivity();
        HomeScrollViewer.PointerWheelChanged += (s, e) => Controls.MediaCard.NotifyScrollActivity();
        this.Unloaded += OnPageUnloaded;
        this.SizeChanged += OnPageSizeChanged;
        if (HeaderLayoutStates != null)
        {
            HeaderLayoutStates.CurrentStateChanged += (_, _) =>
                DispatcherQueue.TryEnqueue(UpdateOpenFileButtonVisibility);
        }
    }

    private void OnHistoryLoaded(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateRecentEmptyState);
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        StartupProfiler.Mark("HomePage.NavToStart");
        base.OnNavigatedTo(e);

        AppIconHelper.ApplyCurrentIcon(HomeBrandIcon);
        AppIconHelper.RegisterBrandIcon(HomeBrandIcon);
        SetGreeting();
        UpdateOpenFileButtonVisibility();
        UpdateCardOrientationLayout();

        AppServices.History.HistoryLoaded -= OnHistoryLoaded;
        AppServices.History.HistoryLoaded += OnHistoryLoaded;

        AppServices.Settings.SettingsChanged -= OnSettingsChanged;
        AppServices.Settings.SettingsChanged += OnSettingsChanged;

        ViewModel.RecentlyPlayed.CollectionChanged -= RecentlyPlayed_CollectionChanged;
        ViewModel.RecentlyPlayed.CollectionChanged += RecentlyPlayed_CollectionChanged;

        this.KeyDown -= OnPageKeyDown;
        this.KeyDown += OnPageKeyDown;

        if (GetAllHomeItems().Any(i => i.IsSelected))
        {
            foreach (var item in GetAllHomeItems())
            {
                item.IsSelected = false;
            }
        }
        HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());

        UpdateRecentEmptyState();
        _ = ViewModel.EnrichRecentlyPlayedMetadataAsync();
        StartupProfiler.Mark("HomePage.NavToEnd");
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        this.KeyDown -= OnPageKeyDown;
        AppServices.History.HistoryLoaded -= OnHistoryLoaded;
        AppServices.Settings.SettingsChanged -= OnSettingsChanged;
        ViewModel.RecentlyPlayed.CollectionChanged -= RecentlyPlayed_CollectionChanged;
        ThemeHelper.UpdateHostLiquidGlassLens(FloatingOpenFileGlassHost, false);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeHelper.UpdateHostLiquidGlassLens(FloatingOpenFileGlassHost, false);
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (FloatingOpenFileContainer?.Visibility == Visibility.Visible)
        {
            RefreshFloatingButtonGlassyChrome();
        }
    }

    public void RefreshGlassyOverlays()
    {
        HomeSelectionRibbon?.RefreshBackdropTheming();
        RefreshFloatingButtonGlassyChrome();
    }

    private void RecentlyPlayed_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdateRecentEmptyState);
        _ = ViewModel.EnrichRecentlyPlayedMetadataAsync();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateOpenFileButtonVisibility();
            UpdateCardOrientationLayout();
        });
    }

    private void OnMediaItemElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Button btn && btn.Content is Controls.MediaCard card)
        {
            card.ApplyOrientation(AppServices.Settings.Current.CardOrientation);
        }
    }

    private void UpdateCardOrientationLayout()
    {
        var orientation = AppServices.Settings.Current.CardOrientation;
        bool isHorizontal = orientation == CardOrientation.Horizontal;
        double minWidth = isHorizontal ? 280.0 : 150.0;
        double minHeight = isHorizontal ? 225.0 : 290.0;

        if (RecentGridLayout != null)
        {
            RecentGridLayout.MinItemWidth = minWidth;
            RecentGridLayout.MinItemHeight = minHeight;
        }

        if (FavoritesGridLayout != null)
        {
            FavoritesGridLayout.MinItemWidth = minWidth;
            FavoritesGridLayout.MinItemHeight = minHeight;
        }

        RefreshVisibleCardOrientations(RecentItemsRepeater, orientation);
        RefreshVisibleCardOrientations(FavoritesItemsRepeater, orientation);
    }

    private static void RefreshVisibleCardOrientations(ItemsRepeater? repeater, CardOrientation orientation)
    {
        if (repeater == null || repeater.ItemsSourceView == null) return;
        for (int i = 0; i < repeater.ItemsSourceView.Count; i++)
        {
            var element = repeater.TryGetElement(i);
            if (element is Button btn && btn.Content is Controls.MediaCard card)
            {
                card.ApplyOrientation(orientation);
            }
        }
    }

    private void UpdateOpenFileButtonVisibility()
    {
        if (OpenFileButton == null || FloatingOpenFileContainer == null || FloatingOpenFileButton == null) return;

        var settings = AppServices.Settings.Current;
        if (!settings.ShowOpenFilesOnHome)
        {
            OpenFileButton.Visibility = Visibility.Collapsed;
            FloatingOpenFileContainer.Visibility = Visibility.Collapsed;
            RefreshFloatingButtonGlassyChrome();
            return;
        }

        switch (settings.OpenFilePositionCorner)
        {
            case OpenFileCorner.TopRight:
                HeaderCol0.Width = new GridLength(1, GridUnitType.Star);
                HeaderCol1.Width = GridLength.Auto;

                Grid.SetRow(GreetingPanel, 0);
                Grid.SetColumn(GreetingPanel, 0);
                Grid.SetColumnSpan(GreetingPanel, 1);
                GreetingPanel.HorizontalAlignment = HorizontalAlignment.Left;
                GreetingPanel.Margin = new Thickness(0);

                Grid.SetRow(OpenFileButton, 0);
                Grid.SetColumn(OpenFileButton, 1);
                Grid.SetColumnSpan(OpenFileButton, 1);
                OpenFileButton.HorizontalAlignment = HorizontalAlignment.Right;
                OpenFileButton.VerticalAlignment = VerticalAlignment.Center;
                OpenFileButton.Margin = new Thickness(0);
                OpenFileButton.Visibility = Visibility.Visible;

                FloatingOpenFileContainer.Visibility = Visibility.Collapsed;
                break;

            case OpenFileCorner.TopLeft:
                HeaderCol0.Width = new GridLength(1, GridUnitType.Star);
                HeaderCol1.Width = GridLength.Auto;

                // Greeting stays in Row 0 spanning full width so "Good morning" and subtitle never clip
                Grid.SetRow(GreetingPanel, 0);
                Grid.SetColumn(GreetingPanel, 0);
                Grid.SetColumnSpan(GreetingPanel, 2);
                GreetingPanel.HorizontalAlignment = HorizontalAlignment.Left;
                GreetingPanel.Margin = new Thickness(0);

                // Button is placed on Row 1, aligned to the left directly below greeting
                Grid.SetRow(OpenFileButton, 1);
                Grid.SetColumn(OpenFileButton, 0);
                Grid.SetColumnSpan(OpenFileButton, 2);
                OpenFileButton.HorizontalAlignment = HorizontalAlignment.Left;
                OpenFileButton.VerticalAlignment = VerticalAlignment.Center;
                OpenFileButton.Margin = new Thickness(0, 16, 0, 0);
                OpenFileButton.Visibility = Visibility.Visible;

                FloatingOpenFileContainer.Visibility = Visibility.Collapsed;
                break;

            case OpenFileCorner.BottomLeft:
                HeaderCol0.Width = new GridLength(1, GridUnitType.Star);
                HeaderCol1.Width = GridLength.Auto;

                Grid.SetRow(GreetingPanel, 0);
                Grid.SetColumn(GreetingPanel, 0);
                Grid.SetColumnSpan(GreetingPanel, 2);
                GreetingPanel.HorizontalAlignment = HorizontalAlignment.Left;
                GreetingPanel.Margin = new Thickness(0);

                OpenFileButton.Visibility = Visibility.Collapsed;

                FloatingOpenFileContainer.HorizontalAlignment = HorizontalAlignment.Left;
                FloatingOpenFileContainer.VerticalAlignment = VerticalAlignment.Bottom;
                FloatingOpenFileContainer.Margin = new Thickness(32, 0, 0, 24);
                if (FloatingOpenFileButton.Flyout is MenuFlyout flyoutLeft)
                {
                    flyoutLeft.Placement = FlyoutPlacementMode.TopEdgeAlignedLeft;
                }
                FloatingOpenFileButton.Visibility = Visibility.Visible;
                FloatingOpenFileContainer.Visibility = Visibility.Visible;
                break;

            case OpenFileCorner.BottomRight:
                HeaderCol0.Width = new GridLength(1, GridUnitType.Star);
                HeaderCol1.Width = GridLength.Auto;

                Grid.SetRow(GreetingPanel, 0);
                Grid.SetColumn(GreetingPanel, 0);
                Grid.SetColumnSpan(GreetingPanel, 2);
                GreetingPanel.HorizontalAlignment = HorizontalAlignment.Left;
                GreetingPanel.Margin = new Thickness(0);

                OpenFileButton.Visibility = Visibility.Collapsed;

                FloatingOpenFileContainer.HorizontalAlignment = HorizontalAlignment.Right;
                FloatingOpenFileContainer.VerticalAlignment = VerticalAlignment.Bottom;
                FloatingOpenFileContainer.Margin = new Thickness(0, 0, 32, 24);
                if (FloatingOpenFileButton.Flyout is MenuFlyout flyoutRight)
                {
                    flyoutRight.Placement = FlyoutPlacementMode.TopEdgeAlignedRight;
                }
                FloatingOpenFileButton.Visibility = Visibility.Visible;
                FloatingOpenFileContainer.Visibility = Visibility.Visible;
                break;
        }

        if (GetAllHomeItems().Any(item => item.IsSelected))
        {
            FloatingOpenFileContainer.Visibility = Visibility.Collapsed;
        }

        RefreshFloatingButtonGlassyChrome();
    }

    private void RefreshFloatingButtonGlassyChrome()
    {
        if (FloatingOpenFileContainer == null || FloatingOpenFileButton == null || FloatingOpenFileGlassHost == null) return;

        bool isVisible = this.IsLoaded && FloatingOpenFileContainer.Visibility == Visibility.Visible;
        bool isLiquidGlass = isVisible && AppServices.Settings.Current.BackdropType == AppThemeBackdrop.LiquidGlass;

        ThemeHelper.ApplyWindowedFloatingSurfaceGlassyChrome(
            FloatingOpenFileButton,
            FloatingOpenFileGlassHost,
            isVisible: isLiquidGlass,
            cornerRadius: 8.0);

        if (isLiquidGlass)
        {
            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            var hoverBg = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isLight ? Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(26, 255, 255, 255));
            var pressedBg = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                isLight ? Microsoft.UI.ColorHelper.FromArgb(34, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(40, 255, 255, 255));
            FloatingOpenFileButton.Resources["SplitButtonBackground"] =
                new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            FloatingOpenFileButton.Resources["SplitButtonBackgroundPointerOver"] = hoverBg;
            FloatingOpenFileButton.Resources["SplitButtonBackgroundPressed"] = pressedBg;
            FloatingOpenFileButton.Resources["SplitButtonBorderBrush"] = FloatingOpenFileButton.BorderBrush;
            FloatingOpenFileButton.Resources["SplitButtonBorderBrushPointerOver"] = FloatingOpenFileButton.BorderBrush;
            FloatingOpenFileButton.Resources["SplitButtonBorderBrushPressed"] = FloatingOpenFileButton.BorderBrush;
        }
        else
        {
            FloatingOpenFileButton.Resources.Remove("SplitButtonBackground");
            FloatingOpenFileButton.Resources.Remove("SplitButtonBackgroundPointerOver");
            FloatingOpenFileButton.Resources.Remove("SplitButtonBackgroundPressed");
            FloatingOpenFileButton.Resources.Remove("SplitButtonBorderBrush");
            FloatingOpenFileButton.Resources.Remove("SplitButtonBorderBrushPointerOver");
            FloatingOpenFileButton.Resources.Remove("SplitButtonBorderBrushPressed");
        }
    }

    private void SetGreeting()
    {
        var hour = DateTime.Now.Hour;
        GreetingText.Text = hour switch
        {
            >= 5 and < 12 => "Good morning",
            >= 12 and < 17 => "Good afternoon",
            >= 17 and < 21 => "Good evening",
            _ => "Good night"
        };
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        UpdateOpenFileButtonVisibility();
        if (GetAllHomeItems().Any(item => item.IsSelected))
        {
            foreach (var item in GetAllHomeItems())
            {
                item.IsSelected = false;
            }
        }
        HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());

        UpdateRecentEmptyState();
        PageContent.Opacity = 1.0;
        RecentSection.Opacity = 1.0;
        _ = ViewModel.EnrichRecentlyPlayedMetadataAsync();
        FocusPrimaryOpenFilesButton();
    }

    internal void FocusPrimaryOpenFilesButton()
    {
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                if (!IsLoaded)
                {
                    return;
                }

                if (OpenFileButton != null && OpenFileButton.Visibility == Visibility.Visible)
                {
                    OpenFileButton.Focus(FocusState.Programmatic);
                }
                else if (FloatingOpenFileContainer != null &&
                         FloatingOpenFileContainer.Visibility == Visibility.Visible &&
                         FloatingOpenFileButton != null &&
                         FloatingOpenFileButton.Visibility == Visibility.Visible)
                {
                    FloatingOpenFileButton.Focus(FocusState.Programmatic);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    private void UpdateRecentEmptyState()
    {
        if (RecentSection == null || ClearHistoryButton == null || RecentItemsRepeater == null || RecentEmptyState == null)
            return;

        if (!AppServices.History.IsLoaded)
        {
            // History is still being read from disk; avoid flashing false empty state
            ClearHistoryButton.Visibility = Visibility.Collapsed;
            RecentItemsRepeater.Visibility = Visibility.Collapsed;
            RecentEmptyState.Visibility = Visibility.Collapsed;
            return;
        }

        bool hasItems = ViewModel.RecentlyPlayed.Count > 0;
        RecentSection.Visibility = Visibility.Visible;
        ClearHistoryButton.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        RecentItemsRepeater.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        RecentEmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnOpenFileClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        _ = App.MainWindowInstance?.OpenFilePickerAndPlay();
    }

    private void OnOpenFileMenuItemClick(object sender, RoutedEventArgs e)
    {
        _ = App.MainWindowInstance?.OpenFilePickerAndPlay();
    }

    private void OnOpenFolderMenuItemClick(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.OnOpenFolderClick(sender, e);
    }

    private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await AppServices.Dialogs.ShowConfirmationAsync(
                "Clear recently played?",
                "This will remove all items from your recently played history. This action cannot be undone.",
                "Clear",
                "Cancel",
                this.XamlRoot))
            {
                ViewModel.ClearHistoryCommand.Execute(null);
                UpdateRecentEmptyState();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnClearHistoryClick: {ex.Message}");
        }
    }

    private IEnumerable<MediaItem> GetAllHomeItems()
    {
        return ViewModel.RecentlyPlayed.Concat(ViewModel.FavoriteVideos).Distinct();
    }

    private void OnHomePlayRequested(object? sender, EventArgs e)
    {
        var selected = GetAllHomeItems().Where(i => i.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.SetQueue(selected, 0);
            HomeSelectionRibbon?.ClearSelection();
        }
    }

    private void OnHomePlayNextRequested(object? sender, EventArgs e)
    {
        var selected = GetAllHomeItems().Where(i => i.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.PlayNextRange(selected);
            HomeSelectionRibbon?.ClearSelection();
            UpdateOpenFileButtonVisibility();
        }
    }

    private void OnHomeAddToQueueRequested(object? sender, EventArgs e)
    {
        var selected = GetAllHomeItems().Where(i => i.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.EnqueueRange(selected);
            HomeSelectionRibbon?.ClearSelection();
            UpdateOpenFileButtonVisibility();
        }
    }

    private void OnCardSelectionChanged(object? sender, EventArgs e)
    {
        HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());
        UpdateOpenFileButtonVisibility();
    }

    private void OnSelectAllRequested(object? sender, EventArgs e)
    {
        foreach (var item in GetAllHomeItems())
        {
            item.IsSelected = true;
        }
        HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());
        UpdateOpenFileButtonVisibility();
    }

    private void OnClearSelectionRequested(object? sender, EventArgs e)
    {
        foreach (var item in GetAllHomeItems())
        {
            item.IsSelected = false;
        }
        HomeSelectionRibbon?.ClearSelection();
        UpdateOpenFileButtonVisibility();
    }

    private async System.Threading.Tasks.Task RemoveSelectedHomeItemsAsync(System.Collections.Generic.List<MediaItem> selected)
    {
        if (selected.Count == 0) return;

        var historyItems = selected.Where(i => ViewModel.RecentlyPlayed.Contains(i)).ToList();
        var favoriteItems = selected.Where(i => ViewModel.FavoriteVideos.Contains(i)).ToList();
        if (historyItems.Count == 0 && favoriteItems.Count == 0)
        {
            historyItems = selected;
        }

        string title = selected.Count == 1 ? "Remove item from Home?" : $"Remove {selected.Count} items from Home?";
        string message = (historyItems.Count > 0 && favoriteItems.Count > 0)
            ? $"This will remove {historyItems.Count} item(s) from Recently Played and remove {favoriteItems.Count} item(s) from Favorite Videos. Files on disk will not be deleted."
            : favoriteItems.Count > 0
                ? $"This will remove {favoriteItems.Count} item(s) from Favorite Videos. Files on disk will not be deleted."
                : $"This will remove {historyItems.Count} item(s) from Recently Played. Files on disk will not be deleted.";

        bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(this.XamlRoot, title, message);
        if (!confirmed) return;

        if (historyItems.Count > 0)
        {
            await AppServices.History.RemoveRangeFromHistoryAsync(historyItems);
        }
        foreach (var fav in favoriteItems)
        {
            Services.MediaLibraryService.SetFavorite(fav, false);
        }

        HomeSelectionRibbon?.ClearSelection();
        UpdateOpenFileButtonVisibility();
    }

    private async void OnRemoveSelectedRequested(object? sender, EventArgs e)
    {
        try
        {
            var selected = GetAllHomeItems().Where(i => i.IsSelected).ToList();
            await RemoveSelectedHomeItemsAsync(selected);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnRemoveSelectedRequested] error: {ex.Message}");
        }
    }

    internal bool TryClearSelection()
    {
        var items = GetAllHomeItems().ToList();
        bool anySelected = items.Any(i => i.IsSelected) || (HomeSelectionRibbon?.SelectedItems.Count ?? 0) > 0;
        if (!anySelected) return false;

        foreach (var item in items)
        {
            item.IsSelected = false;
        }
        HomeSelectionRibbon?.ClearSelection();
        UpdateOpenFileButtonVisibility();
        return true;
    }

    private async void OnPageKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        try
        {
            if (Helpers.MediaFlyoutHelper.IsTextInputFocused(this.XamlRoot, e.OriginalSource))
            {
                return;
            }
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            if (isCtrl && e.Key == Windows.System.VirtualKey.A)
            {
                e.Handled = true;
                foreach (var item in GetAllHomeItems())
                {
                    item.IsSelected = true;
                }
                HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());
                UpdateOpenFileButtonVisibility();
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                if (TryClearSelection())
                {
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Delete)
            {
                var selected = GetAllHomeItems().Where(i => i.IsSelected).ToList();
                if (selected.Count > 0)
                {
                    e.Handled = true;
                    await RemoveSelectedHomeItemsAsync(selected);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnPageKeyDown] error: {ex.Message}");
        }
    }

    public void NotifySelectionChanged()
    {
        HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());
    }

    private void OnMediaCardButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem item)
        {
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool isShift = (shiftState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool hasSelection = HomeSelectionRibbon != null && HomeSelectionRibbon.SelectedItems.Count > 0;

            if (isCtrl || isShift || hasSelection)
            {
                item.IsSelected = !item.IsSelected;
                HomeSelectionRibbon?.UpdateSelection(GetAllHomeItems());
                return;
            }

            ViewModel.PlayTrackCommand.Execute(item);
        }
    }
}



