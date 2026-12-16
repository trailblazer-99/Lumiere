using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Services;

public sealed record AudioDspProfile(
    float[] BandGainsDb,
    bool VoiceClarityEnabled,
    bool NightModeEnabled,
    string ReverbPreset)
{
    public static AudioDspProfile FlatBypass { get; } = new(
        new float[AudioDspManager.BandCount],
        false,
        false,
        "None");

    public bool HasActiveDsp =>
        VoiceClarityEnabled ||
        NightModeEnabled ||
        !string.Equals(ReverbPreset, "None", StringComparison.OrdinalIgnoreCase) ||
        BandGainsDb.Any(g => MathF.Abs(g) > 0.05f);
}

public readonly record struct ReverbParameters(
    bool IsEnabled,
    double WetDryMix,
    double RoomSize,
    double DecayTime,
    uint ReflectionsDelay,
    byte ReverbDelay,
    byte RearDelay,
    double ReflectionsGain,
    double ReverbGain,
    double Density,
    byte EarlyDiffusion,
    byte LateDiffusion,
    byte LowEQGain,
    byte LowEQCutoff,
    byte HighEQGain,
    byte HighEQCutoff,
    double RoomFilterFreq,
    double RoomFilterMain,
    double RoomFilterHF);

/// <summary>
/// Handles audio categorization, 10-band equalizer curves, Voice Clarity shaping,
/// Night Mode dynamic limiting parameters, spatial reverb presets, and AI preset matching.
/// </summary>
public class AudioDspManager : IAudioDspManager
{
    public const int BandCount = 10;

    public static readonly double[] EqualizerBandFrequencies =
        [32.0, 64.0, 125.0, 250.0, 500.0, 1000.0, 2000.0, 4000.0, 8000.0, 16000.0];

    public static readonly string[] ReverbPresets =
        ["None", "Small Room", "Medium Room", "Large Room", "Concert Hall", "Cave", "Auditorium"];

    public static float[] GetPresetGainsDb(EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Pop => [-2f, -1f, 0f, 2f, 4f, 4f, 2f, 0f, -1f, -2f],
        EqualizerPreset.Rock => [4f, 3f, -1f, -2f, -1f, 1f, 3f, 4f, 4f, 4f],
        EqualizerPreset.Classical => [3f, 2f, 2f, 2f, -1f, -1f, -2f, 0f, 2f, 3f],
        EqualizerPreset.BassBoost => [6f, 5f, 4f, 2f, 0f, 0f, 0f, 0f, 0f, 0f],
        EqualizerPreset.Jazz => [3f, 2f, 1f, 2f, -1f, -1f, 0f, 1f, 2f, 3f],
        EqualizerPreset.HipHop => [5f, 4f, 2f, 3f, -1f, -1f, 1f, 0f, 2f, 3f],
        EqualizerPreset.Electronic => [4f, 4f, 2f, 0f, -2f, 2f, 1f, 2f, 4f, 5f],
        EqualizerPreset.Vocal => [-2f, -3f, -3f, 1f, 4f, 4f, 4f, 2f, 1f, -1f],
        _ => [0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f]
    };

