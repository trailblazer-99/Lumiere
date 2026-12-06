using System;
using System.ComponentModel;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Pages;

public sealed partial class LumexPage : Page
{
    private bool _subscribed;
    public LumexViewModel ViewModel { get; }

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

    private void OnOpenLumexSettingsClick(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo(typeof(LumexSettingsPage), isRootNavSwitch: false);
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

    private async void OnRemovePooledItemClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: PooledItemCardModel card })
            {
                await ViewModel.RemovePooledCardCommand.ExecuteAsync(card);
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }

    private async void OnTogglePeerConnectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: TrustedPeerDisplayModel peer })
            {
                await ViewModel.TogglePeerConnectionCommand.ExecuteAsync(peer.PeerId);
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

    private async void OnOpenPairDialogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var codeDisplay = new TextBox
            {
                IsReadOnly = true,
                Header = "Invite Code for Your Friend",
                PlaceholderText = "Click Generate Code",
                Text = ViewModel.ActiveInviteCode
            };

            var joinInput = new TextBox
            {
                Header = "Friend's Invite Code",
                PlaceholderText = "e.g. A7K9P2QX",
                Text = ViewModel.JoinInviteCode
            };

            var statusLabel = new TextBlock
            {
                Text = ViewModel.PairingStatusText,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };

            var generateBtn = new Button
            {
                Content = "Generate 8-Char Code",
                Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? styleObj) ? styleObj as Style : null
            };
            generateBtn.Click += async (_, _) =>
            {
                try
                {
                    await ViewModel.CreatePairingCodeCommand.ExecuteAsync(null);
                    codeDisplay.Text = ViewModel.ActiveInviteCode;
                    statusLabel.Text = ViewModel.PairingStatusText;
                }
                catch (Exception ex)
                {
                    statusLabel.Text = ex.Message;
                }
            };

            var joinBtn = new Button { Content = "Pair & Connect" };
            joinBtn.Click += async (_, _) =>
            {
                try
                {
                    ViewModel.JoinInviteCode = joinInput.Text;
                    await ViewModel.AcceptPairingCodeCommand.ExecuteAsync(null);
                    statusLabel.Text = ViewModel.PairingStatusText;
                }
                catch (Exception ex)
                {
                    statusLabel.Text = ex.Message;
                }
            };

            var leftCard = new StackPanel { Spacing = 8 };
            leftCard.Children.Add(generateBtn);
            leftCard.Children.Add(codeDisplay);

            var rightCard = new StackPanel { Spacing = 8 };
            rightCard.Children.Add(joinInput);
            rightCard.Children.Add(joinBtn);

            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(leftCard, 0);
            Grid.SetColumn(rightCard, 1);
            grid.Children.Add(leftCard);
            grid.Children.Add(rightCard);

            var container = new StackPanel { Spacing = 14, MinWidth = 460 };
            container.Children.Add(grid);
            container.Children.Add(statusLabel);

            var dialog = new ContentDialog
            {
                Title = "Pair a Trusted Computer",
                Content = container,
                CloseButtonText = "Done",
                XamlRoot = XamlRoot
            };

            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = ex.Message;
        }
    }
}
