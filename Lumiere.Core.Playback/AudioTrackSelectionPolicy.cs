namespace Lumiere.Core.Playback;

public enum AudioDecoderSupport
{
    Unknown = 0,
    FullySupported = 1,
    Degraded = 2,
    UnsupportedSubtype = 3,
    UnsupportedEncoderProperties = 4
}

public readonly record struct AudioTrackCandidate(
    int Index,
    string Subtype,
    AudioDecoderSupport DecoderSupport);

/// <summary>
/// Pure policy that selects a natively decodable fallback audio track when the current track
/// is unsupported or prone to silent playback (TrueHD/MLP, or DTS without full support / Lumex direct).
/// Returns <c>-1</c> when no track switch is needed or no compatible alternative exists.
/// </summary>
public static class AudioTrackSelectionPolicy
{
    public static int SelectPreferredDecodableAudioTrack(
        IReadOnlyList<AudioTrackCandidate> tracks,
        int currentIndex,
        bool isLumexDirect)
    {
        if (tracks == null || tracks.Count <= 1 || currentIndex < 0 || currentIndex >= tracks.Count)
        {
            return -1;
        }

        static bool IsHardUnsupported(AudioTrackCandidate t) =>
            t.DecoderSupport is AudioDecoderSupport.UnsupportedSubtype
                or AudioDecoderSupport.UnsupportedEncoderProperties ||
            t.Subtype.Contains("TRUEHD", StringComparison.OrdinalIgnoreCase) ||
            t.Subtype.Contains("MLP", StringComparison.OrdinalIgnoreCase);

        static bool IsDts(AudioTrackCandidate t) =>
            t.Subtype.Contains("DTS", StringComparison.OrdinalIgnoreCase);

        static bool IsPreferredNative(AudioTrackCandidate t) =>
            t.DecoderSupport is AudioDecoderSupport.FullySupported or AudioDecoderSupport.Degraded &&
            !IsHardUnsupported(t) &&
            !IsDts(t);

        var current = tracks[currentIndex];
        bool currentIsDts = IsDts(current);
        bool currentShouldSwitch = IsHardUnsupported(current) ||
                                   (currentIsDts && (current.DecoderSupport != AudioDecoderSupport.FullySupported || isLumexDirect));
        if (!currentShouldSwitch)
        {
            return -1;
        }

        for (int i = 0; i < tracks.Count; i++)
        {
            if (i == currentIndex) continue;
            var candidate = tracks[i];
            if (candidate.DecoderSupport == AudioDecoderSupport.FullySupported && IsPreferredNative(candidate))
            {
                return i;
            }
        }

        for (int i = 0; i < tracks.Count; i++)
        {
            if (i == currentIndex) continue;
            var candidate = tracks[i];
            if (IsPreferredNative(candidate))
            {
                return i;
            }
        }

        return -1;
    }
}
