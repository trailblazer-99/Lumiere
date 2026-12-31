using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TwitchChatPanel : UserControl
{
    private const int MaxCachedImages = 256;
    private const int ImageEvictBatch = 64;
    private const int MaxCachedBrushes = 128;
    private const int BrushEvictBatch = 32;
    private const int MaxSentHistory = 50;

    private static readonly Dictionary<string, (BitmapImage Image, LinkedListNode<string> Node)> s_imageCache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> s_imageLru = new();
    private static readonly Dictionary<uint, (SolidColorBrush Brush, LinkedListNode<uint> Node)> s_brushCache = new();
    private static readonly LinkedList<uint> s_brushLru = new();

    private static readonly object s_cacheLock = new();
    private static bool s_cachesInitialized;
    private static readonly IDisposable s_trimToken = MemoryTrimHelper.RegisterTrimAction(
        "TwitchChatPanel.SharedCaches",
        tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                App.DispatchToMainUiThread(ClearSharedCaches);
            }
            else if (tier == MemoryTrimTier.Normal)
            {
                App.DispatchToMainUiThread(() => TrimSharedCaches(MaxCachedImages / 2, MaxCachedBrushes / 2));
            }
        });

    public static (int ImageCount, int BrushCount) TryGetSharedCacheStats()
    {
        if (!s_cachesInitialized) return (0, 0);
        lock (s_cacheLock)
        {
            return (s_imageCache.Count, s_brushCache.Count);
        }
    }

    public static (int ImageCount, int BrushCount) GetSharedCacheStats()
    {
        lock (s_cacheLock)
        {
            return (s_imageCache.Count, s_brushCache.Count);
        }
    }

    public static void TrimSharedCachesOnLeave() => TrimSharedCaches(64, 64);

    public void ClearTransientState()
    {
        _allEmotes = [];
        _filteredEmotes.Clear();
        _sentHistory.Clear();
        _sentHistoryIndex = -1;
        _activeAutocompletePrefix = string.Empty;
        _activeEmoteGroup = string.Empty;
        AutocompleteList.ItemsSource = null;
        AutocompleteBorder.Visibility = Visibility.Collapsed;
        EmotePickerRepeater.ItemsSource = null;
    }

    public static void TrimSharedCaches(int maxImages, int maxBrushes)
    {
        _ = s_trimToken;
        lock (s_cacheLock)
        {
            while (s_imageCache.Count > maxImages && s_imageLru.Last != null)
            {
                var tail = s_imageLru.Last;
                s_imageLru.RemoveLast();
                s_imageCache.Remove(tail.Value);
            }
            while (s_brushCache.Count > maxBrushes && s_brushLru.Last != null)
            {
                var tail = s_brushLru.Last;
                s_brushLru.RemoveLast();
                s_brushCache.Remove(tail.Value);
            }
        }
    }

    public static void ClearSharedCaches()
    {
        lock (s_cacheLock)
        {
            s_imageCache.Clear();
            s_imageLru.Clear();
            s_brushCache.Clear();
            s_brushLru.Clear();
        }
    }
    private readonly List<string> _sentHistory = [];
    private int _sentHistoryIndex = -1;
    private ObservableCollection<string>? _roomModeBadges;
    private ObservableCollection<string>? _activeChatters;
    private IReadOnlyList<TwitchEmotePickerItem> _allEmotes = [];
    private readonly ObservableCollection<TwitchEmotePickerItem> _filteredEmotes = [];
    private ScrollViewer? _listScrollViewer;
    private bool _autoScrollPaused;
    private bool _isPointerOverMessages;
    private bool _pauseOnHover;
    private bool _showDeletedMessages = true;
    private bool _isDarkTheme = true;
    private bool _showTimestamps = true;
    private bool _showBadges = true;
    private double _chatFontSize = 13.0;
    private string _currentUserLogin = string.Empty;
    private string _activeAutocompletePrefix = string.Empty;
    private string _activeEmoteGroup = string.Empty;

    public event EventHandler<string>? SendMessageRequested;
    public event EventHandler<bool>? ShowTimestampsChanged;
    public event EventHandler<bool>? ShowBadgesChanged;
    public event EventHandler<bool>? PauseOnHoverChanged;
    public event EventHandler<bool>? ShowDeletedMessagesChanged;
    public event EventHandler<double>? FontSizePreferenceChanged;
    public event EventHandler? ReconnectRequested;
    public event EventHandler? ClearMessagesRequested;
    public event EventHandler? OpenWebModeRequested;
    public event EventHandler<string>? OpenChannelRequested;
    public event EventHandler<TwitchChatMessage?>? ReplyTargetRequested;
    public event EventHandler? EmotePickerOpeningRequested;
    public event EventHandler<string>? EmoteUsed;

    public TwitchChatPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (MessagesListView.ItemsSource != null)
        {
            RefreshVisibleRows();
        }
    }

    public void BindMessages(ObservableCollection<TwitchChatMessage>? messages)
    {
        MessagesListView.ItemsSource = messages;
    }

    public void ApplySurfaceBrushes(Brush background, Brush border)
    {
        ChatRootGrid.Background = background;
        ChatRootGrid.BorderBrush = border;
        ChatHeaderGrid.BorderBrush = border;
        RoomModesBar.BorderBrush = border;
        ChatComposerPanel.BorderBrush = border;
    }

    public void ApplyTintedSectionHighContrast(bool isHighContrast, Brush? hcBackground = null, Brush? hcBorder = null)
    {
        TwitchTintedSectionEmotes.RequestedTheme = ElementTheme.Default;
        if (isHighContrast)
        {
            if (hcBackground != null) TwitchTintedSectionEmotes.Background = hcBackground;
            if (hcBorder != null) TwitchTintedSectionEmotes.BorderBrush = hcBorder;
        }
        else
        {
            TwitchTintedSectionEmotes.ClearValue(Border.BackgroundProperty);
            TwitchTintedSectionEmotes.ClearValue(Border.BorderBrushProperty);
        }
    }

    public void BindRoomContext(ObservableCollection<string>? roomBadges, ObservableCollection<string>? activeChatters)
    {
        if (_roomModeBadges != null)
        {
            _roomModeBadges.CollectionChanged -= OnRoomBadgesChanged;
        }
        _roomModeBadges = roomBadges;
        RoomModesRepeater.ItemsSource = roomBadges;
        if (_roomModeBadges != null)
        {
            _roomModeBadges.CollectionChanged += OnRoomBadgesChanged;
        }
        _activeChatters = activeChatters;
        UpdateRoomBadgesVisibility();
    }

    public void UpdateEmotePicker(IReadOnlyList<TwitchEmotePickerItem> items, bool isLoading, bool requiresReauth)
    {
        _allEmotes = items ?? [];
        EmoteLoadingRing.IsActive = isLoading;
        EmoteLoadingRing.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        EmoteReauthHint.Visibility = requiresReauth ? Visibility.Visible : Visibility.Collapsed;
        ApplyEmoteFilter(EmoteSearchBox.Text);
    }

    public void UpdateReplyBar(TwitchChatMessage? target)
    {
        if (target == null)
        {
            ReplyBar.Visibility = Visibility.Collapsed;
            ReplyBarText.Text = string.Empty;
            return;
        }

        ReplyBarText.Text = $"Replying to @{target.ChatterUserName}: {target.RawText}";
        ReplyBar.Visibility = Visibility.Visible;
    }

    public void RefreshMessage(TwitchChatMessage msg)
    {
        if (MessagesListView.ItemsPanelRoot is not Panel panel) return;
        foreach (UIElement child in panel.Children)
        {
            if (child is ListViewItem { ContentTemplateRoot: Border border, Content: TwitchChatMessage item } &&
                ReferenceEquals(item, msg) &&
                border.Child is RichTextBlock rtb)
            {
                RenderMessage(border, rtb, msg);
                break;
            }
        }
    }

    public void UpdateChatAppearance(
        bool isDarkTheme,
        bool showTimestamps,
        bool showBadges,
        double fontSize = 13.0,
        string? currentUserLogin = null,
        bool? pauseOnHover = null,
        bool? showDeletedMessages = null)
    {
        bool needsRefresh =
            _isDarkTheme != isDarkTheme ||
            _showTimestamps != showTimestamps ||
            _showBadges != showBadges ||
            Math.Abs(_chatFontSize - fontSize) > 0.1 ||
            (showDeletedMessages.HasValue && _showDeletedMessages != showDeletedMessages.Value);

        _isDarkTheme = isDarkTheme;
        _showTimestamps = showTimestamps;
        _showBadges = showBadges;
        _chatFontSize = Math.Clamp(fontSize, 12.0, 18.0);
        if (pauseOnHover.HasValue) _pauseOnHover = pauseOnHover.Value;
        if (showDeletedMessages.HasValue) _showDeletedMessages = showDeletedMessages.Value;
        if (currentUserLogin != null)
        {
            _currentUserLogin = currentUserLogin.Trim().ToLowerInvariant();
        }

        MenuTimestampsItem.IsChecked = _showTimestamps;
        MenuBadgesItem.IsChecked = _showBadges;
        MenuPauseOnHoverItem.IsChecked = _pauseOnHover;
        MenuShowDeletedItem.IsChecked = _showDeletedMessages;
        SyncFontSizeMenuChecks();

        if (needsRefresh && MessagesListView.ItemsSource != null)
        {
            RefreshVisibleRows();
        }
    }

    public void UpdateState(string statusText, string? noticeText, bool canSend, TwitchChatConnectionState state = TwitchChatConnectionState.Disconnected)
    {
        StatusLabel.Text = statusText;
        NoticeBanner.Text = noticeText ?? string.Empty;
        NoticeBannerBorder.Visibility = string.IsNullOrWhiteSpace(noticeText) ? Visibility.Collapsed : Visibility.Visible;
        ComposerBox.IsEnabled = canSend;
        SendButton.IsEnabled = canSend;
        EmotePickerButton.IsEnabled = canSend;
        ComposerBox.PlaceholderText = canSend ? "Send a message..." : "Sign in to chat";

        uint dotArgb = state switch
        {
            TwitchChatConnectionState.Connected => 0xFF10B981,
            TwitchChatConnectionState.Connecting => 0xFFF59E0B,
            TwitchChatConnectionState.Reconnecting => 0xFFF59E0B,
            TwitchChatConnectionState.Error => 0xFFEF4444,
            _ => _isDarkTheme ? 0x80FFFFFFu : 0x80000000u
        };
        ConnectionDot.Fill = GetOrCreateBrush(dotArgb);
    }

    private void OnRoomBadgesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateRoomBadgesVisibility();

    private void UpdateRoomBadgesVisibility()
    {
        RoomModesBar.Visibility = _roomModeBadges is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_roomModeBadges != null)
        {
            _roomModeBadges.CollectionChanged -= OnRoomBadgesChanged;
            _roomModeBadges.CollectionChanged += OnRoomBadgesChanged;
        }
        _listScrollViewer = FindDescendantScrollViewer(MessagesListView);
        if (_listScrollViewer != null)
        {
            _listScrollViewer.ViewChanged -= OnListViewScrollChanged;
            _listScrollViewer.ViewChanged += OnListViewScrollChanged;
        }
        ApplyAutoScrollMode(_autoScrollPaused);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_roomModeBadges != null)
        {
            _roomModeBadges.CollectionChanged -= OnRoomBadgesChanged;
        }
        if (_listScrollViewer != null)
        {
            _listScrollViewer.ViewChanged -= OnListViewScrollChanged;
            _listScrollViewer = null;
        }
        AutocompleteList.ItemsSource = null;
        EmotePickerRepeater.ItemsSource = null;
    }

    private void OnMessagesContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.ItemContainer != null)
            {
                args.ItemContainer.ContextRequested -= OnMessageItemContextRequested;
            }
            if (args.ItemContainer?.ContentTemplateRoot is Border recycledBorder &&
                recycledBorder.Child is RichTextBlock recycledRtb)
            {
                recycledRtb.Blocks.Clear();
                recycledBorder.Tag = null;
            }
            return;
        }

        if (args.Item is TwitchChatMessage msg &&
            args.ItemContainer?.ContentTemplateRoot is Border rowBorder &&
            rowBorder.Child is RichTextBlock rtb)
        {
            args.ItemContainer.ContextRequested -= OnMessageItemContextRequested;
            args.ItemContainer.ContextRequested += OnMessageItemContextRequested;
            rowBorder.Tag = msg;
            RenderMessage(rowBorder, rtb, msg);
        }
    }

    private void RefreshVisibleRows()
    {
        if (MessagesListView.ItemsPanelRoot is not Panel panel) return;
        foreach (UIElement child in panel.Children)
        {
            if (child is ListViewItem { ContentTemplateRoot: Border border, Content: TwitchChatMessage msg } &&
                border.Child is RichTextBlock rtb)
            {
                RenderMessage(border, rtb, msg);
            }
        }
    }

    private void RenderMessage(Border rowBorder, RichTextBlock rtb, TwitchChatMessage msg)
    {
        rtb.Blocks.Clear();
        rtb.FontSize = _chatFontSize;
        rtb.LineHeight = _chatFontSize + 7.0;

        bool isDark = ActualTheme switch
        {
            ElementTheme.Light => false,
            ElementTheme.Dark => true,
            _ => _isDarkTheme
        };

        bool isMentioningMe = !msg.IsSystemNotice &&
                              !msg.IsDeleted &&
                              !string.IsNullOrEmpty(_currentUserLogin) &&
                              msg.RawText.Contains("@" + _currentUserLogin, StringComparison.OrdinalIgnoreCase);

        if (msg.IsDeleted && !_showDeletedMessages)
        {
            rowBorder.Visibility = Visibility.Collapsed;
            return;
        }
        rowBorder.Visibility = Visibility.Visible;

        if (msg.IsNotification)
        {
            uint accentArgb = ParseHexArgb(msg.AccentColorHex, 0xFF9146FFu);
            uint bgTint = (accentArgb & 0x00FFFFFFu) | (isDark ? 0x26000000u : 0x1A000000u);
            rowBorder.Background = GetOrCreateBrush(bgTint);
            rowBorder.BorderThickness = new Thickness(3, 0, 0, 0);
            rowBorder.BorderBrush = GetOrCreateBrush(accentArgb);
        }
        else
        {
            rowBorder.Background = isMentioningMe
                ? GetOrCreateBrush(isDark ? 0x2E9146FFu : 0x1A9146FFu)
                : GetOrCreateBrush(0x00000000u);
            rowBorder.BorderThickness = isMentioningMe ? new Thickness(2, 0, 0, 0) : new Thickness(0);
            rowBorder.BorderBrush = isMentioningMe ? GetOrCreateBrush(0xFF9146FFu) : null;
        }

        if (msg.IsNotification && !string.IsNullOrWhiteSpace(msg.SystemTitle))
        {
            var titlePara = new Paragraph();
            titlePara.Inlines.Add(new Run
            {
                Text = msg.SystemTitle,
                FontSize = Math.Max(12.0, _chatFontSize - 1.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = GetOrCreateBrush(isDark ? 0xFFE5D4FFu : 0xFF5C16C5u)
            });
            rtb.Blocks.Add(titlePara);
        }
        else if (msg.HasReplyParent)
        {
            var replyPara = new Paragraph();
            string snippet = string.IsNullOrWhiteSpace(msg.ReplyParentText) ? "" : $": {TruncateSnippet(msg.ReplyParentText, 48)}";
            replyPara.Inlines.Add(new Run
            {
                Text = $"↳ Replying to @{msg.ReplyParentUserName}{snippet}",
                FontSize = Math.Max(12.0, _chatFontSize - 2.0),
                Foreground = GetOrCreateBrush(isDark ? 0x99FFFFFFu : 0x99000000u)
            });
            rtb.Blocks.Add(replyPara);
        }

        var paragraph = new Paragraph();
        if (msg.IsSystemNotice)
        {
            paragraph.Inlines.Add(new Run
            {
                Text = msg.RawText,
                FontStyle = FontStyle.Italic,
                Foreground = GetOrCreateBrush(isDark ? 0xD0BF94FFu : 0xE0772CE8u)
            });
            rtb.Blocks.Add(paragraph);
            return;
        }

        if (_showTimestamps)
        {
            var tsRun = new Run
            {
                Text = $"{msg.TimestampText} ",
                FontSize = Math.Max(12.0, _chatFontSize - 2.0),
                Foreground = GetOrCreateBrush(isDark ? 0x90FFFFFFu : 0x90000000u)
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(tsRun, FontNumeralAlignment.Tabular);
            paragraph.Inlines.Add(tsRun);
        }

        if (_showBadges && msg.Badges.Count > 0)
        {
            foreach (TwitchChatBadgeRef badge in msg.Badges)
            {
                BitmapImage? badgeBmp = GetOrCreateImage(badge.ImageUrl, decodeWidth: 32, decodeHeight: 32);
                if (badgeBmp == null) continue;
                var img = new Image
                {
                    Width = 16,
                    Height = 16,
                    Margin = new Thickness(0, 0, 4, -2),
                    Source = badgeBmp
                };
                if (!string.IsNullOrWhiteSpace(badge.Title))
                {
                    ToolTipService.SetToolTip(img, badge.Title);
                }
                paragraph.Inlines.Add(new InlineUIContainer { Child = img });
            }
        }

        bool isHc = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive;

        var (r, g, b) = isHc
            ? ((byte)255, (byte)255, (byte)255)
            : TwitchUrlHelper.AdjustUsernameColorForTheme(msg.ColorHex, isDark);
        uint userArgb = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
        Brush userBrush = isHc
            ? (Application.Current.Resources.TryGetValue("SystemControlForegroundBaseHighBrush", out object? hcb) && hcb is Brush b1 ? b1 : GetOrCreateBrush(userArgb))
            : GetOrCreateBrush(userArgb);
        paragraph.Inlines.Add(new Run
        {
            Text = msg.ChatterUserName,
            FontWeight = FontWeights.SemiBold,
            Foreground = userBrush
        });

        if (msg.IsDeleted)
        {
            paragraph.Inlines.Add(new Run
            {
                Text = ": <message deleted>",
                FontStyle = FontStyle.Italic,
                Foreground = GetOrCreateBrush(isDark ? 0xA6FFFFFFu : 0xB3000000u)
            });
            rtb.Blocks.Add(paragraph);
            return;
        }

        if (msg.IsNotification && msg.Fragments.Count == 0 && string.IsNullOrEmpty(msg.RawText))
        {
            rtb.Blocks.Add(paragraph);
            return;
        }

        paragraph.Inlines.Add(new Run
        {
            Text = ": ",
            Foreground = GetOrCreateBrush(isDark ? 0xC0FFFFFFu : 0xC0000000u)
        });

        if (msg.Fragments.Count == 0 && !string.IsNullOrEmpty(msg.RawText))
        {
            paragraph.Inlines.Add(new Run { Text = msg.RawText });
        }
        else
        {
            SolidColorBrush mentionBrush = GetOrCreateBrush(isDark ? 0xFFBF94FFu : 0xFF772CE8u);
            SolidColorBrush linkBrush = GetOrCreateBrush(isDark ? 0xFF7CC4FFu : 0xFF005FB8u);
            foreach (TwitchChatFragment frag in msg.Fragments)
            {
                if (frag.Kind is TwitchChatFragmentKind.Emote or TwitchChatFragmentKind.Cheermote && !string.IsNullOrWhiteSpace(frag.EmoteImageUrl))
                {
                    BitmapImage? emoteBmp = GetOrCreateImage(frag.EmoteImageUrl, decodeWidth: 0, decodeHeight: 44);
                    if (emoteBmp != null)
                    {
                        var emoteImg = new Image
                        {
                            Height = Math.Max(20.0, _chatFontSize + 9.0),
                            Margin = new Thickness(1, 0, 1, -5),
                            Source = emoteBmp
                        };
                        ToolTipService.SetToolTip(emoteImg, frag.Text);
                        paragraph.Inlines.Add(new InlineUIContainer { Child = emoteImg });
                        if (frag.Kind == TwitchChatFragmentKind.Cheermote)
                        {
                            paragraph.Inlines.Add(new Run
                            {
                                Text = frag.Text + " ",
                                FontWeight = FontWeights.SemiBold,
                                Foreground = mentionBrush
                            });
                        }
                        continue;
                    }
                }

                if (frag.Kind == TwitchChatFragmentKind.Cheermote)
                {
                    paragraph.Inlines.Add(new Run
                    {
                        Text = frag.Text,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = mentionBrush
                    });
                }
                else if (frag.Kind == TwitchChatFragmentKind.Link &&
                    Uri.TryCreate(frag.Text, UriKind.Absolute, out Uri? linkUri) &&
                    string.Equals(linkUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    var link = new Hyperlink { Foreground = linkBrush, NavigateUri = linkUri };
                    link.Inlines.Add(new Run { Text = frag.Text });
                    ToolTipService.SetToolTip(link, linkUri.Host);
                    paragraph.Inlines.Add(link);
                }
                else if (frag.Kind == TwitchChatFragmentKind.Mention)
                {
                    paragraph.Inlines.Add(new Run
                    {
                        Text = frag.Text,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = mentionBrush
                    });
                }
                else
                {
                    paragraph.Inlines.Add(new Run { Text = frag.Text });
                }
            }
        }

        rtb.Blocks.Add(paragraph);
    }

    private static uint ParseHexArgb(string? hex, uint fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
        {
            return 0xFF000000u | rgb;
        }
        return fallback;
    }

    private static string TruncateSnippet(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..maxLen] + "…";

    private BitmapImage? GetOrCreateImage(string? url, int decodeWidth, int decodeHeight)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        _ = s_trimToken;
        s_cachesInitialized = true;
        lock (s_cacheLock)
        {
            if (s_imageCache.TryGetValue(url, out var cached))
            {
                s_imageLru.Remove(cached.Node);
                s_imageLru.AddFirst(cached.Node);
                return cached.Image;
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        var bmp = new BitmapImage(uri);
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        if (decodeHeight > 0) bmp.DecodePixelHeight = decodeHeight;
        bmp.DecodePixelType = DecodePixelType.Physical;

        lock (s_cacheLock)
        {
            if (s_imageCache.TryGetValue(url, out var existing))
            {
                return existing.Image;
            }
            if (s_imageCache.Count >= MaxCachedImages)
            {
                for (int i = 0; i < ImageEvictBatch && s_imageLru.Last != null; i++)
                {
                    LinkedListNode<string> tail = s_imageLru.Last;
                    s_imageLru.RemoveLast();
                    s_imageCache.Remove(tail.Value);
                }
            }
            LinkedListNode<string> node = s_imageLru.AddFirst(url);
            s_imageCache[url] = (bmp, node);
            return bmp;
        }
    }

    private SolidColorBrush GetOrCreateBrush(uint argb)
    {
        _ = s_trimToken;
        s_cachesInitialized = true;
        lock (s_cacheLock)
        {
            if (s_brushCache.TryGetValue(argb, out var cached))
            {
                s_brushLru.Remove(cached.Node);
                s_brushLru.AddFirst(cached.Node);
                return cached.Brush;
            }

            if (s_brushCache.Count >= MaxCachedBrushes)
            {
                for (int i = 0; i < BrushEvictBatch && s_brushLru.Last != null; i++)
                {
                    LinkedListNode<uint> tail = s_brushLru.Last;
                    s_brushLru.RemoveLast();
                    s_brushCache.Remove(tail.Value);
                }
            }

            var color = Color.FromArgb(
                (byte)(argb >> 24),
                (byte)(argb >> 16),
                (byte)(argb >> 8),
                (byte)argb);
            var brush = new SolidColorBrush(color);
            LinkedListNode<uint> node = s_brushLru.AddFirst(argb);
            s_brushCache[argb] = (brush, node);
            return brush;
        }
    }

    private void OnMessageItemContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is ListViewItem { Content: TwitchChatMessage msg } item && !msg.IsSystemNotice)
        {
            args.Handled = true;
            MenuFlyout menu = BuildMessageContextMenu(msg);
            if (args.TryGetPosition(item, out Windows.Foundation.Point pt))
            {
                menu.ShowAt(item, pt);
            }
            else
            {
                menu.ShowAt(item);
            }
        }
    }

    private void OnMessageRowRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not Border { Tag: TwitchChatMessage msg } border || msg.IsSystemNotice)
        {
            return;
        }
        e.Handled = true;
        MenuFlyout menu = BuildMessageContextMenu(msg);
        menu.ShowAt(border, e.GetPosition(border));
    }

    private MenuFlyout BuildMessageContextMenu(TwitchChatMessage msg)
    {
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = Application.Current.Resources.TryGetValue("CinematicMenuFlyoutPresenterStyle", out object? styleObj) && styleObj is Style st ? st : null
        };
        FlyoutHelper.SetLumenTintColor(menu, Color.FromArgb(179, 145, 70, 255));
        FlyoutHelper.SetFollowBackdrop(menu, true);

        var replyItem = new MenuFlyoutItem { Text = "Reply", Icon = new FontIcon { Glyph = "\uE97A" } };
        replyItem.IsEnabled = !string.IsNullOrWhiteSpace(msg.MessageId) && !msg.IsDeleted && !msg.IsNotification;
        replyItem.Click += (_, _) =>
        {
            ReplyTargetRequested?.Invoke(this, msg);
            ComposerBox.Focus(FocusState.Programmatic);
        };
        menu.Items.Add(replyItem);

        var mentionItem = new MenuFlyoutItem { Text = $"Mention @{msg.ChatterUserName}", Icon = new FontIcon { Glyph = "\uE71B" } };
        mentionItem.Click += (_, _) =>
        {
            if (ComposerBox.IsEnabled)
            {
                string prefix = string.IsNullOrEmpty(ComposerBox.Text) ? "" : ComposerBox.Text.TrimEnd() + " ";
                ComposerBox.Text = $"{prefix}@{msg.ChatterUserLogin} ";
                ComposerBox.SelectionStart = ComposerBox.Text.Length;
                ComposerBox.Focus(FocusState.Programmatic);
            }
        };
        menu.Items.Add(mentionItem);

        var openChanItem = new MenuFlyoutItem { Text = $"Open {msg.ChatterUserName}", Icon = new FontIcon { Glyph = "\uE77B" } };
        openChanItem.Click += (_, _) => OpenChannelRequested?.Invoke(this, msg.ChatterUserLogin);
        menu.Items.Add(openChanItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var copyMsgItem = new MenuFlyoutItem { Text = "Copy message", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyMsgItem.Click += (_, _) =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(msg.RawText);
                Clipboard.SetContent(pkg);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        };
        menu.Items.Add(copyMsgItem);

        var copyUserItem = new MenuFlyoutItem { Text = "Copy username", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyUserItem.Click += (_, _) =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(msg.ChatterUserLogin);
                Clipboard.SetContent(pkg);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        };
        menu.Items.Add(copyUserItem);

        return menu;
    }

    private void ApplyAutoScrollMode(bool paused)
    {
        if (MessagesListView.ItemsPanelRoot is ItemsStackPanel stackPanel)
        {
            stackPanel.ItemsUpdatingScrollMode = paused
                ? ItemsUpdatingScrollMode.KeepScrollOffset
                : ItemsUpdatingScrollMode.KeepLastItemInView;
        }
    }

    private void SetAutoScrollPaused(bool paused)
    {
        _autoScrollPaused = paused;
        ResumeScrollButton.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        ApplyAutoScrollMode(paused);
    }

    private void OnMessagesPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverMessages = true;
        if (_pauseOnHover)
        {
            SetAutoScrollPaused(true);
        }
    }

    private void OnMessagesPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverMessages = false;
        if (_pauseOnHover && _listScrollViewer != null)
        {
            double distanceFromBottom = _listScrollViewer.ScrollableHeight - _listScrollViewer.VerticalOffset;
            if (distanceFromBottom <= 48.0)
            {
                SetAutoScrollPaused(false);
            }
        }
    }

    private void OnListViewScrollChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_listScrollViewer == null) return;
        double distanceFromBottom = _listScrollViewer.ScrollableHeight - _listScrollViewer.VerticalOffset;
        bool paused = distanceFromBottom > 48.0 || (_pauseOnHover && _isPointerOverMessages);
        if (paused != _autoScrollPaused)
        {
            SetAutoScrollPaused(paused);
        }
    }

    private void OnResumeScrollClick(object sender, RoutedEventArgs e)
    {
        SetAutoScrollPaused(false);
        _listScrollViewer?.ChangeView(null, _listScrollViewer.ScrollableHeight, null, disableAnimation: false);
    }

    private void OnComposerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (AutocompleteBorder.Visibility == Visibility.Visible)
        {
            if (e.Key == VirtualKey.Down && AutocompleteList.Items.Count > 0)
            {
                e.Handled = true;
                int next = (AutocompleteList.SelectedIndex + 1) % AutocompleteList.Items.Count;
                AutocompleteList.SelectedIndex = next;
                AutocompleteList.ScrollIntoView(AutocompleteList.Items[next]);
                return;
            }
            if (e.Key == VirtualKey.Up && AutocompleteList.Items.Count > 0)
            {
                e.Handled = true;
                int prev = AutocompleteList.SelectedIndex <= 0 ? AutocompleteList.Items.Count - 1 : AutocompleteList.SelectedIndex - 1;
                AutocompleteList.SelectedIndex = prev;
                AutocompleteList.ScrollIntoView(AutocompleteList.Items[prev]);
                return;
            }
            if (e.Key is VirtualKey.Tab or VirtualKey.Enter && AutocompleteList.Items.Count > 0)
            {
                e.Handled = true;
                string selected = (AutocompleteList.SelectedItem as string) ?? (AutocompleteList.Items[0] as string) ?? string.Empty;
                AcceptAutocomplete(selected);
                return;
            }
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                AutocompleteBorder.Visibility = Visibility.Collapsed;
                AutocompleteList.ItemsSource = null;
                return;
            }
        }
        else if (e.Key == VirtualKey.Escape && ReplyBar.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            OnCancelReplyClick(sender, new RoutedEventArgs());
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            EmitComposerMessage();
        }
        else if (e.Key == VirtualKey.Up && _sentHistory.Count > 0)
        {
            e.Handled = true;
            if (_sentHistoryIndex < _sentHistory.Count - 1) _sentHistoryIndex++;
            ComposerBox.Text = _sentHistory[_sentHistory.Count - 1 - _sentHistoryIndex];
            ComposerBox.SelectionStart = ComposerBox.Text.Length;
        }
        else if (e.Key == VirtualKey.Down && _sentHistoryIndex >= 0)
        {
            e.Handled = true;
            _sentHistoryIndex--;
            ComposerBox.Text = _sentHistoryIndex < 0 ? string.Empty : _sentHistory[_sentHistory.Count - 1 - _sentHistoryIndex];
            ComposerBox.SelectionStart = ComposerBox.Text.Length;
        }
    }

    private void OnComposerTextChanged(object sender, TextChangedEventArgs e)
    {
        int len = ComposerBox.Text?.Length ?? 0;
        if (len >= 400)
        {
            CharCountText.Text = $"{len}/500";
            CharCountText.Visibility = Visibility.Visible;
        }
        else
        {
            CharCountText.Visibility = Visibility.Collapsed;
        }

        UpdateAutocomplete(ComposerBox.Text ?? string.Empty);
    }

    private void UpdateAutocomplete(string text)
    {
        int lastSpace = text.LastIndexOf(' ');
        string token = lastSpace >= 0 ? text[(lastSpace + 1)..] : text;

        if (token.Length >= 2 && token[0] == '@' && _activeChatters != null)
        {
            string query = token[1..];
            List<string> matches = _activeChatters
                .Where(l => l.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .Take(6)
                .Select(l => "@" + l)
                .ToList();
            ShowAutocompleteSuggestions(token, matches);
            return;
        }

        if (token.Length >= 2 && token[0] == ':' && _allEmotes.Count > 0)
        {
            string query = token[1..];
            List<string> matches = _allEmotes
                .Where(em => em.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .Take(6)
                .Select(em => em.Name)
                .ToList();
            ShowAutocompleteSuggestions(token, matches);
            return;
        }

        AutocompleteBorder.Visibility = Visibility.Collapsed;
    }

    private void ShowAutocompleteSuggestions(string prefixToken, List<string> matches)
    {
        if (matches.Count == 0)
        {
            AutocompleteBorder.Visibility = Visibility.Collapsed;
            return;
        }

        _activeAutocompletePrefix = prefixToken;
        AutocompleteList.ItemsSource = matches;
        AutocompleteList.SelectedIndex = 0;
        AutocompleteBorder.Visibility = Visibility.Visible;
    }

    private void OnAutocompleteItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is string completion)
        {
            AcceptAutocomplete(completion);
        }
    }

    private void AcceptAutocomplete(string completion)
    {
        AutocompleteBorder.Visibility = Visibility.Collapsed;
        if (string.IsNullOrEmpty(completion)) return;
        string current = ComposerBox.Text ?? string.Empty;
        if (!string.IsNullOrEmpty(_activeAutocompletePrefix) && current.EndsWith(_activeAutocompletePrefix, StringComparison.Ordinal))
        {
            if (_activeAutocompletePrefix.StartsWith(':'))
            {
                EmoteUsed?.Invoke(this, completion);
            }
            current = current[..^_activeAutocompletePrefix.Length];
        }
        ComposerBox.Text = current + completion + " ";
        ComposerBox.SelectionStart = ComposerBox.Text.Length;
        ComposerBox.Focus(FocusState.Programmatic);
    }

    private void OnCancelReplyClick(object sender, RoutedEventArgs e) => ReplyTargetRequested?.Invoke(this, null);

    private void OnEmotePickerOpening(object sender, object e)
    {
        EmotePickerRepeater.ItemsSource = _filteredEmotes;
        FlyoutHelper.SetLumenTintColor(EmotePickerFlyout, Color.FromArgb(179, 145, 70, 255));
        EmotePickerOpeningRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnEmotePickerClosed(object sender, object e)
    {
        EmotePickerRepeater.ItemsSource = null;
    }

    private void OnEmoteSearchTextChanged(object sender, TextChangedEventArgs e) => ApplyEmoteFilter(EmoteSearchBox.Text);

    private void OnEmoteGroupFilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string group })
        {
            _activeEmoteGroup = group;
            ApplyEmoteFilter(EmoteSearchBox.Text);
        }
    }

    private void ApplyEmoteFilter(string? query)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        IEnumerable<TwitchEmotePickerItem> source = string.IsNullOrEmpty(_activeEmoteGroup)
            ? _allEmotes
            : _allEmotes.Where(em => string.Equals(em.Group, _activeEmoteGroup, StringComparison.OrdinalIgnoreCase));
        List<TwitchEmotePickerItem> filtered = string.IsNullOrWhiteSpace(trimmed)
            ? source.Take(80).ToList()
            : source.Where(em => em.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).Take(80).ToList();
        _filteredEmotes.UpdateInPlace(filtered);
        string groupLabel = string.IsNullOrEmpty(_activeEmoteGroup) ? "All groups" : _activeEmoteGroup;
        EmoteGroupHeaderText.Text = $"{groupLabel} · {filtered.Count} shown";
        EmoteEmptyText.Visibility = EmoteLoadingRing.Visibility == Visibility.Collapsed && _filteredEmotes.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnEmoteItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string emoteName } && !string.IsNullOrWhiteSpace(emoteName))
        {
            string prefix = string.IsNullOrEmpty(ComposerBox.Text) ? "" : ComposerBox.Text.TrimEnd() + " ";
            ComposerBox.Text = $"{prefix}{emoteName} ";
            ComposerBox.SelectionStart = ComposerBox.Text.Length;
            EmoteUsed?.Invoke(this, emoteName);
            EmotePickerFlyout.Hide();
            ComposerBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => EmitComposerMessage();

    private void EmitComposerMessage()
    {
        string text = ComposerBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return;
        _sentHistory.Add(text);
        if (_sentHistory.Count > MaxSentHistory)
        {
            _sentHistory.RemoveAt(0);
        }
        _sentHistoryIndex = -1;
        AutocompleteBorder.Visibility = Visibility.Collapsed;
        ComposerBox.Text = string.Empty;
        CharCountText.Visibility = Visibility.Collapsed;
        SendMessageRequested?.Invoke(this, text);
    }

    private void OnToggleTimestampsClick(object sender, RoutedEventArgs e)
    {
        _showTimestamps = MenuTimestampsItem.IsChecked;
        RefreshVisibleRows();
        ShowTimestampsChanged?.Invoke(this, _showTimestamps);
    }

    private void OnToggleBadgesClick(object sender, RoutedEventArgs e)
    {
        _showBadges = MenuBadgesItem.IsChecked;
        RefreshVisibleRows();
        ShowBadgesChanged?.Invoke(this, _showBadges);
    }

    private void OnTogglePauseOnHoverClick(object sender, RoutedEventArgs e)
    {
        _pauseOnHover = MenuPauseOnHoverItem.IsChecked;
        PauseOnHoverChanged?.Invoke(this, _pauseOnHover);
    }

    private void OnToggleShowDeletedClick(object sender, RoutedEventArgs e)
    {
        _showDeletedMessages = MenuShowDeletedItem.IsChecked;
        RefreshVisibleRows();
        ShowDeletedMessagesChanged?.Invoke(this, _showDeletedMessages);
    }

    private void SyncFontSizeMenuChecks()
    {
        if (_chatFontSize <= 12.4) MenuFontSmallItem.IsChecked = true;
        else if (_chatFontSize >= 14.5) MenuFontLargeItem.IsChecked = true;
        else MenuFontNormalItem.IsChecked = true;
    }

    private void OnSetFontSizeClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string raw } && double.TryParse(raw, out double size))
        {
            _chatFontSize = Math.Clamp(size, 12.0, 18.0);
            SyncFontSizeMenuChecks();
            RefreshVisibleRows();
            FontSizePreferenceChanged?.Invoke(this, _chatFontSize);
        }
    }

    private void OnReconnectClick(object sender, RoutedEventArgs e) => ReconnectRequested?.Invoke(this, EventArgs.Empty);
    private void OnClearMessagesClick(object sender, RoutedEventArgs e) => ClearMessagesRequested?.Invoke(this, EventArgs.Empty);
    private void OnOpenWebRequestedClick(object sender, RoutedEventArgs e) => OpenWebModeRequested?.Invoke(this, EventArgs.Empty);

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            ScrollViewer? nested = FindDescendantScrollViewer(child);
            if (nested != null) return nested;
        }
        return null;
    }
}
