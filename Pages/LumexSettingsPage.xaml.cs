using LumiereMediaPlayer.Helpers;
using System;
using System.ComponentModel;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Pages;

public sealed partial class LumexSettingsPage : Page
{
    private bool _subscribed;
    private Controls.LumenPageSceneHost? _sceneHost;
    public LumexViewModel ViewModel { get; }

    public LumexSettingsPage()
    {
        ViewModel = AppServices.LumexViewModel;
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => SettingsScrollViewer);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LumexViewModel.StatusMessage))
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                SettingsStatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
            });
        }
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_subscribed)
            {
                ViewModel.PropertyChanged += OnViewModelPropertyChanged;
                _subscribed = true;
            }
            AttachRepeaters();
            _sceneHost?.Attach();
            SettingsStatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
            await ViewModel.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _sceneHost?.Detach();
        DetachRepeaters();
        if (_subscribed)
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribed = false;
        }
    }

    private void AttachRepeaters()
    {
        try
        {
            if (ShareRootsRepeater != null && !ReferenceEquals(ShareRootsRepeater.ItemsSource, ViewModel.ShareRoots))
            {
                ShareRootsRepeater.ItemsSource = ViewModel.ShareRoots;
            }
            if (SettingsTrustedPeersRepeater != null && !ReferenceEquals(SettingsTrustedPeersRepeater.ItemsSource, ViewModel.TrustedPeers))
            {
                SettingsTrustedPeersRepeater.ItemsSource = ViewModel.TrustedPeers;
            }
            if (SettingsActiveViewersRepeater != null && !ReferenceEquals(SettingsActiveViewersRepeater.ItemsSource, ViewModel.ActiveViewers))
            {
                SettingsActiveViewersRepeater.ItemsSource = ViewModel.ActiveViewers;
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void DetachRepeaters()
    {
        try
        {
            if (ShareRootsRepeater != null) ShareRootsRepeater.ItemsSource = null;
            if (SettingsTrustedPeersRepeater != null) SettingsTrustedPeersRepeater.ItemsSource = null;
            if (SettingsActiveViewersRepeater != null) SettingsActiveViewersRepeater.ItemsSource = null;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void OnBackToLumexClick(object sender, RoutedEventArgs e)
    {
        if (Frame?.CanGoBack == true)
        {
            Frame.GoBack();
        }
        else
        {
            App.MainWindowInstance?.NavigateTo(typeof(LumexPage), isRootNavSwitch: true);
        }
    }

    private async void OnRemoveShareClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: Guid shareId })
            {
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Remove shared folder?",
                    "Stop sharing this folder over Lumex? Files on disk will not be deleted.");
                if (!confirmed) return;

                await ViewModel.RemoveShareCommand.ExecuteAsync(shareId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnKickViewerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: ActiveViewerDisplayModel viewer })
            {
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Stop active stream?",
                    $"Disconnect {viewer.ViewerDisplayName} from their current stream?",
                    "Stop Stream");
                if (!confirmed) return;

                await ViewModel.KickViewerCommand.ExecuteAsync(viewer.ViewerPeerId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnTogglePeerTranscodeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                await ViewModel.TogglePeerTranscodeCommand.ExecuteAsync(peer);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnRevokePeerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Unpair device?",
                    $"Unpair {peer.DisplayName}? You will need to pair again to stream between these devices.",
                    "Unpair");
                if (!confirmed) return;

                await ViewModel.RevokePeerCommand.ExecuteAsync(peer.PeerId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnClearAdaptiveCacheClick(object sender, RoutedEventArgs e)
    {
        try
        {
            bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                this.XamlRoot,
                "Clear adaptive cache?",
                "Delete all pre-optimized adaptive video copies from disk? Original shared files will not be touched.",
                "Clear Cache");
            if (!confirmed) return;

            await ViewModel.ClearAdaptiveCacheCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }
}
