using System;
using System.ComponentModel;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Pages;

public sealed partial class LumexPage : Page
{
    public LumexViewModel ViewModel { get; }

    private bool _subscribed;

    public LumexPage()
    {
        ViewModel = AppServices.LumexViewModel;
        InitializeComponent();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LumexViewModel.StatusMessage))
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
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
            StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.StatusMessage);
            await ViewModel.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribed = false;
        }
    }

    private void OnSectionTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || !int.TryParse(fe.Tag?.ToString(), out int idx))
        {
            return;
        }

        PoolTabButton.IsChecked = idx == 0;
        SharesTabButton.IsChecked = idx == 1;
        PeersTabButton.IsChecked = idx == 2;
        PooledLibraryPanel.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        MySharesPanel.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        TrustedPeersPanel.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnPlayPooledItemClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: PooledItemCardModel card })
            {
                await ViewModel.PlayPooledCardCommand.ExecuteAsync(card);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnRemoveShareClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: Guid shareId })
            {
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

    private async void OnConnectPeerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                await ViewModel.ConnectPeerCommand.ExecuteAsync(peer.PeerId);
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
                await ViewModel.RevokePeerCommand.ExecuteAsync(peer.PeerId);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }
}
