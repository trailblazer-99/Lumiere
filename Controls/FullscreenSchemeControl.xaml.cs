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
            or nameof(AppearanceSettingsViewModel.SelectedGlassyPreset)
            or nameof(AppearanceSettingsViewModel.SelectedGlassyPresetIndex)
            or nameof(AppearanceSettingsViewModel.IsLiquidGlassParametersVisible)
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

    private void OnGlassyPresetButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        GlassyStylePreset next = tag switch
        {
            "Balanced" => GlassyStylePreset.Balanced,
            "Frosted" => GlassyStylePreset.Frosted,
            _ => GlassyStylePreset.PureCrystal
        };

        if (ViewModel.SelectedGlassyPreset != next)
        {
            ViewModel.SelectedGlassyPreset = next;
        }
        else
        {
            SyncSelectionVisuals();
        }
    }

    public void SyncSelectionVisuals()
    {
        var scheme = ViewModel?.SelectedFullscreenControlsScheme ?? FullscreenControlsScheme.Acrylic;

        if (FullAcrylicButton != null) FullAcrylicButton.IsChecked = scheme == FullscreenControlsScheme.Acrylic;
        if (FullTransparentButton != null) FullTransparentButton.IsChecked = scheme == FullscreenControlsScheme.Transparent;
        if (FullGlassyButton != null) FullGlassyButton.IsChecked = scheme == FullscreenControlsScheme.Glassy;

        if (CompactAcrylicButton != null) CompactAcrylicButton.IsChecked = scheme == FullscreenControlsScheme.Acrylic;
        if (CompactTransparentButton != null) CompactTransparentButton.IsChecked = scheme == FullscreenControlsScheme.Transparent;
        if (CompactGlassyButton != null) CompactGlassyButton.IsChecked = scheme == FullscreenControlsScheme.Glassy;

        if (CompactSchemeStatusText != null)
        {
            CompactSchemeStatusText.Text = scheme switch
            {
                FullscreenControlsScheme.Transparent => "Transparent",
                FullscreenControlsScheme.Glassy => "Glassy",
                _ => "Acrylic"
            };
        }

        var preset = ViewModel?.SelectedGlassyPreset ?? GlassyStylePreset.PureCrystal;
        string presetDesc = ViewModel?.SelectedGlassyPresetDescription ?? "Zero-blur refracting crystal glass with smart adaptive legibility.";
        bool showFullPreset = !CompactLayout && (ViewModel?.IsLiquidGlassParametersVisible == true);

        if (FullGlassyPresetGrid != null)
        {
            FullGlassyPresetGrid.Visibility = showFullPreset ? Visibility.Visible : Visibility.Collapsed;
        }
        if (FullPresetPureCrystalButton != null) FullPresetPureCrystalButton.IsChecked = preset == GlassyStylePreset.PureCrystal;
        if (FullPresetBalancedButton != null) FullPresetBalancedButton.IsChecked = preset == GlassyStylePreset.Balanced;
        if (FullPresetFrostedButton != null) FullPresetFrostedButton.IsChecked = preset == GlassyStylePreset.Frosted;
        if (FullGlassyPresetDescriptionText != null) FullGlassyPresetDescriptionText.Text = presetDesc;

        if (CompactPresetPureCrystalButton != null) CompactPresetPureCrystalButton.IsChecked = preset == GlassyStylePreset.PureCrystal;
        if (CompactPresetBalancedButton != null) CompactPresetBalancedButton.IsChecked = preset == GlassyStylePreset.Balanced;
        if (CompactPresetFrostedButton != null) CompactPresetFrostedButton.IsChecked = preset == GlassyStylePreset.Frosted;
        if (CompactGlassyPresetDescriptionText != null) CompactGlassyPresetDescriptionText.Text = presetDesc;

        if (CompactPresetPanel != null)
        {
            CompactPresetPanel.Visibility = (CompactLayout && scheme == FullscreenControlsScheme.Glassy)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
