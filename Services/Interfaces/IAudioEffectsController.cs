namespace LumiereMediaPlayer.Services;

/// <summary>
/// Audio DSP side-effect port decoupled from <c>AppServices.PlaybackViewModel.Session</c>
/// so audio settings ViewModels remain cleanly testable in isolation.
/// </summary>
public interface IAudioEffectsController
{
    void ApplyAudioEffects();
    void ApplyVoiceClarity(bool enabled);
    void ApplyNightMode(bool enabled);
    void RefreshAiEqualizerMatch(bool enabled);
}
