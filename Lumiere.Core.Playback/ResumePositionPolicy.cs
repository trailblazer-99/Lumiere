namespace Lumiere.Core.Playback;

/// <summary>
/// Pure playback resume-position policy ensuring non-finite, negative, or near-end
/// saved positions safely restart from the beginning.
/// </summary>
public static class ResumePositionPolicy
{
    public static double ResolveEffectiveResumePosition(double savedPositionSeconds, double durationSeconds)
    {
        if (!double.IsFinite(savedPositionSeconds) || savedPositionSeconds <= 0)
        {
            return 0;
        }

        if (durationSeconds > 0 && savedPositionSeconds >= Math.Max(0.5, durationSeconds - 5.0))
        {
            return 0;
        }

        return savedPositionSeconds;
    }
}
