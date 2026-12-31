using System;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace LumiereMediaPlayer.Pages;

public sealed partial class MusicLibraryPage : Page
{
    public MusicLibraryViewModel ViewModel { get; } = AppServices.MusicLibraryViewModel;
    private string? _initialSearchQuery;
    private DataTemplate? _wideTrackTemplate;
    private DataTemplate? _compactTrackTemplate;
    private bool _isCompactLayout = false;
    private bool _isUpdatingSelectAll = false;
    private Controls.LumenPageSceneHost? _sceneHost;

    public MusicLibraryPage()
    {
        InitializeComponent();
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => TrackListView);
        this.Loaded += (s, e) =>
        {
            ComboBoxHelper.ApplyBackdropToVisualTree(this);
            UpdateLayoutForWidth(this.ActualWidth);
            _sceneHost?.Attach();
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                UpdateLayoutForWidth(this.ActualWidth);
                _sceneHost?.MarkDirty();
            });
        };
        this.Unloaded += (_, _) => _sceneHost?.Detach();
        this.SizeChanged += OnPageSizeChanged;
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLayoutForWidth(e.NewSize.Width);
        _sceneHost?.MarkDirty();
    }

    private void UpdateLayoutForWidth(double width)
    {
        if (width <= 0)
        {
            width = this.ActualWidth;
            if (width <= 0 && PageContent != null) width = PageContent.ActualWidth;
            if (width <= 0 && App.MainWindowInstance?.ContentFrame != null) width = App.MainWindowInstance.ContentFrame.ActualWidth;
            if (width <= 0 && App.MainWindowInstance != null) width = App.MainWindowInstance.Bounds.Width;
            if (width <= 0) return;
        }
        bool shouldBeCompact = width <= 720;
        bool shouldBeNarrowHeader = width < 960;

        VisualStateManager.GoToState(this, shouldBeNarrowHeader ? "NarrowHeader" : "WideHeader", true);

        _wideTrackTemplate ??= (DataTemplate)Resources["WideTrackTemplate"];
        _compactTrackTemplate ??= (DataTemplate)Resources["CompactTrackTemplate"];

        if (_isCompactLayout != shouldBeCompact || TrackListView.ItemTemplate == null)
        {
            _isCompactLayout = shouldBeCompact;
            TrackListView.ItemTemplate = shouldBeCompact ? _compactTrackTemplate : _wideTrackTemplate;
        }

        if (HeaderColArtist != null && HeaderColAlbum != null && HeaderColTime != null)
        {
            if (shouldBeCompact)
            {
                HeaderColArtist.Width = new GridLength(0);
                HeaderColAlbum.Width = new GridLength(0);
                HeaderColTime.Width = GridLength.Auto;
                if (HeaderArtistText != null) HeaderArtistText.Visibility = Visibility.Collapsed;
                if (HeaderAlbumText != null) HeaderAlbumText.Visibility = Visibility.Collapsed;
                if (HeaderTitleText != null) HeaderTitleText.Text = "TRACK";
            }
            else
            {
                HeaderColArtist.Width = new GridLength(180);
                HeaderColAlbum.Width = new GridLength(180);
                HeaderColTime.Width = new GridLength(70);
                if (HeaderArtistText != null) HeaderArtistText.Visibility = Visibility.Visible;
                if (HeaderAlbumText != null) HeaderAlbumText.Visibility = Visibility.Visible;
                if (HeaderTitleText != null) HeaderTitleText.Text = "TITLE";
            }
        }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        this.KeyDown -= OnPageKeyDown;
        this.KeyDown += OnPageKeyDown;

        if (e.Parameter is string query && !string.IsNullOrWhiteSpace(query))
        {
            _initialSearchQuery = query;
        }
        _sceneHost?.Attach();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        this.KeyDown -= OnPageKeyDown;
        _sceneHost?.Detach();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MusicLibraryViewModel.Tracks))
        {
            DispatcherQueue.TryEnqueue(UpdateEmptyState);
        }
    }

    private void UpdateEmptyState()
    {
        if (MusicEmptyState == null || TrackListBorder == null) return;
        bool hasTracks = ViewModel.Tracks.Count > 0;
        TrackListBorder.Visibility = hasTracks ? Visibility.Visible : Visibility.Collapsed;
        MusicEmptyState.Visibility = hasTracks ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Tracks.Any(t => t.IsSelected))
        {
            foreach (var track in ViewModel.Tracks)
            {
                track.IsSelected = false;
            }
            MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
            SetSelectAllCheckBoxState(false);
        }

        UpdateEmptyState();
        UpdateLayoutForWidth(this.ActualWidth);
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            UpdateLayoutForWidth(this.ActualWidth);
        });
        PageContent.Opacity = 1.0;
        try
        {
            AiSearchToggle.IsChecked = AppServices.Settings.Current.AiSemanticSearchEnabled;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (!string.IsNullOrWhiteSpace(_initialSearchQuery))
        {
            string q = _initialSearchQuery;
            _initialSearchQuery = null;
            if (SearchBox != null) SearchBox.Text = q;
            if (AiSearchToggle != null) AiSearchToggle.IsChecked = true;
            _ = ViewModel.SearchLibraryAsync(q, useAi: true, debounce: false);
        }
    }

    private void OnSearchBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not AutoSuggestBox box || !string.IsNullOrWhiteSpace(box.Text))
        {
            if (sender is AutoSuggestBox nonEmptyBox) nonEmptyBox.ItemsSource = null;
            return;
        }
        var recent = Services.Search.SearchHistoryService.GetRecentQueries();
        box.ItemsSource = recent.Count > 0 ? recent : null;
        if (recent.Count > 0) box.IsSuggestionListOpen = true;
    }

    private async void OnSearchBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        try
        {
            try
            {
                if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    if (string.IsNullOrWhiteSpace(sender.Text))
                    {
                        var recent = Services.Search.SearchHistoryService.GetRecentQueries();
                        sender.ItemsSource = recent.Count > 0 ? recent : null;
                    }
                    else
                    {
                        sender.ItemsSource = null;
                    }
                    bool useAi = AiSearchToggle?.IsChecked == true;
                    await ViewModel.SearchLibraryAsync(sender.Text, useAi);
                    UpdateSavePlaylistButtonVisibility();
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnSearchBoxTextChanged: {ex.Message}");
        }
    }

    private async void OnSearchBoxQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs e)
    {
        try
        {
            try
            {
                string submittedQuery = e.ChosenSuggestion as string ?? e.QueryText ?? sender.Text;
                Services.Search.SearchHistoryService.RecordQuery(submittedQuery);
                sender.ItemsSource = null;
                bool useAi = AiSearchToggle?.IsChecked == true;
                await ViewModel.SearchLibraryAsync(submittedQuery, useAi);
                UpdateSavePlaylistButtonVisibility();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnSearchBoxQuerySubmitted: {ex.Message}");
        }
    }

    private async void OnAiSearchToggleChecked(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                if (AiSearchIcon != null)
                {
                    AiSearchIcon.Foreground = LumiereMediaPlayer.Helpers.SpringAnimationHelper.GetAiCheckedIconBrush();
                }
                LumiereMediaPlayer.Helpers.SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, true);
                if (SearchBox != null)
                {
                    SearchBox.PlaceholderText = "Describe what you want to hear...";
                    if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                    {
                        await ViewModel.SearchLibraryAsync(SearchBox.Text, true);
                    }
                }
                UpdateSavePlaylistButtonVisibility();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnAiSearchToggleChecked: {ex.Message}");
        }
    }

    private async void OnAiSearchToggleUnchecked(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                if (AiSearchIcon != null)
                {
                    AiSearchIcon.Foreground = LumiereMediaPlayer.Helpers.SpringAnimationHelper.GetAiUncheckedIconBrush();
                }
                LumiereMediaPlayer.Helpers.SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, false);
                if (SearchBox != null)
                {
                    SearchBox.PlaceholderText = "Search collection...";
                    if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                    {
                        await ViewModel.SearchLibraryAsync(SearchBox.Text, false);
                    }
                }
                UpdateSavePlaylistButtonVisibility();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnAiSearchToggleUnchecked: {ex.Message}");
        }
    }

    private void UpdateSavePlaylistButtonVisibility()
    {
        if (SaveAiPlaylistButton != null && AiSearchToggle != null && SearchBox != null)
        {
            bool shouldShow = AiSearchToggle.IsChecked == true && !string.IsNullOrWhiteSpace(SearchBox.Text) && ViewModel.Tracks.Count > 0;
            SaveAiPlaylistButton.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void OnSaveAiPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                if (ViewModel.Tracks.Count == 0 || string.IsNullOrWhiteSpace(SearchBox.Text)) return;

                string playlistName = $"AI: {SearchBox.Text}";
                string description = $"Dynamically generated smart playlist for query: \"{SearchBox.Text}\"";

                await MediaLibraryService.CreatePlaylistAsync(playlistName, description, ViewModel.Tracks.ToList());

                await AppServices.Dialogs.ShowMessageAsync(
                    "AI Playlist Created",
                    $"Successfully generated smart playlist \"{playlistName}\" with {ViewModel.Tracks.Count} tracks.",
                    "OK",
                    this.XamlRoot);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnSaveAiPlaylistClick: {ex.Message}");
        }
    }

    private void OnTrackCheckBoxClicked(object sender, RoutedEventArgs e)
    {
        OnTrackCheckBoxChanged(sender, e);
    }

    private void SetSelectAllCheckBoxState(bool? isChecked)
    {
        if (HeaderSelectAllCheckBox == null) return;
        _isUpdatingSelectAll = true;
        try
        {
            HeaderSelectAllCheckBox.IsChecked = isChecked;
        }
        finally
        {
            _isUpdatingSelectAll = false;
        }
    }

    private void OnTrackCheckBoxChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelectAll) return;
        MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
        if (HeaderSelectAllCheckBox != null)
        {
            int selectedCount = ViewModel.Tracks.Count(t => t.IsSelected);
            if (selectedCount == 0) SetSelectAllCheckBoxState(false);
            else if (selectedCount == ViewModel.Tracks.Count) SetSelectAllCheckBoxState(true);
            else SetSelectAllCheckBoxState(null);
        }
    }

    private void OnHeaderSelectAllChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelectAll) return;
        _isUpdatingSelectAll = true;
        try
        {
            foreach (var t in ViewModel.Tracks) t.IsSelected = true;
        }
        finally
        {
            _isUpdatingSelectAll = false;
        }
        MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
    }

    private void OnHeaderSelectAllUnchecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelectAll) return;
        _isUpdatingSelectAll = true;
        try
        {
            foreach (var t in ViewModel.Tracks) t.IsSelected = false;
        }
        finally
        {
            _isUpdatingSelectAll = false;
        }
        MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
    }

    private void OnMusicPlayRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.Tracks.Where(t => t.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.SetQueue(selected, 0);
            MusicSelectionRibbon?.ClearSelection();
            SetSelectAllCheckBoxState(false);
        }
    }

    private void OnMusicPlayNextRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.Tracks.Where(t => t.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.PlayNextRange(selected);
            MusicSelectionRibbon?.ClearSelection();
            SetSelectAllCheckBoxState(false);
        }
    }

    private void OnMusicAddToQueueRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.Tracks.Where(t => t.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.EnqueueRange(selected);
            MusicSelectionRibbon?.ClearSelection();
            SetSelectAllCheckBoxState(false);
        }
    }

    private void OnMusicSelectAllRequested(object? sender, EventArgs e)
    {
        foreach (var t in ViewModel.Tracks) t.IsSelected = true;
        MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
        SetSelectAllCheckBoxState(true);
    }

    private void OnMusicClearRequested(object? sender, EventArgs e)
    {
        foreach (var t in ViewModel.Tracks) t.IsSelected = false;
        MusicSelectionRibbon?.ClearSelection();
        SetSelectAllCheckBoxState(false);
    }

    private async void OnMusicRemoveRequested(object? sender, EventArgs e)
    {
        try
        {
            var selected = ViewModel.Tracks.Where(t => t.IsSelected).ToList();
            if (selected.Count > 0)
            {
                string label = selected.Count == 1 ? $"\"{selected[0].Title}\"" : $"{selected.Count} selected tracks";
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Remove tracks from library?",
                    $"Remove {label} from your library? Files on disk will not be deleted.");
                if (!confirmed) return;

                await MediaLibraryService.RemoveTracksAsync(selected);
                MusicSelectionRibbon?.ClearSelection();
                SetSelectAllCheckBoxState(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnMusicRemoveRequested] error: {ex.Message}");
        }
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        var cur = source;
        while (cur != null)
        {
            if (cur is CheckBox or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
            cur = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnTrackRowTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is MediaItem track)
        {
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool isShift = (shiftState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool hasSelection = MusicSelectionRibbon != null && MusicSelectionRibbon.SelectedItems.Count > 0;

            if (isCtrl || isShift || hasSelection)
            {
                track.IsSelected = !track.IsSelected;
                MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
                if (HeaderSelectAllCheckBox != null)
                {
                    int selectedCount = ViewModel.Tracks.Count(t => t.IsSelected);
                    if (selectedCount == 0) SetSelectAllCheckBoxState(false);
                    else if (selectedCount == ViewModel.Tracks.Count) SetSelectAllCheckBoxState(true);
                    else SetSelectAllCheckBoxState(null);
                }
                e.Handled = true;
                return;
            }

            ViewModel.PlayTrackCommand.Execute(track);
            e.Handled = true;
        }
    }

    private void OnTrackMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement btn && btn.DataContext is MediaItem item)
        {
            var flyout = Helpers.MediaFlyoutHelper.CreateMediaFlyout(item, btn, OnMusicFlyoutSelectionChanged);
            flyout.ShowAt(btn);
        }
    }

    private void OnTrackRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is MediaItem item)
        {
            var flyout = Helpers.MediaFlyoutHelper.CreateMediaFlyout(item, element, OnMusicFlyoutSelectionChanged);
            flyout.ShowAt(element, e.GetPosition(element));
            e.Handled = true;
        }
    }

    private void OnMusicFlyoutSelectionChanged()
    {
        MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
        if (HeaderSelectAllCheckBox != null)
        {
            int selectedCount = ViewModel.Tracks.Count(t => t.IsSelected);
            if (selectedCount == 0) SetSelectAllCheckBoxState(false);
            else if (selectedCount == ViewModel.Tracks.Count) SetSelectAllCheckBoxState(true);
            else SetSelectAllCheckBoxState(null);
        }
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
                foreach (var t in ViewModel.Tracks)
                {
                    t.IsSelected = true;
                }
                MusicSelectionRibbon?.UpdateSelection(ViewModel.Tracks);
                SetSelectAllCheckBoxState(true);
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                bool anySelected = ViewModel.Tracks.Any(t => t.IsSelected) || (MusicSelectionRibbon?.SelectedItems.Count ?? 0) > 0;
                if (anySelected)
                {
                    e.Handled = true;
                    foreach (var t in ViewModel.Tracks)
                    {
                        t.IsSelected = false;
                    }
                    MusicSelectionRibbon?.ClearSelection();
                    SetSelectAllCheckBoxState(false);
                }
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Delete)
            {
                var selected = ViewModel.Tracks.Where(t => t.IsSelected).ToList();
                if (selected.Count > 0)
                {
                    e.Handled = true;
                    string label = selected.Count == 1 ? $"\"{selected[0].Title}\"" : $"{selected.Count} selected tracks";
                    bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                        this.XamlRoot,
                        "Remove tracks from library?",
                        $"Remove {label} from your library? Files on disk will not be deleted.");
                    if (!confirmed) return;

                    await MediaLibraryService.RemoveTracksAsync(selected);
                    MusicSelectionRibbon?.ClearSelection();
                    SetSelectAllCheckBoxState(false);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnPageKeyDown] error: {ex.Message}");
        }
    }

    private void OnGenreButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string genre)
        {
            ViewModel.SelectedGenre = genre;
        }
    }
}
