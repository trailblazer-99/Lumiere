namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent navigation pane display-mode and back-button policy extracted from
/// <c>MainWindow.Navigation.cs</c> so layout rules are unit-testable without XAML chrome.
/// </summary>
public static class NavPaneLayoutPolicy
{
    public enum PaneLayoutMode
    {
        LeftCompact = 0,
        Left = 1
    }

    public static PaneLayoutMode ResolvePaneLayoutMode(bool isStreaming, bool isMaximized)
        => isStreaming ? PaneLayoutMode.LeftCompact : (isMaximized ? PaneLayoutMode.Left : PaneLayoutMode.LeftCompact);

    public static bool ShouldShowDetailsOriginFallback(
        bool isFullscreen,
        bool isExpandedLeftPane,
        bool isDetailsPage,
        bool hasOriginPage)
        => !isFullscreen && !isExpandedLeftPane && isDetailsPage && hasOriginPage;
}
