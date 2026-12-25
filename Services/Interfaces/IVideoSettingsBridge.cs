using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Video/HDR settings side-effect port decoupled from <c>AppServices</c> singletons
/// so <c>VideoHdrSettingsViewModel</c> can be unit-tested with simple fakes.
/// </summary>
public interface IVideoSettingsBridge
{
    void SetAspectRatio(AspectRatioOption aspectRatio);
    void ClearSeekThumbnailCache();
    void SetHdrBadgeVisible(bool visible);
    void ReapplyHdrPipeline();
}
