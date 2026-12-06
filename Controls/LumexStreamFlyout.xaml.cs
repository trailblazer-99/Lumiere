using System;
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
    }

    private async void OnQualityOptionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: string raw } &&
                Enum.TryParse<StreamQualityPreference>(raw, out var preference))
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
