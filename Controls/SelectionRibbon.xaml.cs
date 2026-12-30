using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Controls;

public sealed partial class SelectionRibbon : UserControl
{
    public event EventHandler? PlayRequested;
    public event EventHandler? PlayNextRequested;
    public event EventHandler? AddToQueueRequested;
    public event EventHandler? AddToPlaylistRequested;
    public event EventHandler? SelectAllRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? RemoveRequested;
    public event EventHandler? PropertiesRequested;

    private static readonly List<WeakReference<SelectionRibbon>> _activeRibbons = new();
    private static readonly object _ribbonLock = new();

    private List<MediaItem> _selectedItems = new();
    public IReadOnlyList<MediaItem> SelectedItems => _selectedItems;
    private bool _suppressMasterCheckEvents;
    private ThemeShadow? _ribbonThemeShadow;

    public SelectionRibbon()
    {
        InitializeComponent();
        TrackRibbon(this);
        SizeChanged += (_, e) =>
        {
            UpdateResponsiveRibbon(e.NewSize.Width);
            if (Visibility == Visibility.Visible &&
                (AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica) == Models.AppThemeBackdrop.Lumen)
            {
                RefreshBackdropTheming();
            }
        };
        Loaded += (_, _) => RefreshBackdropTheming();
        Unloaded += (_, _) => ThemeHelper.UpdateHostLumenLens(RibbonGlassHost, false);
    }