    public static float[] ParseCustomGainsDb(string? csv)
    {
        var result = new float[BandCount];
        if (string.IsNullOrWhiteSpace(csv)) return result;

        var parts = csv.Split(',', StringSplitOptions.TrimEntries);
        for (int i = 0; i < BandCount && i < parts.Length; i++)
        {
            if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float gain) &&
                float.IsFinite(gain))
            {
                result[i] = Math.Clamp(gain, -12f, 12f);
            }
        }
        return result;
    }

    public static string FormatGainsCsv(ReadOnlySpan<float> gainsDb)
    {
        var clamped = new string[BandCount];
        for (int i = 0; i < BandCount; i++)
        {
            float val = i < gainsDb.Length && float.IsFinite(gainsDb[i])
                ? Math.Clamp(gainsDb[i], -12f, 12f)
                : 0f;
            clamped[i] = ((int)MathF.Round(val)).ToString(CultureInfo.InvariantCulture);
        }
        return string.Join(",", clamped);
    }

    /// <summary>
    /// Converts graphical slider dB (-12..+12) to XAudio2 FXEQ linear amplitude multiplier ([0.126, 7.94], 0 dB = 1.0).
    /// </summary>
    public static double DbToLinearGain(double db)
    {
        if (!double.IsFinite(db)) return 1.0;
        double clampedDb = Math.Clamp(db, -18.0, 18.0);
        return Math.Clamp(Math.Pow(10.0, clampedDb / 20.0), 0.126, 7.94);
    }

    public static (uint Loudness, uint Release) GetNightModeLimiterParameters(bool enabled) =>
        enabled ? (650u, 18u) : (1000u, 18u);

    public static ReverbParameters GetReverbParameters(string? preset)
    {
        string normalized = NormalizeReverbPreset(preset);
        return normalized switch
        {
            "Small Room" => new(true, 18.0, 22.0, 0.45, 8, 12, 2, -6.0, -4.0, 65.0, 10, 10, 8, 4, 5, 6, 4800.0, -2.0, -4.0),
            "Medium Room" => new(true, 22.0, 42.0, 0.90, 14, 22, 3, -4.0, -2.0, 75.0, 12, 12, 8, 4, 5, 6, 4500.0, -2.0, -5.0),
            "Large Room" => new(true, 26.0, 65.0, 1.50, 22, 34, 4, -2.0, 0.0, 82.0, 13, 13, 8, 4, 4, 6, 4000.0, -3.0, -6.0),
            "Concert Hall" => new(true, 30.0, 88.0, 2.50, 35, 48, 5, 1.0, 2.5, 92.0, 14, 15, 9, 4, 5, 7, 3600.0, -3.0, -7.0),
            "Cave" => new(true, 36.0, 96.0, 3.60, 55, 65, 5, 3.0, 5.0, 95.0, 15, 15, 10, 5, 3, 5, 2400.0, -4.0, -10.0),
            "Auditorium" => new(true, 28.0, 78.0, 2.00, 28, 40, 4, 0.0, 1.5, 88.0, 14, 14, 8, 4, 4, 6, 4200.0, -2.0, -5.0),
            _ => new(false, 0.0, 0.0, 0.1, 0, 0, 0, 0.0, 0.0, 0.0, 0, 0, 8, 4, 4, 6, 5000.0, 0.0, 0.0)
        };
    }

    public static string NormalizeReverbPreset(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset)) return "None";
        foreach (var candidate in ReverbPresets)
        {
            if (string.Equals(candidate, preset, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }
        return "None";
    }

    public static AudioDspProfile BuildProfile(AppSettings? settings) =>
        BuildProfile(settings, track: null, runtimeEqOverride: null);

    public static AudioDspProfile BuildProfile(
        AppSettings? settings,
        MediaItem? track,
        EqualizerPreset? runtimeEqOverride = null)
    {
        if (settings == null) return AudioDspProfile.FlatBypass;

        EqualizerPreset activeEq = runtimeEqOverride ?? settings.Equalizer;
        float[] gains = activeEq == EqualizerPreset.Custom
            ? ParseCustomGainsDb(settings.CustomEqualizerGains)
            : GetPresetGainsDb(activeEq);

        string effectiveReverb = (track?.IsVideo == true)
            ? "None"
            : NormalizeReverbPreset(settings.SelectedReverbPreset);

        return new AudioDspProfile(
            gains,
            settings.VoiceClarityEnabled,
            settings.NightModeEnabled,
            effectiveReverb);
    }

    public static bool CanRouteTrackThroughDspGraph(MediaItem? track) =>
        CanRouteTrackThroughDspGraph(track, selectedAudioTrackIndex: 0);

    public static bool CanRouteTrackThroughDspGraph(MediaItem? track, int selectedAudioTrackIndex)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.SourcePath))
        {
            return false;
        }

        if (track.IsVideo && selectedAudioTrackIndex > 0)
        {
            return false;
        }

        if (string.Equals(track.Album, "Lumex P2P", StringComparison.Ordinal))
        {
            return false;
        }

        if (Uri.TryCreate(track.SourcePath, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            if (uri.IsLoopback || uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public AudioDspProfile ResolveProfile(AppSettings settings) => BuildProfile(settings);

    public void ApplyEffects(MediaPlayer mediaPlayer, AppSettings settings)
    {
        if (mediaPlayer == null || settings == null) return;

        try
        {
            if (settings.VoiceClarityEnabled)
            {
                mediaPlayer.AudioCategory = MediaPlayerAudioCategory.Speech;
            }
            else if (settings.NightModeEnabled)
            {
                mediaPlayer.AudioCategory = MediaPlayerAudioCategory.Movie;
            }
            else
            {
                mediaPlayer.AudioCategory = NormalizeReverbPreset(settings.SelectedReverbPreset) switch
                {
                    "Concert Hall" or "Cave" or "Auditorium" or "Large Room" => MediaPlayerAudioCategory.Movie,
                    _ => MediaPlayerAudioCategory.Media
                };
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AudioDspManager] ApplyEffects error: {ex.Message}");
        }
    }

    public async Task<EqualizerPreset> DetermineEqualizerPresetAsync(MediaItem track, AppSettings settings)
    {
        if (track == null || settings == null || !settings.AiEqualizerMatcherEnabled)
        {
            return EqualizerPreset.Flat;
        }

        string genre = track.Genre ?? string.Empty;
        string title = track.Title ?? string.Empty;
        string artist = track.Artist ?? string.Empty;
        string searchHint = $"{title} {artist}".Trim();

        // 1. Fast local genre & artist matching
        if (genre.Contains("Rock", StringComparison.OrdinalIgnoreCase) || genre.Contains("Metal", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Rock;
        }
        if (genre.Contains("Pop", StringComparison.OrdinalIgnoreCase) || genre.Contains("Dance", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Pop;
        }
        if (genre.Contains("Electronic", StringComparison.OrdinalIgnoreCase) || genre.Contains("Techno", StringComparison.OrdinalIgnoreCase) || genre.Contains("Club", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Electronic;
        }
        if (genre.Contains("Classical", StringComparison.OrdinalIgnoreCase) || genre.Contains("Orchestral", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Classical;
        }
        if (genre.Contains("Jazz", StringComparison.OrdinalIgnoreCase) || genre.Contains("Blues", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Jazz;
        }
        if (genre.Contains("Speech", StringComparison.OrdinalIgnoreCase) || genre.Contains("Podcast", StringComparison.OrdinalIgnoreCase) || genre.Contains("Vocal", StringComparison.OrdinalIgnoreCase))
        {
            return EqualizerPreset.Vocal;
        }

        // 2. AI matching fallback
        var config = ConfigService.Config;
        bool hasAiProvider = settings.UseLocalAi || !string.IsNullOrWhiteSpace(settings.GeminiApiKey) || (config.UseProxy && !string.IsNullOrEmpty(config.ProxyBaseUrl));
        if (hasAiProvider)
        {
            try
            {
                var apiResult = await AiAssistantService.CategorizeEqualizerAsync(searchHint, genre);
                if (apiResult != EqualizerPreset.Flat)
                {
                    return apiResult;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AudioDspManager] AI Equalizer matching error: {ex.Message}");
            }
        }

        return EqualizerPreset.Flat;
    }
}
