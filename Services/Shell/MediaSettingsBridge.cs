using System;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;

namespace LumiereMediaPlayer.Services.Shell;

/// <summary>
/// Default application adapter implementing <see cref="IAudioEffectsController"/> and
/// <see cref="IVideoSettingsBridge"/>. Gracefully no-ops when the DI host or playback
/// session is unavailable (e.g. headless unit tests).
/// </summary>
public sealed class MediaSettingsBridge : IAudioEffectsController, IVideoSettingsBridge
{
    public void ApplyAudioEffects()
    {
        if (App.Services == null) return;
        try
        {
            AppServices.PlaybackViewModel?.Session?.ApplyAudioEffects();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ApplyVoiceClarity(bool enabled)
    {
        if (App.Services == null) return;
        try
        {
            AppServices.PlaybackViewModel?.Session?.ApplyVoiceClarity(enabled);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ApplyNightMode(bool enabled)
    {
        if (App.Services == null) return;
        try
        {
            AppServices.PlaybackViewModel?.Session?.ApplyNightMode(enabled);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void RefreshAiEqualizerMatch(bool enabled)
    {
        if (App.Services == null) return;
        try
        {
            (AppServices.PlaybackViewModel?.Session as PlaybackSession)?.RefreshAiEqualizerMatch(enabled);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void SetAspectRatio(AspectRatioOption aspectRatio)
    {
        if (App.Services == null) return;
        try
        {
            if (AppServices.PlaybackViewModel != null)
            {
                AppServices.PlaybackViewModel.SelectedAspectRatio = aspectRatio;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ClearSeekThumbnailCache()
    {
        if (App.Services == null) return;
        try
        {
            (AppServices.PlaybackViewModel?.Session as PlaybackSession)?.ClearThumbnailCache();
            AppServices.Playback?.CleanupActiveComposition();
            MemoryTrimHelper.TrimWorkingSetAsync(delayMs: 100, deep: true);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void SetHdrBadgeVisible(bool visible)
    {
        if (App.Services == null) return;
        try
        {
            if (AppServices.VideoViewModel != null)
            {
                AppServices.VideoViewModel.ShowHdrBadge = visible;
            }
            AppServices.LumexTelemetryViewModel?.RefreshHdrBadgeVisibility();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ReapplyHdrPipeline()
    {
        if (App.Services == null) return;
        try
        {
            LiquidGlassVideoFrameService.Instance.InvalidateFrostedVideoCache();
            var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
            if (player == null) return;
            Windows.Media.Playback.MediaPlaybackItem? item = player.Source as Windows.Media.Playback.MediaPlaybackItem
                ?? (player.Source as Windows.Media.Playback.MediaPlaybackList)?.CurrentItem;
            AppServices.HdrPipeline?.ConfigurePipeline(player, item);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }
}
