using System;
using System.Collections.ObjectModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace LumiereMediaPlayer.Controls;

public sealed partial class YouTubeCommentsPanel : UserControl
{
    private static readonly SolidColorBrush WhiteFgBrush = new(Colors.White);
    private YouTubeViewModel? _viewModel;

    public YouTubeCommentsPanel()
    {
        InitializeComponent();
    }

    public void Attach(YouTubeViewModel viewModel)
    {
        _viewModel = viewModel;
        CommentsRepeater.ItemsSource = viewModel.Comments;
        SyncState();
    }

    public void Detach()
    {
        CommentsRepeater.ItemsSource = null;
        _viewModel = null;
    }

    public void SyncState()
    {
        if (_viewModel == null) return;
        long count = _viewModel.CurrentWatchVideo?.CommentCount ?? 0;
        CommentsHeaderText.Text = count > 0
            ? $"{YouTubeUrlHelper.FormatCompactCount(count)} Comments"
            : "Comments";
        CommentsProgressBar.Visibility = _viewModel.CommentsLoading ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreCommentsBtn.Visibility = _viewModel.HasMoreComments ? Visibility.Visible : Visibility.Collapsed;
        ComposerRow.Visibility = _viewModel.IsSignedIn && _viewModel.HasWriteScope ? Visibility.Visible : Visibility.Collapsed;

        if (!_viewModel.CanUseFullApi)
        {
            CommentsNoticeText.Text = "Add a YouTube Data API v3 key or sign in inside YouTube Settings to read comments.";
            CommentsNoticeText.Visibility = Visibility.Visible;
        }
        else if (!_viewModel.CommentsLoading && _viewModel.Comments.Count == 0)
        {
            CommentsNoticeText.Text = "No comments loaded yet (or comments are disabled for this video).";
            CommentsNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            CommentsNoticeText.Visibility = Visibility.Collapsed;
        }

        Brush activeBg = (Brush)Resources["YouTubeBrandBrush"];
        Brush normalBg = (Brush)Resources["YouTubeChipSurfaceBrush"];
        Brush normalFg = Resources.TryGetValue("TextFillColorPrimaryBrush", out object? fg) && fg is Brush fb
            ? fb
            : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        bool newest = _viewModel.CommentsNewestFirst;

        SortTopBtn.Background = !newest ? activeBg : normalBg;
        SortTopBtn.Foreground = !newest ? WhiteFgBrush : normalFg;
        SortNewestBtn.Background = newest ? activeBg : normalBg;
        SortNewestBtn.Foreground = newest ? WhiteFgBrush : normalFg;
    }

    private async void OnSortTopClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel?.CurrentWatchVideo == null) return;
            await _viewModel.LoadCommentsAsync(_viewModel.CurrentWatchVideo.Id, newestFirst: false, reset: true);
            SyncState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSortNewestClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel?.CurrentWatchVideo == null) return;
            await _viewModel.LoadCommentsAsync(_viewModel.CurrentWatchVideo.Id, newestFirst: true, reset: true);
            SyncState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnLoadMoreCommentsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel?.CurrentWatchVideo == null) return;
            await _viewModel.LoadCommentsAsync(_viewModel.CurrentWatchVideo.Id, _viewModel.CommentsNewestFirst, reset: false);
            SyncState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnExpandRepliesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel == null || sender is not Button btn || btn.Tag is not YouTubeCommentItem comment) return;
            await _viewModel.LoadCommentRepliesAsync(comment);
            // Refresh ItemsRepeater binding for the updated replies collection.
            ObservableCollection<YouTubeCommentItem> items = _viewModel.Comments;
            int idx = items.IndexOf(comment);
            if (idx >= 0)
            {
                items[idx] = comment;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnPostCommentClick(object sender, RoutedEventArgs e)
    {
        try { await SubmitCommentAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnCommentInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        try
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                await SubmitCommentAsync();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async System.Threading.Tasks.Task SubmitCommentAsync()
    {
        if (_viewModel == null) return;
        string text = CommentInputBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(text)) return;
        PostCommentBtn.IsEnabled = false;
        try
        {
            bool ok = await _viewModel.PostCommentAsync(text);
            if (ok)
            {
                CommentInputBox.Text = string.Empty;
                SyncState();
            }
            else
            {
                CommentsNoticeText.Text = "Could not post comment. Check your Google sign-in write scope and daily quota.";
                CommentsNoticeText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            PostCommentBtn.IsEnabled = true;
        }
    }
}
