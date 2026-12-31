using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace LumiereMediaPlayer.Controls;

public sealed partial class YouTubeLiveChatPanel : UserControl
{
    private static readonly Windows.UI.ViewManagement.UISettings s_uiSettings = new();
    private YouTubeViewModel? _viewModel;

    public YouTubeLiveChatPanel()
    {
        InitializeComponent();
    }

    public void Attach(YouTubeViewModel viewModel)
    {
        if (_viewModel != null)
        {
            _viewModel.LiveChatMessages.CollectionChanged -= OnMessagesCollectionChanged;
        }
        _viewModel = viewModel;
        ChatMessagesRepeater.ItemsSource = viewModel.LiveChatMessages;
        viewModel.LiveChatMessages.CollectionChanged += OnMessagesCollectionChanged;
        SyncState();
    }

    public void Detach()
    {
        if (_viewModel != null)
        {
            _viewModel.LiveChatMessages.CollectionChanged -= OnMessagesCollectionChanged;
        }
        ChatMessagesRepeater.ItemsSource = null;
        _viewModel = null;
    }

    private void OnMessagesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return;
        double remaining = ChatScrollViewer.ScrollableHeight - ChatScrollViewer.VerticalOffset;
        if (remaining <= 80)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_viewModel == null) return;
                bool disableAnim = AppServices.Settings?.Current?.ReduceMotion == true || !s_uiSettings.AnimationsEnabled;
                ChatScrollViewer.ChangeView(null, ChatScrollViewer.ScrollableHeight, null, disableAnimation: disableAnim);
            });
        }
    }

    public void SyncState()
    {
        if (_viewModel == null) return;
        ChatStatusText.Text = string.IsNullOrWhiteSpace(_viewModel.LiveChatStatus)
            ? "Live chat ready"
            : _viewModel.LiveChatStatus;
        ChatComposerRow.Visibility = _viewModel.IsSignedIn && _viewModel.HasWriteScope ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnChatSendClick(object sender, RoutedEventArgs e)
    {
        try { await SendAsync(); }
        catch (Exception ex) { Helpers.ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnChatInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        try
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await SendAsync();
            }
        }
        catch (Exception ex) { Helpers.ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async Task SendAsync()
    {
        if (_viewModel == null) return;
        string text = ChatInputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;
        ChatSendBtn.IsEnabled = false;
        try
        {
            if (await _viewModel.SendLiveChatMessageAsync(text))
            {
                ChatInputBox.Text = string.Empty;
            }
        }
        finally
        {
            ChatSendBtn.IsEnabled = true;
        }
    }
}
