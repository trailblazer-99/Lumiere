namespace Lumiere.Core.Playback;

/// <summary>
/// Pure queue traversal math decoupled from WinUI / MediaFoundation playback state.
/// </summary>
public static class PlaybackQueuePolicy
{
    public static int GetNextWrapIndex(int currentIndex, int queueCount)
    {
        if (queueCount <= 0)
        {
            return -1;
        }

        return (currentIndex + 1) % queueCount;
    }

    public static int GetPreviousWrapIndex(int currentIndex, int queueCount)
    {
        if (queueCount <= 0)
        {
            return -1;
        }

        return currentIndex <= 0 ? queueCount - 1 : currentIndex - 1;
    }
}
