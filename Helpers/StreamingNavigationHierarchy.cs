using System;

namespace LumiereMediaPlayer.Helpers
{
    /// <summary>
    /// Tracks hierarchical (n+1) drill-down depth within content/streaming sections
    /// independently of top-level Navigation Bar or compact-flyout option switches.
    /// </summary>
    internal sealed class StreamingNavigationHierarchy
    {
        public int BaseBackStackDepth { get; private set; }
        public int CurrentBackStackDepth { get; private set; }
        public bool HasPendingRootReset { get; private set; }

        /// <summary>
        /// Number of hierarchical Frame steps above the current Navigation Bar root page.
        /// </summary>
        public int HierarchyDepth => Math.Max(0, CurrentBackStackDepth - BaseBackStackDepth);

        public void MarkPendingRootNavigation()
        {
            HasPendingRootReset = true;
        }

        public void ClearPendingRootReset()
        {
            HasPendingRootReset = false;
        }

        public void ResetToRoot(int currentBackStackDepth)
        {
            CurrentBackStackDepth = Math.Max(0, currentBackStackDepth);
            BaseBackStackDepth = CurrentBackStackDepth;
            HasPendingRootReset = false;
        }

        public void OnNavigated(bool isBackOrForwardHistoryStep, int currentBackStackDepth)
        {
            CurrentBackStackDepth = Math.Max(0, currentBackStackDepth);

            // Top-level Navigation Bar / flyout / hub switches start a fresh depth-0 root
            // unless we are explicitly stepping Back/Forward along history.
            if (HasPendingRootReset && !isBackOrForwardHistoryStep)
            {
                BaseBackStackDepth = CurrentBackStackDepth;
                HasPendingRootReset = false;
                return;
            }

            HasPendingRootReset = false;

            if (CurrentBackStackDepth < BaseBackStackDepth)
            {
                BaseBackStackDepth = CurrentBackStackDepth;
            }
        }

        public bool ShouldShowBackButton(
            bool isFullscreen,
            bool isVideoPlaybackActiveOnVideoPage,
            bool isStreamingSection,
            bool webViewCanGoBack,
            bool isExpandedLeftPaneWithoutCompactOverlay)
        {
            if (isFullscreen)
            {
                return false;
            }

            if (isExpandedLeftPaneWithoutCompactOverlay)
            {
                return false;
            }

            if (isVideoPlaybackActiveOnVideoPage)
            {
                return true;
            }

            if (isStreamingSection)
            {
                return HierarchyDepth > 0 || webViewCanGoBack;
            }

            return false;
        }

        public bool CanGoBackHierarchically(bool isStreamingSection, bool webViewCanGoBack, bool frameCanGoBack)
        {
            if (webViewCanGoBack)
            {
                return true;
            }

            if (isStreamingSection)
            {
                return HierarchyDepth > 0 && frameCanGoBack;
            }

            return frameCanGoBack;
        }
    }
}
