using System;
using System.ComponentModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Standalone modular selector switching fullscreen controls strictly between
/// Acrylic, Transparent, and Lumen across Settings and the live Fullscreen player.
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
    private EventHandler? _settingsChangedHandler;
    private EventHandler? _advancedColorChangedHandler;
    private EventHandler<HdrStateChangedEventArgs>? _hdrStateChangedHandler;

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
        if (App.Services != null)
        {
            if (_settingsChangedHandler == null)
            {
                _settingsChangedHandler = (_, _) => DispatcherQueue?.TryEnqueue(SyncSelectionVisuals);
                AppServices.Settings.SettingsChanged += _settingsChangedHandler;
            }
            if (_advancedColorChangedHandler == null)
            {
                _advancedColorChangedHandler = (_, _) => DispatcherQueue?.TryEnqueue(SyncSelectionVisuals);
                AppServices.DisplayManager.AdvancedColorInfoChanged += _advancedColorChangedHandler;
            }
            if (_hdrStateChangedHandler == null && App.Services.GetService(typeof(IHdrPipelineService)) is IHdrPipelineService hdrPipeline)
            {
                _hdrStateChangedHandler = (_, _) => DispatcherQueue?.TryEnqueue(SyncSelectionVisuals);
                hdrPipeline.HdrStateChanged += _hdrStateChangedHandler;
            }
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
        if (App.Services != null)
        {
            if (_settingsChangedHandler != null)
            {
                AppServices.Settings.SettingsChanged -= _settingsChangedHandler;
                _settingsChangedHandler = null;
            }
            if (_advancedColorChangedHandler != null)
            {
                AppServices.DisplayManager.AdvancedColorInfoChanged -= _advancedColorChangedHandler;
                _advancedColorChangedHandler = null;
            }
            if (_hdrStateChangedHandler != null)
            {
                if (App.Services.GetService(typeof(IHdrPipelineService)) is IHdrPipelineService hdrPipeline)
                {
                    hdrPipeline.HdrStateChanged -= _hdrStateChangedHandler;
                }
                _hdrStateChangedHandler = null;
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppearanceSettingsViewModel.SelectedFullscreenControlsScheme)
            or nameof(AppearanceSettingsViewModel.SelectedFullscreenControlsSchemeIndex)
            or nameof(AppearanceSettingsViewModel.SelectedLumenPreset)
            or nameof(AppearanceSettingsViewModel.SelectedLumenPresetIndex)
            or nameof(AppearanceSettingsViewModel.IsLumenParametersVisible)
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
            "Lumen" => FullscreenControlsScheme.Lumen,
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

        if (FullAcrylicButton != null) FullAcrylicButton.IsChecked = scheme == FullscreenControlsScheme.Acrylic;
        if (FullTransparentButton != null) FullTransparentButton.IsChecked = scheme == FullscreenControlsScheme.Transparent;
        if (FullLumenButton != null) FullLumenButton.IsChecked = scheme == FullscreenControlsScheme.Lumen;

        if (CompactAcrylicButton != null) CompactAcrylicButton.IsChecked = scheme == FullscreenControlsScheme.Acrylic;
        if (CompactTransparentButton != null) CompactTransparentButton.IsChecked = scheme == FullscreenControlsScheme.Transparent;
        if (CompactLumenButton != null) CompactLumenButton.IsChecked = scheme == FullscreenControlsScheme.Lumen;

        if (CompactSchemeStatusText != null)
        {
            CompactSchemeStatusText.Text = scheme switch
            {
                FullscreenControlsScheme.Transparent => "Transparent",
                FullscreenControlsScheme.Lumen => "Lumen",
                _ => "Acrylic"
            };
        }

        string pipelineText = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            App.Services != null ? AppServices.Settings?.Current : null,
            App.Services != null ? AppServices.DisplayManager : null,
            App.Services?.GetService(typeof(IHdrPipelineService)) as IHdrPipelineService,
            scheme);

        if (FullPipelineStatusText != null) FullPipelineStatusText.Text = pipelineText;
        if (CompactPipelineStatusText != null) CompactPipelineStatusText.Text = pipelineText;
    }
}
