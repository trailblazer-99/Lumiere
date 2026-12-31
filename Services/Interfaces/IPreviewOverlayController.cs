namespace LumiereMediaPlayer.Services;

/// <summary>
/// Controls dismissal and teardown of the transient hover video preview overlay from ViewModels.
/// </summary>
public interface IPreviewOverlayController
{
    void ClosePreview();
    void DisableAndReleasePreview();
}
