using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.ViewModels;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingSportsPage : Page, ILumenOverlayRefreshable
    {
        public StreamingSportsViewModel ViewModel { get; }
        private long _detailsVisibilityCallbackToken;
        private bool _detailsModalPaused;
        private LumiereMediaPlayer.Controls.LumenPageSceneHost? _sceneHost;

        public StreamingSportsPage()
        {
            ViewModel = AppServices.StreamingSportsViewModel;
            this.InitializeComponent();
            _sceneHost = new LumiereMediaPlayer.Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => SportsContentContainer);
            this.KeyDown += OnPageKeyDown;
            this.Unloaded += OnUnloaded;
            this.Loaded += (_, _) => RefreshDetailsOverlayLumenChrome();
            if (DetailsOverlay != null)
            {
                _detailsVisibilityCallbackToken = DetailsOverlay.RegisterPropertyChangedCallback(
                    UIElement.VisibilityProperty,
                    (_, _) => RefreshDetailsOverlayLumenChrome());
            }
            if (DetailsSheetBorder != null)
            {
                DetailsSheetBorder.SizeChanged += OnDetailsSheetSizeChanged;
            }
        }

        private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Escape && ViewModel.IsDetailsOpen)
            {
                ViewModel.CloseDetails();
                e.Handled = true;
            }
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);
                this.KeyDown -= OnPageKeyDown;
                this.KeyDown += OnPageKeyDown;
                _sceneHost?.Attach();
                await ViewModel.LoadEventsAsync();
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    UpdateLeagueFilterChips();
                    _sceneHost?.MarkDirty();
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingSportsPage] OnNavigatedTo error: {ex.Message}");
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            this.KeyDown -= OnPageKeyDown;
            _sceneHost?.Detach();
            ThemeHelper.UpdateHostLumenLens(DetailsPanelGlassHost, false);
            SetDetailsModalPaused(false);
            try
            {
                ViewModel.CancelLoading();
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= OnUnloaded;
            this.KeyDown -= OnPageKeyDown;
            _sceneHost?.Detach();
            if (DetailsOverlay != null && _detailsVisibilityCallbackToken != 0)
            {
                DetailsOverlay.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _detailsVisibilityCallbackToken);
                _detailsVisibilityCallbackToken = 0;
            }
            if (DetailsSheetBorder != null)
            {
                DetailsSheetBorder.SizeChanged -= OnDetailsSheetSizeChanged;
            }
            ThemeHelper.UpdateHostLumenLens(DetailsPanelGlassHost, false);
            SetDetailsModalPaused(false);
        }

        private void SetDetailsModalPaused(bool paused)
        {
            if (_detailsModalPaused == paused) return;
            _detailsModalPaused = paused;
            if (paused)
            {
                Services.Display.LumenUiBackdropService.Instance.IncrementInPageModalOpen();
            }
            else
            {
                Services.Display.LumenUiBackdropService.Instance.DecrementInPageModalOpen();
            }
        }

        public void RefreshLumenOverlays() => RefreshDetailsOverlayLumenChrome();

        private void OnDetailsSheetSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (DetailsOverlay?.Visibility == Visibility.Visible)
            {
                RefreshDetailsOverlayLumenChrome();
            }
        }

        private void RefreshDetailsOverlayLumenChrome()
        {
            if (DetailsOverlay == null || DetailsSheetBorder == null || DetailsPanelGlassHost == null) return;

            bool isVisible = this.IsLoaded && DetailsOverlay.Visibility == Visibility.Visible;
            SetDetailsModalPaused(isVisible);
            ThemeHelper.ApplyWindowedFloatingSurfaceLumenChrome(
                DetailsSheetBorder,
                DetailsPanelGlassHost,
                isVisible: isVisible,
                cornerRadius: 0.0,
                customCornerRadius: new CornerRadius(11.0, 0.0, 0.0, 11.0),
                bevelEdges: LensBevelEdges.Left | LensBevelEdges.Top | LensBevelEdges.Bottom,
                fallbackBackground: ThemeResourceHelper.GetThemeBrush("LayerFillColorDefaultBrush"),
                fallbackBorder: ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"));
        }

        private void OnSportsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            ViewModel.SearchText = args.QueryText ?? sender.Text ?? string.Empty;
            _ = ViewModel.LoadEventsAsync();
        }

        private void OnSportsSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                ViewModel.SearchText = sender.Text ?? string.Empty;
            }
        }

        private void OnLeagueFilterClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string league)
            {
                ViewModel.SelectLeague(league);
                UpdateLeagueFilterChips(league);
            }
        }

        private void UpdateLeagueFilterChips(string? selectedLeague = null)
        {
            try
            {
                string target = selectedLeague ?? ViewModel.SelectedLeague;
                if (LeagueFilterItemsControl == null) return;

                for (int i = 0; i < ViewModel.AvailableLeagues.Count; i++)
                {
                    if (LeagueFilterItemsControl.ContainerFromIndex(i) is FrameworkElement container)
                    {
                        Button? btn = container as Button ?? FindChild<Button>(container);
                        if (btn != null && btn.Tag is string l)
                        {
                            bool isSel = string.Equals(l, target, StringComparison.OrdinalIgnoreCase);
                            if (Application.Current.Resources.TryGetValue(isSel ? "AccentButtonStyle" : "DefaultButtonStyle", out var styleObj) && styleObj is Style style)
                            {
                                btn.Style = style;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private async void OnMatchCardTapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) != null)
                {
                    return;
                }

                if (sender is FrameworkElement elem && elem.DataContext is WatchmodeLiveEvent ev)
                {
                    await ViewModel.SelectEventAsync(ev);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingSportsPage] OnMatchCardTapped error: {ex.Message}");
            }
        }

        private static Button? FindParentButton(DependencyObject? current)
        {
            while (current != null)
            {
                if (current is Button btn) return btn;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var found = FindChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        private async void OnViewStreamsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button btn && btn.Tag is WatchmodeLiveEvent ev)
                {
                    await ViewModel.SelectEventAsync(ev);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingSportsPage] OnViewStreamsClick error: {ex.Message}");
            }
        }

        private void OnToggleFavoriteClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is WatchmodeTeam team)
            {
                ViewModel.ToggleFavoriteTeam(team);
            }
        }

        private void OnCloseDetailsClick(object sender, RoutedEventArgs e)
        {
            ViewModel.CloseDetails();
        }

        private void OnDetailsScrimTapped(object sender, TappedRoutedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailsOverlay))
            {
                ViewModel.CloseDetails();
            }
        }

        private async void OnOpenStreamSourceClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is Button btn && btn.Tag is WatchmodeLiveSource source)
                {
                    await ViewModel.OpenSourceAsync(source);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingSportsPage] OnOpenStreamSourceClick error: {ex.Message}");
            }
        }
    }
}
