using System;
using System.ComponentModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Standalone modular selector switching fullscreen controls strictly between
/// Acrylic, Transparent, and Glassy across Settings and the live Fullscreen player.
/// </summary>
public sealed partial class FullscreenSchemeControl : UserControl
{
    public static readonly DependencyProperty CompactLayoutProperty =
        DependencyProperty.Register(
            nameof(CompactLayout),
            typeof(bool),
            typeof(FullscreenSchemeControl),
            new PropertyMetadata(false, OnCompactLayoutChanged));

    public bool CompactLayout
    {
        get => (bool)GetValue(CompactLayoutProperty);
        set => SetValue(CompactLayoutProperty, value);
    }

    public AppearanceSettingsViewModel ViewModel => AppServices.SettingsViewModel.Appearance;

    private PropertyChangedEventHandler? _vmChangedHandler;

    public FullscreenSchemeControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => SyncSelectionVisuals();
    }

    private static void OnCompactLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FullscreenSchemeControl ctrl)
        {
            ctrl.UpdateLayoutMode();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_vmChangedHandler == null)
        {
            _vmChangedHandler = OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += _vmChangedHandler;
        }
        UpdateLayoutMode();
        SyncSelectionVisuals();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vmChangedHandler != null)
        {
            ViewModel.PropertyChanged -= _vmChangedHandler;
            _vmChangedHandler = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppearanceSettingsViewModel.SelectedFullscreenControlsScheme)
            or nameof(AppearanceSettingsViewModel.SelectedFullscreenControlsSchemeIndex)
            or nameof(AppearanceSettingsViewModel.SelectedAccentColor)
            or nameof(AppearanceSettingsViewModel.CurrentAccentColor))
        {
            DispatcherQueue?.TryEnqueue(SyncSelectionVisuals);
        }
    }

    private void UpdateLayoutMode()
    {
        if (FullLayoutGrid != null)
        {
            FullLayoutGrid.Visibility = CompactLayout ? Visibility.Collapsed : Visibility.Visible;
        }
        if (CompactLayoutPanel != null)
        {
            CompactLayoutPanel.Visibility = CompactLayout ? Visibility.Visible : Visibility.Collapsed;
        }
        SyncSelectionVisuals();
    }

    private void OnSchemeButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        FullscreenControlsScheme next = tag switch
        {
            "Transparent" => FullscreenControlsScheme.Transparent,
            "Glassy" => FullscreenControlsScheme.Glassy,
            _ => FullscreenControlsScheme.Acrylic
        };

        if (ViewModel.SelectedFullscreenControlsScheme != next)
        {
            ViewModel.SelectedFullscreenControlsScheme = next;
        }
        else
        {
            SyncSelectionVisuals();
        }
    }

    public void SyncSelectionVisuals()
    {
        var scheme = ViewModel?.SelectedFullscreenControlsScheme ?? FullscreenControlsScheme.Acrylic;

        Brush accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            ?? new SolidColorBrush(ThemeHelper.GetAccentPalette(
                AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);
        Brush onAccentBrush = ThemeResourceHelper.GetThemeBrush("TextOnAccentFillColorPrimaryBrush")
            ?? new SolidColorBrush(Colors.White);
        Brush inactiveFg = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
            ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(200, 220, 220, 226));
        Brush transparentBrush = new SolidColorBrush(Colors.Transparent);

        void ApplySegment(Button? btn, TextBlock? label, FontIcon? icon, bool selected)
        {
            if (btn == null) return;
            btn.Background = selected ? accentBrush : transparentBrush;
            if (label != null) label.Foreground = selected ? onAccentBrush : inactiveFg;
            if (icon != null) icon.Foreground = selected ? onAccentBrush : inactiveFg;
        }

        ApplySegment(FullAcrylicButton, FullAcrylicText, FullAcrylicIcon, scheme == FullscreenControlsScheme.Acrylic);
        ApplySegment(FullTransparentButton, FullTransparentText, FullTransparentIcon, scheme == FullscreenControlsScheme.Transparent);
        ApplySegment(FullGlassyButton, FullGlassyText, FullGlassyIcon, scheme == FullscreenControlsScheme.Glassy);

        ApplySegment(CompactAcrylicButton, CompactAcrylicText, null, scheme == FullscreenControlsScheme.Acrylic);
        ApplySegment(CompactTransparentButton, CompactTransparentText, null, scheme == FullscreenControlsScheme.Transparent);
        ApplySegment(CompactGlassyButton, CompactGlassyText, null, scheme == FullscreenControlsScheme.Glassy);

        if (CompactSchemeStatusText != null)
        {
            CompactSchemeStatusText.Text = scheme switch
            {
                FullscreenControlsScheme.Transparent => "Transparent",
                FullscreenControlsScheme.Glassy => "Glassy",
                _ => "Acrylic"
            };
        }

        if (CompactSlidersPanel != null)
        {
            CompactSlidersPanel.Visibility = (CompactLayout && scheme == FullscreenControlsScheme.Glassy)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