    private static void TrackRibbon(SelectionRibbon ribbon)
    {
        lock (_ribbonLock)
        {
            _activeRibbons.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in _activeRibbons)
            {
                if (wr.TryGetTarget(out var existing) && ReferenceEquals(existing, ribbon))
                {
                    return;
                }
            }
            _activeRibbons.Add(new WeakReference<SelectionRibbon>(ribbon));
        }
    }

    public static void RefreshAllSelectionRibbons()
    {
        List<SelectionRibbon> snapshot = new();
        lock (_ribbonLock)
        {
            _activeRibbons.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in _activeRibbons)
            {
                if (wr.TryGetTarget(out var ribbon))
                {
                    snapshot.Add(ribbon);
                }
            }
        }

        foreach (var ribbon in snapshot)
        {
            try { ribbon.RefreshBackdropTheming(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    public void RefreshBackdropTheming()
    {
        if (RibbonCard == null) return;
        try
        {
            var backdrop = AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica;
            var effectiveTheme = ThemeHelper.GetEffectiveElementTheme();

            if (backdrop == Models.AppThemeBackdrop.Lumen && this.Visibility == Visibility.Visible)
            {
                if (App.MainWindowInstance is { IsVideoPlaybackActive: false } mw &&
                    !Services.Display.LumenVideoFrameService.IsHighContrastActive)
                {
                    Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
                }

                ThemeHelper.ResolveWindowedLumenPopupState(
                    RibbonCard,
                    null,
                    out effectiveTheme,
                    out bool forceSmoked,
                    out double readabilityLift,
                    out double minBlurDip);

                if (RibbonCard.RequestedTheme != effectiveTheme)
                {
                    RibbonCard.RequestedTheme = effectiveTheme;
                }
                _ribbonThemeShadow ??= RibbonCard.Shadow as ThemeShadow;
                RibbonCard.Shadow = null;
                RibbonCard.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    effectiveTheme == ElementTheme.Light,
                    forceSmoked || (effectiveTheme == ElementTheme.Dark && readabilityLift > 0.01));
                RibbonCard.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
                ThemeHelper.UpdateHostLumenLens(
                    RibbonGlassHost,
                    true,
                    cornerRadius: 7.0,
                    forceDarkSmokedGlass: forceSmoked,
                    readabilityLift: readabilityLift,
                    materializeOnActivate: true,
                    minimumBlurRadiusDip: minBlurDip);
                Helpers.LumenAppTextStyler.ApplyOrRestore(RibbonCard, enable: true);
            }
            else
            {
                Helpers.LumenAppTextStyler.ApplyOrRestore(RibbonCard, enable: false);
                ThemeHelper.UpdateHostLumenLens(RibbonGlassHost, false);
                if (RibbonCard.Shadow == null)
                {
                    RibbonCard.Shadow = _ribbonThemeShadow ??= new ThemeShadow();
                }
                RibbonCard.RequestedTheme = effectiveTheme;
                RibbonCard.Background = ThemeHelper.GetFlyoutPresenterBackground(backdrop, effectiveTheme, hasSystemBackdrop: true);
                RibbonCard.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void UpdateSelection(IEnumerable<MediaItem> items)
    {
        var allList = items.ToList();
        _selectedItems = allList.Where(i => i.IsSelected).ToList();
        int count = _selectedItems.Count;

        if (count > 0)
        {
            CountTextBlock.Text = count == 1 ? "1 item selected" : $"{count} items selected";

            _suppressMasterCheckEvents = true;
            if (count == allList.Count)
            {
                MasterCheckBox.IsChecked = true;
            }
            else
            {
                MasterCheckBox.IsChecked = null; // Indeterminate
            }
            _suppressMasterCheckEvents = false;

            if (PropertiesButton != null)
            {
                PropertiesButton.Visibility = count == 1 ? Visibility.Visible : Visibility.Collapsed;
            }

            ShowRibbon();
        }
        else
        {
            _suppressMasterCheckEvents = true;
            MasterCheckBox.IsChecked = false;
            _suppressMasterCheckEvents = false;

            if (PropertiesButton != null)
            {
                PropertiesButton.Visibility = Visibility.Collapsed;
            }

            HideRibbon();
        }
    }

    public void ShowRibbon()
    {
        this.Opacity = 1.0;
        this.Visibility = Visibility.Visible;
        RefreshBackdropTheming();
    }

    public void HideRibbon()
    {
        this.Visibility = Visibility.Collapsed;
        ThemeHelper.UpdateHostLumenLens(RibbonGlassHost, false);
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PlayRequested != null)
            {
                PlayRequested.Invoke(this, EventArgs.Empty);
            }
            else if (_selectedItems.Count > 0)
            {
                AppServices.PlaybackViewModel.SetQueue(_selectedItems, 0);
                ClearSelection();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SelectionRibbon.OnPlayClick] error: {ex.Message}");
        }
    }

    private void OnPlayNextClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PlayNextRequested != null)
            {
                PlayNextRequested.Invoke(this, EventArgs.Empty);
            }
            else if (_selectedItems.Count > 0)
            {
                AppServices.PlaybackViewModel.PlayNextRange(_selectedItems);
                ClearSelection();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SelectionRibbon.OnPlayNextClick] error: {ex.Message}");
        }
    }

    private void OnAddToQueueClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AddToQueueRequested != null)
            {
                AddToQueueRequested.Invoke(this, EventArgs.Empty);
            }
            else if (_selectedItems.Count > 0)
            {
                AppServices.PlaybackViewModel.EnqueueRange(_selectedItems);
                ClearSelection();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SelectionRibbon.OnAddToQueueClick] error: {ex.Message}");
        }
    }

    private async void OnAddToPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AddToPlaylistRequested != null)
            {
                AddToPlaylistRequested.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_selectedItems.Count == 0) return;

            var flyout = new MenuFlyout();
            FlyoutHelper.SetFollowBackdrop(flyout, true);

            if (Application.Current?.Resources?.TryGetValue("CinematicMenuFlyoutPresenterStyle", out var styleObj) == true && styleObj is Style cinematicStyle)
            {
                flyout.MenuFlyoutPresenterStyle = cinematicStyle;
            }

            flyout.Opening += (s, e) =>
            {
                ThemeHelper.ApplySystemBackdropToFlyout(flyout);
                ThemeHelper.ApplyDarkThemeToMenuFlyout(flyout);
                ThemeHelper.UpdateFlyoutPresenterInstance(flyout);
            };

            flyout.Opened += (s, e) =>
            {
                ThemeHelper.UpdateFlyoutPresenterInstance(flyout);
            };

            var playlists = MediaLibraryService.Playlists;

            if (playlists.Count > 0)
            {
                foreach (var playlist in playlists)
                {
                    var plItem = new MenuFlyoutItem
                    {
                        Text = playlist.Name,
                        Icon = new FontIcon { Glyph = "\uE93C" }
                    };
                    var targetPl = playlist;
                    var itemsSnapshot = _selectedItems.ToList();
                    plItem.Click += async (s, args) =>
                    {
                        try
                        {
                            await MediaLibraryService.AddTracksToPlaylistAsync(targetPl.Id, itemsSnapshot);
                            ClearSelection();
                            ClearRequested?.Invoke(this, EventArgs.Empty);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[SelectionRibbon] AddTracksToPlaylistAsync error: {ex.Message}");
                        }
                    };
                    flyout.Items.Add(plItem);
                }
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            var newPlItem = new MenuFlyoutItem
            {
                Text = "New playlist...",
                Icon = new FontIcon { Glyph = "\uE710" }
            };
            var itemsForDialog = _selectedItems.ToList();
            newPlItem.Click += async (s, args) =>
            {
                try
                {
                    bool created = await MediaFlyoutHelper.ShowNewPlaylistDialogAsync(itemsForDialog, this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot);
                    if (created)
                    {
                        ClearSelection();
                        ClearRequested?.Invoke(this, EventArgs.Empty);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[SelectionRibbon] ShowNewPlaylistDialogAsync error: {ex.Message}");
                }
            };
            flyout.Items.Add(newPlItem);

            flyout.ShowAt(AddToPlaylistButton);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnAddToPlaylistClick] error: {ex.Message}");
        }
    }

    private void OnMasterCheckBoxChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressMasterCheckEvents) return;
        SelectAllRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnMasterCheckBoxUnchecked(object sender, RoutedEventArgs e)
    {
        if (_suppressMasterCheckEvents) return;
        ClearSelection();
        ClearRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void OnPropertiesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PropertiesRequested != null)
            {
                PropertiesRequested.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_selectedItems.Count > 0)
            {
                await MediaFlyoutHelper.ShowPropertiesDialogAsync(_selectedItems[0], this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnPropertiesClick] error: {ex.Message}");
        }
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        SelectAllRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (RemoveRequested != null)
            {
                RemoveRequested.Invoke(this, EventArgs.Empty);
            }
            else if (_selectedItems.Count > 0)
            {
                var itemsSnapshot = _selectedItems.ToList();
                string label = itemsSnapshot.Count == 1 ? $"\"{itemsSnapshot[0].Title}\"" : $"{itemsSnapshot.Count} selected items";
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Remove selected items?",
                    $"Remove {label} from your library? Files on disk will not be deleted.");
                if (!confirmed) return;

                await MediaLibraryService.RemoveTracksAsync(itemsSnapshot);
                ClearSelection();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SelectionRibbon.OnRemoveClick] error: {ex.Message}");
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ClearSelection();
        ClearRequested?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        foreach (var item in _selectedItems)
        {
            item.IsSelected = false;
        }
        _selectedItems.Clear();
        _suppressMasterCheckEvents = true;
        if (MasterCheckBox != null) MasterCheckBox.IsChecked = false;
        _suppressMasterCheckEvents = false;
        HideRibbon();
    }

    private int _lastRibbonMode = -1;

    private void UpdateResponsiveRibbon(double width)
    {
        if (width <= 0) return;

        int mode = width < 520.0 ? 0 : (width < 820.0 ? 1 : 2);
        if (_lastRibbonMode == mode) return;
        _lastRibbonMode = mode;

        bool isCompact = mode <= 1;
        bool isUltraCompact = mode == 0;

        if (RibbonGrid != null) RibbonGrid.ColumnSpacing = isUltraCompact ? 6 : (isCompact ? 12 : 24);
        if (ActionButtonsPanel != null) ActionButtonsPanel.Spacing = isUltraCompact ? 3 : (isCompact ? 4 : 8);

        var textVis = isCompact ? Visibility.Collapsed : Visibility.Visible;
        if (PlayNextText != null) PlayNextText.Visibility = textVis;
        if (QueueText != null) QueueText.Visibility = textVis;
        if (AddToPlaylistText != null) AddToPlaylistText.Visibility = textVis;
        if (RemoveText != null) RemoveText.Visibility = textVis;
        if (PropertiesText != null) PropertiesText.Visibility = textVis;

        var ultraCompactPadding = new Thickness(6, 0, 6, 0);
        var compactPadding = new Thickness(9, 0, 9, 0);
        var normalPadding = new Thickness(13, 0, 13, 0);
        var padding = isUltraCompact ? ultraCompactPadding : (isCompact ? compactPadding : normalPadding);

        if (PlayButton != null) PlayButton.Padding = isUltraCompact ? new Thickness(10, 0, 10, 0) : (isCompact ? new Thickness(12, 0, 12, 0) : new Thickness(16, 0, 16, 0));
        if (PlayNextButton != null) PlayNextButton.Padding = padding;
        if (AddToQueueButton != null) AddToQueueButton.Padding = padding;
        if (AddToPlaylistButton != null) AddToPlaylistButton.Padding = padding;
        if (RemoveButton != null) RemoveButton.Padding = padding;
        if (PropertiesButton != null) PropertiesButton.Padding = padding;

        if (CountTextBlock != null)
        {
            CountTextBlock.FontSize = isUltraCompact ? 12 : 14;
        }
        if (ClearButton != null)
        {
            ClearButton.FontSize = isUltraCompact ? 12 : 14;
            ClearButton.Padding = isUltraCompact ? new Thickness(4, 2, 4, 2) : new Thickness(8, 4, 8, 4);
        }
    }
}
