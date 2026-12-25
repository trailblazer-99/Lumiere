namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent timing and retention policy for the video hover preview host.
/// Extracted from <c>VideoHoverPreviewHost</c> so timing constants and grace-window
/// decisions can be unit-tested without mounting WinUI visual trees.
/// </summary>
public static class HoverIntentPolicy
{
    public const int LoopIntervalMs = 150;
    public const int ExitGraceMs = 260;
    public const int VideoStartDelayMs = 350;
    public const int WatchdogIntervalMs = 280;
    public const int NeighborHandoffDelayMs = 45;
    public const int EpisodeHoverDebounceMs = 120;
    public const int OpenGraceWindowMs = 260;

    /// <summary>
    /// Returns true while the preview is still within its initial entrance morph grace window.
    /// </summary>
    public static bool IsWithinOpenGraceWindow(double elapsedSinceOpenMs)
        => elapsedSinceOpenMs < OpenGraceWindowMs;

    /// <summary>
    /// Evaluates whether the hover preview watchdog should immediately keep the preview open
    /// before performing cursor hit-testing. Returns <c>false</c> when the preview is hidden
    /// or closing, <c>true</c> when pinned by an interactive state or open grace window, and
    /// <c>null</c> when the caller should fall through to pointer hit-testing.
    /// </summary>
    public static bool? EvaluateRetentionBeforeHitTest(
        bool isVisible,
        bool isClosingAnimated,
        bool isFlyoutOpen,
        bool isExpanded,
        bool isCollapsingToCompact,
        double elapsedSinceOpenMs)
    {
        if (!isVisible || isClosingAnimated)
        {
            return false;
        }

        if (isFlyoutOpen || isExpanded || isCollapsingToCompact)
        {
            return true;
        }

        return IsWithinOpenGraceWindow(elapsedSinceOpenMs) ? true : null;
    }
}
