using System;
using System.ComponentModel;
using Lumiere.Domain.Streaming.Models;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Controls;

public sealed partial class LumexStreamFlyout : UserControl
{
    public LumexTelemetryOverlayViewModel ViewModel { get; }

    public LumexStreamFlyout()
    {
        ViewModel = AppServices.LumexTelemetryViewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncQualityRadioSelection();
        SyncHealthDot();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LumexTelemetryOverlayViewModel.SelectedPreference))
        {
            DispatcherQueue?.TryEnqueue(SyncQualityRadioSelection);
        }
        else if (e.PropertyName == nameof(LumexTelemetryOverlayViewModel.HealthState))
        {
            DispatcherQueue?.TryEnqueue(SyncHealthDot);
        }
    }

    private void SyncHealthDot()
    {
        if (HealthDot == null) return;
        string brushKey = ViewModel.HealthState switch
        {
            2 => "SystemFillColorCriticalBrush",
            1 => "SystemFillColorCautionBrush",
            _ => "SystemFillColorSuccessBrush"
        };
        if (Application.Current?.Resources?.TryGetValue(brushKey, out object? val) == true &&
            val is Microsoft.UI.Xaml.Media.Brush brush)
        {
            HealthDot.Fill = brush;
        }
    }

    private void SyncQualityRadioSelection()
    {
        if (QualityOptionsPanel == null) return;
        string target = ViewModel.SelectedPreference.ToString();
        foreach (var child in QualityOptionsPanel.Children)
        {
            if (child is RadioButton rb && rb.Tag is string tag)
            {
                bool shouldCheck = string.Equals(tag, target, StringComparison.Ordinal);
                if (rb.IsChecked != shouldCheck)
                {
                    rb.IsChecked = shouldCheck;
                }
            }
        }
    }

    private async void OnQualityOptionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: string raw } &&
                Enum.TryParse<StreamQualityPreference>(raw, out var preference) &&
                ViewModel.SelectedPreference != preference)
            {
                await ViewModel.SetQualityPreferenceCommand.ExecuteAsync(preference);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Lumex] Quality switch failed: {ex.Message}");
        }
    }
}
