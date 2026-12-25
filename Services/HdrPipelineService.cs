using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Detects display HDR capability, inspects video content metadata for HDR
/// format, configures the MediaPlayer for optimal HDR/SDR output, and
/// manages display brightness during HDR playback.
///
/// <para>
/// <b>Brightness:</b>  When HDR playback is active the service boosts the
/// monitor brightness to 100 % via the Win32 DDC/CI API (Dxva2.dll) so the
/// display operates at its peak luminance.  Brightness is restored to the
/// user's previous level when HDR playback ends.
/// </para>
/// <para>
/// <b>Tone-mapping:</b>  Configures Media Foundation tone-mapping operator attributes
/// (<c>Reinhard</c>, <c>Aces</c>, <c>Bt2408</c>, <c>Clip</c>) and color space target primaries/curves
/// on the active <see cref="Windows.Media.Playback.MediaPlaybackItem"/> video tracks so that HDR content
/// is accurately tone-mapped down to SDR or mapped for HDR display highlights.
/// </para>
/// <para>
/// <b>Display capability</b> is read from <see cref="AppServices.DisplayManager"/>
/// (the single authoritative <c>DisplayInformation</c> instance) rather than
/// maintaining a duplicate subscription.  Call order in MainWindow must ensure
/// <see cref="Services.Display.AdvancedColorDisplayManager.InitializeForWindow"/> runs
/// before <see cref="Initialize"/>.
/// </para>
/// </summary>
public sealed class HdrPipelineService : IHdrPipelineService
{
    // ── Events ──────────────────────────────────────────────────────

    /// <summary>Raised whenever the HDR state changes.</summary>
    public event EventHandler<HdrStateChangedEventArgs>? HdrStateChanged;

    // ── Verified Windows SDK Media Foundation color attribute GUIDs (mfapi.h / mfobjects.h 10.0.28000.0) ──
    internal static readonly Guid MfMtVideoPrimariesGuid = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    internal static readonly Guid MfMtTransferFunctionGuid = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    internal static readonly Guid MfMtYuvMatrixGuid = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    internal static readonly Guid MfMtVideoNominalRangeGuid = new("c21b8ee5-b956-4071-8daf-325edf5cab11");

    // ── Cached state ────────────────────────────────────────────────

    private DisplayHdrCapability _displayCapability = DisplayHdrCapability.Sdr;
    private HdrContentFormat _contentFormat = HdrContentFormat.None;
    private bool _hdrActive;
    private float _sourceMaxLuminanceNits = 1000f;
    private float _sourceMasteringMaxNits = 1000f;
    private float _sourceMinLuminanceNits = 0.001f;
    private float _sourceMaxFallNits;

    // ── Multi-GPU / Hybrid Graphics environment state ───────────────

    private bool _isDualGpuPresent;
    private string _gpuEnvironmentDescription = "Single GPU Environment";
    private bool _gpuDetectionComplete;

    // ── Content-format cache ─────────────────────────────────────────
    // Avoids re-inspecting all video tracks on fullscreen toggling when the
    // media source hasn't changed.

    private MediaPlaybackItem? _lastDetectedItem;
    /// <summary>
    /// True once <see cref="DetectContentFormat"/> has run to completion for
    /// <see cref="_lastDetectedItem"/>. Allows the cache to also short-circuit
    /// genuine SDR files whose <see cref="_contentFormat"/> is
    /// <see cref="HdrContentFormat.None"/>.
    /// </summary>
    private bool _detectionComplete;
    private MediaPlaybackItem? _lastConfiguredItem;
    private bool? _lastConfiguredHdr;
    private ToneMappingMode? _lastConfiguredToneMapMode;
    private string? _lastConfiguredTrackId;
    private string? _lastConfiguredTrackPath;
    private HdrContentFormat? _lastConfiguredFormat;
    private string? _lastConfiguredTrackHdrFormat;
    private Display.DisplayProfileKind? _lastConfiguredDisplayProfile;
    private bool? _lastConfiguredFrameServer8Bit;
    private HdrMode? _lastConfiguredHdrMode;
    private bool? _lastConfiguredCanStreamHdr;
    private bool? _lastConfiguredWantFrameServer;
    private float? _lastConfiguredDisplayPeakNits;

    // ── Fullscreen transition synchronization & deferral ─────────────
    private bool _isTransitionActive;
    private bool? _pendingFullscreenState;
    private (MediaPlayer player, MediaPlaybackItem? item)? _pendingPipelineConfig;
    private string _lastLoggedPipelineSummary = "";
    private string _lastLoggedDisplayCapSummary = "";
    private static string _lastLoggedToneMapSummary = "";

    private static void LogHdr(string message)
    {
        Debug.WriteLine(message);
        Diagnostics.LumiereDiagnosticsLogger.Log(message);
    }

    // ── Track change monitoring ──────────────────────────────────────
    private MediaPlaybackItem? _monitoredItem;
    private Windows.Foundation.TypedEventHandler<MediaPlaybackItem, Windows.Foundation.Collections.IVectorChangedEventArgs>? _videoTracksChangedHandler;

    // ── Brightness handles ────────────────────────────────────────────

    private IntPtr _hwnd;

    // ── Public read-only state ───────────────────────────────────────

    public DisplayHdrCapability DisplayCapability => _displayCapability;
    public HdrContentFormat ContentFormat => _contentFormat;

    /// <summary>True when a multi-GPU / hybrid graphics environment (e.g. AMD Radeon + NVIDIA GTX/RTX) is detected.</summary>
    public bool IsDualGpuEnvironment => _isDualGpuPresent;

    /// <summary>Human-readable summary of detected video adapters.</summary>
    public string GpuEnvironmentDescription => _gpuEnvironmentDescription;

    /// <summary>
    /// Evaluates if the current display configuration supports HDR output.
    /// This forces a real-time capability refresh.
    /// </summary>
    public bool IsDisplayHdrCapable
    {
        get
        {
            RefreshDisplayCapability();
            return _displayCapability == DisplayHdrCapability.Hdr10 ||
                   _displayCapability == DisplayHdrCapability.DolbyVision ||
                   AppServices.DisplayManager.IsHdrActive;
        }
    }
    public bool IsHdrActive => _hdrActive;
    public bool IsContentHdr => _contentFormat != HdrContentFormat.None;
    internal float SourceMaxLuminanceNits => _sourceMaxLuminanceNits;
    internal float SourceMasteringMaxNits => _sourceMasteringMaxNits;
    internal float SourceMinLuminanceNits => _sourceMinLuminanceNits;
    internal float SourceMaxFallNits => _sourceMaxFallNits;

    public string ContentFormatLabel
    {
        get
        {
            var track = AppServices.Playback.CurrentTrack;
            if (track != null && !string.IsNullOrEmpty(track.HdrFormat) && !track.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase))
            {
                return track.HdrFormat;
            }

            return _contentFormat switch
            {
                HdrContentFormat.Hdr10 => "HDR10",
                HdrContentFormat.Hlg => "HLG",
                HdrContentFormat.DolbyVision => "Dolby Vision",
                _ => "SDR"
            };
        }
    }

    public string DisplayCapabilityLabel => _displayCapability switch
    {
        DisplayHdrCapability.Hdr10 => AppServices.DisplayManager.IsHdrActive
            ? "HDR10 Display"
            : $"HDR Streaming Display ({AppServices.DisplayManager.MaxLuminanceInNits:F0} nits)",
        DisplayHdrCapability.DolbyVision => "Dolby Vision Display",
        DisplayHdrCapability.Wcg => AppServices.DisplayManager.SupportsHdr10
            ? "WCG Display (HDR Off in Windows)"
            : "WCG Display",
        _ => AppServices.DisplayManager.CanStreamHdr
            ? $"HDR Streaming Display ({AppServices.DisplayManager.MaxLuminanceInNits:F0} nits)"
            : (AppServices.DisplayManager.SupportsHdr10 ? "SDR Display (HDR Off in Windows)" : "SDR Display")
    };

    // ── Initialise ───────────────────────────────────────────────────

    /// <summary>
    /// Call once after the main window is ready <b>and after</b>
    /// <see cref="Services.Display.AdvancedColorDisplayManager.InitializeForWindow"/>
    /// has been called, so the display state is already populated.
    /// </summary>
    public void Initialize(Window window)
    {
        try
        {
            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);

            // Attempt emergency brightness recovery in case app previously terminated while overridden
            BrightnessOverrideHelper.TryRestoreEmergencyBaseline();

            // Read initial capability from the already-initialised DisplayManager
            // (no second DisplayInformation object required).
            RefreshDisplayCapability();

            // React to display HDR changes (e.g. user toggles Windows HDR in Settings or moves window across screens)
            AppServices.DisplayManager.AdvancedColorInfoChanged += (_, _) =>
            {
                var dispatcher = App.MainDispatcher;
                if (dispatcher != null)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        try
                        {
                            RefreshDisplayCapability();
                            if (AppServices.Playback.CurrentTrack?.IsVideo == true)
                            {
                                var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
                                if (player != null)
                                {
                                    MediaPlaybackItem? currentItem = null;
                                    if (player.Source is MediaPlaybackItem mpi) currentItem = mpi;
                                    else if (player.Source is MediaPlaybackList mpl) currentItem = mpl.CurrentItem;
                                    if (currentItem != null)
                                    {
                                        ConfigurePipeline(player, currentItem);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHdr($"[HDR] Display capability changed handler error: {ex.Message}");
                        }
                    });
                }
            };

            // Perform non-blocking WMI scan to detect dual-GPU hybrid graphics setups
            // (e.g. integrated AMD Radeon + discrete Nvidia RTX/GTX).
            _ = EnsureGpuEnvironmentDetectedAsync();

            // React to playback state changes (pause/play/stop) to boost or restore brightness
            if (_playbackStateChangedHandler == null)
            {
                _playbackStateChangedHandler = (_, _) =>
                {
                    UpdateBrightnessOverride();
                };
                AppServices.Playback.StateChanged += _playbackStateChangedHandler;
            }

            var initSettings = AppServices.Settings.Current;
            LogHdr($"[HDR] Initialized — display tracking via AdvancedColorDisplayManager (HdrMode={initSettings.HdrMode}, ToneMapping={initSettings.ToneMappingMode}, AutoBoost={initSettings.AutoBoostHdrBrightness}, Backdrop={initSettings.BackdropType}, FullscreenControls={initSettings.FullscreenControlsScheme})");
        }
        catch (Exception ex)
        {
            LogHdr($"[HDR] Initialize error: {ex.Message}");
        }
    }

    /// <summary>
    /// Asynchronously inspects WMI Win32_VideoController on a thread-pool task to detect
    /// multi-GPU / hybrid graphics environments without blocking the UI thread.
    /// </summary>
    private async Task EnsureGpuEnvironmentDetectedAsync()
    {
        if (_gpuDetectionComplete) return;

        try
        {
            var env = await HardwareDetectionService.DetectGpuEnvironmentAsync();
            _isDualGpuPresent = env.HasDualGpu;
            _gpuEnvironmentDescription = env.Summary;

            if (_isDualGpuPresent)
            {
                LogHdr($"[HDR Dual-GPU] Multi-GPU environment detected: {_gpuEnvironmentDescription}. MonitorAdapterLUID=0x{AppServices.DisplayManager.MonitorAdapterLuid:X}.");
            }

            _gpuDetectionComplete = true;
        }
        catch (Exception ex)
        {
            LogHdr($"[HDR Dual-GPU] GPU detection scan failed: {ex.Message}");
            _gpuDetectionComplete = true;
        }
    }

    // ── Display detection ────────────────────────────────────────────

    /// <summary>
    /// Reads the current display capability from <see cref="AppServices.DisplayManager"/>
    /// (the single authoritative <see cref="Microsoft.Graphics.Display.DisplayInformation"/>
    /// wrapper) rather than maintaining a duplicate subscription.
    /// </summary>
    internal static DisplayHdrCapability EvaluateDisplayCapability(IDisplayManager dm)
    {
        if (dm.IsHdrActive)
            return DisplayHdrCapability.Hdr10;
        if (dm.CanStreamHdr)
            return DisplayHdrCapability.Hdr10;
        if (dm.SupportsWcg)
            return DisplayHdrCapability.Wcg;
        return DisplayHdrCapability.Sdr;
    }

    private void RefreshDisplayCapability()
    {
        try
        {
            var dm = AppServices.DisplayManager;
            _displayCapability = EvaluateDisplayCapability(dm);

            string capSummary = $"{_displayCapability}|{dm.IsHdrStreamingCapableOnly}|{dm.IsHdrActive}|{dm.MaxLuminanceInNits:F0}|{dm.IsOnBatteryPower}";
            if (capSummary != _lastLoggedDisplayCapSummary)
            {
                _lastLoggedDisplayCapSummary = capSummary;
                LogHdr($"[HDR] Display capability: {_displayCapability} (StreamOnly={dm.IsHdrStreamingCapableOnly}, ActiveHdr={dm.IsHdrActive}, Peak={dm.MaxLuminanceInNits:F0} nits)");
            }
        }
        catch (Exception ex)
        {
            LogHdr($"[HDR] Display refresh error: {ex.Message}");
            _displayCapability = DisplayHdrCapability.Sdr;
        }
    }

    // ── Content inspection ───────────────────────────────────────────

    /// <summary>
    /// Inspect a <see cref="MediaPlaybackItem"/> after it has opened and
    /// detect its HDR format from video track encoding properties.
    /// Results are cached per item reference so fullscreen toggling does
    /// not re-inspect all tracks unnecessarily.
    /// </summary>
    public HdrContentFormat DetectContentFormat(MediaPlaybackItem? item)
    {
        if (item == null)
        {
            _contentFormat = HdrContentFormat.None;
            _lastDetectedItem = null;
            _detectionComplete = false;
            return _contentFormat;
        }

        var currentTrack = AppServices.Playback.CurrentTrack;
        bool hasTrackHdr = currentTrack != null &&
                           !string.IsNullOrEmpty(currentTrack.HdrFormat) &&
                           !currentTrack.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase);

        // If previously cached as SDR (None) but track metadata now reveals HDR, invalidate the cache
        if (_detectionComplete && _contentFormat == HdrContentFormat.None && hasTrackHdr)
        {
            _detectionComplete = false;
        }

        // ── Cache hit ────────────────────────────────────────────────
        // _detectionComplete is true for both HDR and SDR (None) results so that
        // genuine SDR files don't force a re-scan on every fullscreen toggle.
        if (ReferenceEquals(item, _lastDetectedItem) && _detectionComplete)
        {
            Debug.WriteLine($"[HDR] Content format cached: {_contentFormat}");
            return _contentFormat;
        }

        // Run the scan, then commit both cache fields in exactly one place.
        _contentFormat = ScanContentFormat(item);
        _lastDetectedItem = item;

        // If ScanContentFormat didn't find HDR from tracks yet but track metadata has it, use it
        string? trackHdr = currentTrack?.HdrFormat;
        if (_contentFormat == HdrContentFormat.None && !string.IsNullOrEmpty(trackHdr) && !trackHdr.Equals("SDR", StringComparison.OrdinalIgnoreCase))
        {
            if (trackHdr.Contains("Dolby", StringComparison.OrdinalIgnoreCase) ||
                trackHdr.Contains("DV", StringComparison.OrdinalIgnoreCase))
            {
                _contentFormat = HdrContentFormat.DolbyVision;
            }
            else if (trackHdr.Contains("HLG", StringComparison.OrdinalIgnoreCase))
            {
                _contentFormat = HdrContentFormat.Hlg;
            }
            else
            {
                _contentFormat = HdrContentFormat.Hdr10;
            }
        }

        // Only mark detection complete if we found HDR or video tracks were demuxed,
        // so that an empty track list during early MediaOpened does not falsely freeze detection as SDR.
        if (_contentFormat != HdrContentFormat.None || item.VideoTracks.Count > 0)
        {
            _detectionComplete = true;
        }

        return _contentFormat;
    }

    private static readonly Guid MfMtMpeg2ProfileGuid = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");

    /// <summary>
    /// Returns true when the demuxed encoding properties describe an 8-bit H.264/AVC stream
    /// with no PQ/HLG transfer function or BT.2020 primaries signaled.
    /// </summary>
    internal static bool IsConfirmed8BitSdrAvcEncoding(
        string? subtype,
        uint? mpeg2Profile,
        uint? transferFunction,
        uint? videoPrimaries)
    {
        if (string.IsNullOrWhiteSpace(subtype))
        {
            return false;
        }

        bool isAvc = subtype.Contains("H264", StringComparison.OrdinalIgnoreCase) ||
                     subtype.Contains("H.264", StringComparison.OrdinalIgnoreCase) ||
                     subtype.Contains("AVC", StringComparison.OrdinalIgnoreCase) ||
                     subtype.Contains("34363248", StringComparison.OrdinalIgnoreCase) ||
                     subtype.Contains("31435641", StringComparison.OrdinalIgnoreCase);
        if (!isAvc ||
            subtype.Contains("DOLBY", StringComparison.OrdinalIgnoreCase) ||
            subtype.Contains("HDR", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // H.264 High 10 (profile 110) can carry 10-bit PQ/HLG; 8-bit Baseline/Main/High cannot.
        if (mpeg2Profile == 110)
        {
            return false;
        }

        // Explicit PQ (15), HLG (16), or BT.2020 primaries (9) always win if signaled in bitstream.
        if (transferFunction == 15 || transferFunction == 16 || videoPrimaries == 9)
        {
            return false;
        }

        return true;
    }

    private static bool IsConfirmed8BitSdrAvcTrack(MediaPlaybackItem? item)
    {
        if (item == null)
        {
            return false;
        }

        try
        {
            if (item.VideoTracks.Count == 0)
            {
                return false;
            }

            bool inspectedAny = false;
            foreach (var track in item.VideoTracks)
            {
                var props = track.GetEncodingProperties();
                if (props == null) continue;

                inspectedAny = true;
                uint? profile = SafeTryGetProperty(props.Properties, MfMtMpeg2ProfileGuid, out var pVal) && pVal is uint pNum ? pNum : null;
                uint? tf = SafeTryGetProperty(props.Properties, MfMtTransferFunctionGuid, out var tfVal) && tfVal is uint tfNum ? tfNum : null;
                uint? prims = SafeTryGetProperty(props.Properties, MfMtVideoPrimariesGuid, out var prVal) && prVal is uint prNum ? prNum : null;

                if (!IsConfirmed8BitSdrAvcEncoding(props.Subtype, profile, tf, prims))
                {
                    return false;
                }
            }

            return inspectedAny;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Internal detection scan — iterates video tracks and applies a 6-layer
    /// fallback chain. Does NOT touch _lastDetectedItem or _detectionComplete;
    /// the public wrapper handles that.
    /// </summary>
    private HdrContentFormat ScanContentFormat(MediaPlaybackItem item)
    {
        try
        {
            bool isConfirmedSdrAvc = IsConfirmed8BitSdrAvcTrack(item);

            // Layer 0 — Direct container and file metadata inspection
            // Never allow source-file HDR labels (e.g. from an HDR MKV remuxed/transcoded to 8-bit H.264 SDR)
            // to force PQ/BT.2020 tone-mapping onto a confirmed 8-bit SDR AVC video stream.
            var currentTrack = AppServices.Playback.CurrentTrack;
            if (!isConfirmedSdrAvc && currentTrack != null)
            {
                if (!string.IsNullOrEmpty(currentTrack.HdrFormat) && !currentTrack.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase))
                {
                    if (currentTrack.HdrFormat.Contains("Dolby", StringComparison.OrdinalIgnoreCase) ||
                        currentTrack.HdrFormat.Contains("DV", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: Dolby Vision from CurrentTrack.HdrFormat ({currentTrack.HdrFormat})");
                        return HdrContentFormat.DolbyVision;
                    }
                    if (currentTrack.HdrFormat.Contains("HLG", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: HLG from CurrentTrack.HdrFormat ({currentTrack.HdrFormat})");
                        return HdrContentFormat.Hlg;
                    }
                    if (currentTrack.HdrFormat.Contains("HDR", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: HDR10 from CurrentTrack.HdrFormat ({currentTrack.HdrFormat})");
                        return HdrContentFormat.Hdr10;
                    }
                }
            }

            string? sourcePath = currentTrack?.SourcePath;
            ContainerTrackInfo? vTrack = null;
            bool isExplicitSdr = isConfirmedSdrAvc;

            if (!string.IsNullOrEmpty(sourcePath))
            {
                var containerTracks = MediaTrackFormatHelper.GetContainerTracks(sourcePath);
                vTrack = containerTracks.Find(t => t.TrackType == 1);

                if (vTrack != null && !string.IsNullOrEmpty(vTrack.HdrFormat))
                {
                    if (vTrack.HdrFormat.Contains("Dolby", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.HdrFormat.Contains("DV", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: Dolby Vision from container video track ({vTrack.HdrFormat})");
                        SyncCurrentTrackHdr(currentTrack, "Dolby Vision", vTrack);
                        return HdrContentFormat.DolbyVision;
                    }
                    if (vTrack.HdrFormat.Contains("HLG", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: HLG from container video track ({vTrack.HdrFormat})");
                        SyncCurrentTrackHdr(currentTrack, "HLG", vTrack);
                        return HdrContentFormat.Hlg;
                    }
                    if (vTrack.HdrFormat.Contains("HDR", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine($"[HDR] Detected: HDR10 from container video track ({vTrack.HdrFormat})");
                        SyncCurrentTrackHdr(currentTrack, "HDR10", vTrack);
                        return HdrContentFormat.Hdr10;
                    }
                }

                if (vTrack != null)
                {
                    if (vTrack.TransferCharacteristics == 16)
                    {
                        Debug.WriteLine("[HDR] Detected: HDR10 from container transfer function ST 2084 / PQ");
                        SyncCurrentTrackHdr(currentTrack, "HDR10", vTrack);
                        return HdrContentFormat.Hdr10;
                    }
                    if (vTrack.TransferCharacteristics == 18)
                    {
                        Debug.WriteLine("[HDR] Detected: HLG from container transfer function ARIB STD-B67");
                        SyncCurrentTrackHdr(currentTrack, "HLG", vTrack);
                        return HdrContentFormat.Hlg;
                    }
                    if (vTrack.ColorPrimaries == 9 && (vTrack.BitDepth >= 10 || vTrack.VideoBitDepth >= 10))
                    {
                        Debug.WriteLine("[HDR] Detected: HDR10 from container BT.2020 10-bit primaries");
                        SyncCurrentTrackHdr(currentTrack, "HDR10", vTrack);
                        return HdrContentFormat.Hdr10;
                    }
                    if (vTrack.CodecId.Equals("dvh1", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.CodecId.Equals("dvhe", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.CodecId.Equals("dovi", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.CodecId.Contains("DOLBY_VISION", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.CodecId.Contains("DOLBY VISION", StringComparison.OrdinalIgnoreCase) ||
                        vTrack.CodecId.Contains("DOVI", StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.WriteLine("[HDR] Detected: Dolby Vision from container codec ID");
                        SyncCurrentTrackHdr(currentTrack, "Dolby Vision", vTrack);
                        return HdrContentFormat.DolbyVision;
                    }

                    // Explicit SDR indicators from container
                    if ((vTrack.ColorPrimaries == 1 || vTrack.TransferCharacteristics == 1) &&
                        (vTrack.BitDepth <= 8 && vTrack.VideoBitDepth <= 8))
                    {
                        isExplicitSdr = true;
                    }
                }
            }

            foreach (var track in item.VideoTracks)
            {
                var props = track.GetEncodingProperties();
                if (props == null) continue;

                // Explicit SDR indicators from Media Foundation stream properties
                if (props.Properties.TryGetValue(MfMtTransferFunctionGuid, out var tfVal) &&
                    tfVal is uint tfNum && (tfNum == 1 || tfNum == 5))
                {
                    isExplicitSdr = true;
                }
                if (props.Properties.TryGetValue(MfMtVideoPrimariesGuid, out var prVal) &&
                    prVal is uint prNum && prNum == 2)
                {
                    isExplicitSdr = true;
                }

                // Layer 1 — Dolby Vision: subtype string
                if (props.Subtype != null &&
                    props.Subtype.Contains("DOLBY", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine("[HDR] Detected: Dolby Vision from track subtype");
                    SyncCurrentTrackHdr(currentTrack, "Dolby Vision", null);
                    return HdrContentFormat.DolbyVision;
                }

                // Layer 2 — MF_MT_TRANSFER_FUNCTION (mfobjects.h)
                //   15 = MFVideoTransFunc_2084 (SMPTE ST 2084 / PQ) → HDR10
                //   16 = MFVideoTransFunc_HLG  (ARIB STD-B67 / HLG)  → HLG
                if (props.Properties.TryGetValue(
                    MfMtTransferFunctionGuid,
                    out var tfValue) && tfValue is uint tf)
                {
                    if (tf == 15)
                    {
                        Debug.WriteLine("[HDR] Detected: HDR10 (PQ/ST2084) from track encoding properties");
                        SyncCurrentTrackHdr(currentTrack, "HDR10", null);
                        return HdrContentFormat.Hdr10;
                    }
                    if (tf == 16)
                    {
                        Debug.WriteLine("[HDR] Detected: HLG from track encoding properties");
                        SyncCurrentTrackHdr(currentTrack, "HLG", null);
                        return HdrContentFormat.Hlg;
                    }
                }

                // Layer 3 — MF_MT_VIDEO_PRIMARIES — BT.2020 = 9  →  likely HDR
                if (props.Properties.TryGetValue(
                    MfMtVideoPrimariesGuid,
                    out var primValue) && primValue is uint prims && prims == 9)
                {
                    Debug.WriteLine("[HDR] Inferred HDR10 from BT.2020 primaries");
                    SyncCurrentTrackHdr(currentTrack, "HDR10", null);
                    return HdrContentFormat.Hdr10;
                }

                // Layer 4 — Subtype string contains "HDR"
                if (!string.IsNullOrEmpty(props.Subtype) &&
                    props.Subtype.Contains("HDR", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine($"[HDR] Detected HDR from subtype: {props.Subtype}");
                    SyncCurrentTrackHdr(currentTrack, "HDR10", null);
                    return HdrContentFormat.Hdr10;
                }

                // Layer 5 — HEVC/VP9 Main10 profile (MPEG-2 profile GUID, value 2)
                // Note: Main10 alone indicates 10-bit color depth, not High Dynamic Range.
                // Standard 10-bit SDR videos (e.g. anime or SDR Blu-ray encodes) must not be flagged as HDR.
                if (props.Properties.TryGetValue(
                    MfMtMpeg2ProfileGuid,
                    out var profileVal) && profileVal is uint profile &&
                    props.Subtype != null &&
                    (props.Subtype.Contains("HEVC", StringComparison.OrdinalIgnoreCase) ||
                     props.Subtype.Contains("H265", StringComparison.OrdinalIgnoreCase) ||
                     props.Subtype.Contains("VP90", StringComparison.OrdinalIgnoreCase) ||
                     props.Subtype.Contains("35363248", StringComparison.OrdinalIgnoreCase)) &&
                    profile == 2)
                {
                    bool hasHdrCharacteristics = (SafeTryGetProperty(props.Properties, MfMtVideoPrimariesGuid, out var pv) && pv is uint p && p == 9) ||
                                                 (SafeTryGetProperty(props.Properties, MfMtTransferFunctionGuid, out var tv) && tv is uint t && (t == 15 || t == 16));

                    if (hasHdrCharacteristics)
                    {
                        Debug.WriteLine("[HDR] Inferred HDR10 from HEVC/VP9 10-bit profile with BT.2020/HDR metadata");
                        SyncCurrentTrackHdr(currentTrack, "HDR10", null);
                        return HdrContentFormat.Hdr10;
                    }
                }
            }

            // Layer 6 — Weak fallback heuristic: Check filename regex ONLY IF container metadata and MediaSource properties are inconclusive
            if (!isExplicitSdr && !string.IsNullOrEmpty(sourcePath))
            {
                string fName = System.IO.Path.GetFileName(sourcePath);
                if (Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(DV|DoVi|Dolby[\s._\-]?Vision)(?:$|[\s._\-\])+])"))
                {
                    Debug.WriteLine("[HDR] Inferred Dolby Vision from filename heuristic (weak fallback)");
                    SyncCurrentTrackHdr(currentTrack, "Dolby Vision", vTrack);
                    return HdrContentFormat.DolbyVision;
                }

                if (Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(HDR|HDR10|HDR10\+|HLG|ST2084|ST-2084|BT2020|BT\.2020)(?:$|[\s._\-\])+])"))
                {
                    Debug.WriteLine("[HDR] Inferred HDR10 from filename heuristic (weak fallback)");
                    SyncCurrentTrackHdr(currentTrack, "HDR10", vTrack);
                    return HdrContentFormat.Hdr10;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR] Content detection error: {ex.Message}");
        }

        // All layers exhausted — content is SDR.
        Debug.WriteLine("[HDR] Content format: SDR (no HDR metadata found)");
        return HdrContentFormat.None;
    }

    private static void SyncCurrentTrackHdr(MediaItem? currentTrack, string hdrFormat, ContainerTrackInfo? vTrack)
    {
        if (currentTrack == null) return;
        if (string.IsNullOrEmpty(currentTrack.HdrFormat) || currentTrack.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase))
        {
            currentTrack.HdrFormat = hdrFormat;
        }
        if (vTrack != null && (vTrack.BitDepth >= 10 || vTrack.VideoBitDepth >= 10))
        {
            currentTrack.BitDepth = $"{Math.Max(vTrack.BitDepth, vTrack.VideoBitDepth)}-bit";
        }
        else if (hdrFormat != "SDR" && (string.IsNullOrEmpty(currentTrack.BitDepth) || currentTrack.BitDepth == "8-bit"))
        {
            currentTrack.BitDepth = "10-bit";
        }
    }

    private void SyncSourceLuminanceFromContainer(string? sourcePath)
    {
        float maxCll = 0f;
        float maxMdl = 0f;
        float minMdl = 0f;
        float maxFall = 0f;
        bool hasMdlMin = false;
        if (!string.IsNullOrEmpty(sourcePath))
        {
            try
            {
                var vTrack = MediaTrackFormatHelper.GetContainerTracks(sourcePath).Find(t => t.TrackType == 1);
                if (vTrack != null)
                {
                    maxCll = vTrack.MaxCllNits;
                    maxMdl = vTrack.MasteringMaxLuminanceNits;
                    minMdl = vTrack.MasteringMinLuminanceNits;
                    maxFall = vTrack.MaxFallNits;
                    hasMdlMin = vTrack.MasteringMaxLuminanceNits >= 100f;
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        _sourceMasteringMaxNits = maxMdl >= 100f ? maxMdl : 1000f;
        _sourceMaxLuminanceNits = maxCll >= 100f ? maxCll : _sourceMasteringMaxNits;
        _sourceMinLuminanceNits = hasMdlMin && minMdl >= 0f ? Math.Clamp(minMdl, 0f, 10f) : 0.001f;
        _sourceMaxFallNits = maxFall >= 10f ? maxFall : 0f;
    }

    // ── Pipeline configuration ────────────────────────────────────────

    /// <summary>
    /// Configure the MediaPlayer HDR pipeline.  Call this from:
    /// <list type="bullet">
    ///   <item><description><c>OnMediaPlayerMediaOpened</c> in PlaybackSession (windowed + fullscreen)</description></item>
    ///   <item><description>When fullscreen is entered while media is already playing</description></item>
    ///   <item><description>When the user changes HDR settings</description></item>
    /// </list>
    /// </summary>
    public void ConfigurePipeline(MediaPlayer player, MediaPlaybackItem? item)
    {
        var settings = AppServices.Settings.Current;

        // Clean up previous track change monitoring if switching items
        if (!ReferenceEquals(item, _monitoredItem))
        {
            UnsubscribeMonitoredItem();
        }

        // Refresh display capability in real-time before checking if we should enable HDR output.
        // Reads from the shared DisplayManager — no duplicate COM call.
        RefreshDisplayCapability();

        // 1. Detect content format (cached per item — skips track scan on fullscreen toggle)
        var format = DetectContentFormat(item);

        bool hasVideoTracks = item != null && item.VideoTracks.Count > 0;

        // If item has no video tracks yet, subscribe to VideoTracksChanged so we re-run
        // once Media Foundation finishes asynchronous demuxing.
        if (item != null && !hasVideoTracks)
        {
            _monitoredItem = item;
            _videoTracksChangedHandler = (senderItem, _) =>
            {
                if (senderItem.VideoTracks.Count > 0)
                {
                    UnsubscribeMonitoredItem();

                    // Invalidate item detection cache so fresh demuxed tracks are scanned
                    if (ReferenceEquals(_lastDetectedItem, senderItem))
                    {
                        _detectionComplete = false;
                    }

                    var dispatcher = App.MainDispatcher;
                    if (dispatcher != null)
                    {
                        dispatcher.TryEnqueue(() =>
                        {
                            ConfigurePipeline(player, senderItem);
                        });
                    }
                    else
                    {
                        ConfigurePipeline(player, senderItem);
                    }
                }
            };
            item.VideoTracksChanged += _videoTracksChangedHandler;
        }

        // 2. Determine whether HDR output (and brightness override) should be active.
        //
        //    ForceOn  — user explicitly opted in; always boost regardless of display or content.
        //    ForceSdr — user explicitly opted out; always tone-map down to SDR.
        //    Auto     — enable only when playing detected HDR content on an HDR-capable screen
        //               (including laptops that support "Stream HDR video" but report an SDR desktop).
        var currentTrack = AppServices.Playback.CurrentTrack;
        string? cfgTrackHdr = currentTrack?.HdrFormat;
        bool isConfirmedSdrAvc = IsConfirmed8BitSdrAvcTrack(item);
        bool hasTrackHdr = !isConfirmedSdrAvc &&
                           !string.IsNullOrEmpty(cfgTrackHdr) &&
                           !cfgTrackHdr.Equals("SDR", StringComparison.OrdinalIgnoreCase);

        if (format == HdrContentFormat.None && hasTrackHdr && cfgTrackHdr != null)
        {
            format = cfgTrackHdr.Contains("Dolby", StringComparison.OrdinalIgnoreCase) ||
                     cfgTrackHdr.Contains("DV", StringComparison.OrdinalIgnoreCase)
                ? HdrContentFormat.DolbyVision
                : cfgTrackHdr.Contains("HLG", StringComparison.OrdinalIgnoreCase)
                    ? HdrContentFormat.Hlg
                    : HdrContentFormat.Hdr10;
            _contentFormat = format;
        }

        bool isDisplayHdr = AppServices.DisplayManager.IsHdrActive;
        bool isDisplayHdrCapable = isDisplayHdr || AppServices.DisplayManager.CanStreamHdr;
        bool isContentHdr = format != HdrContentFormat.None || hasTrackHdr;

        bool shouldEnableHdr = settings.HdrMode switch
        {
            HdrMode.ForceOn => true,   // always boost — user's explicit choice
            HdrMode.ForceSdr => false,  // always SDR   — user's explicit choice
            _ => isContentHdr && isDisplayHdrCapable
        };
        SyncSourceLuminanceFromContainer(currentTrack?.SourcePath);
        _hdrActive = shouldEnableHdr;
        var activeProfile = AppServices.DisplayManager.ActiveDisplayProfile;

        // Fast-path: Skip re-negotiating Media Foundation video track encoding properties if the track,
        // HDR format, display profile, and tone-mapping configuration have not changed (prevents dropped
        // frames, MPO renegotiation, and microstutter on fullscreen toggles).
        // HDR-04: Remove premature fast-path returns when demuxed video tracks count is zero (mpi.VideoTracks.Count == 0).
        bool isSameItem = ReferenceEquals(item, _lastConfiguredItem) ||
                          (currentTrack != null &&
                           !string.IsNullOrEmpty(_lastConfiguredTrackPath) &&
                           string.Equals(currentTrack.SourcePath, _lastConfiguredTrackPath, StringComparison.OrdinalIgnoreCase)) ||
                          (currentTrack != null &&
                           !string.IsNullOrEmpty(_lastConfiguredTrackId) &&
                           string.Equals(currentTrack.Id, _lastConfiguredTrackId, StringComparison.Ordinal));

        bool isSameHdrFormat = _lastConfiguredFormat == format &&
                               string.Equals(_lastConfiguredTrackHdrFormat, currentTrack?.HdrFormat, StringComparison.OrdinalIgnoreCase);

        bool isSameDisplayProfile = _lastConfiguredDisplayProfile == activeProfile;
        bool wantFrameServer = Display.LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo;
        bool isFrameServer8Bit = wantFrameServer &&
                                 !Display.LiquidGlassVideoFrameService.Instance.WillUseHdrFloatPipeline();
        bool currentCanStreamHdr = AppServices.DisplayManager.CanStreamHdr;
        float currentPeakNits = AppServices.DisplayManager.MaxLuminanceInNits;

        if (hasVideoTracks && isSameItem && isSameHdrFormat && isSameDisplayProfile &&
            _lastConfiguredHdr == shouldEnableHdr &&
            _lastConfiguredHdrMode == settings.HdrMode &&
            _lastConfiguredToneMapMode == settings.ToneMappingMode &&
            _lastConfiguredFrameServer8Bit == isFrameServer8Bit &&
            _lastConfiguredWantFrameServer == wantFrameServer &&
            _lastConfiguredCanStreamHdr == currentCanStreamHdr &&
            _lastConfiguredDisplayPeakNits is float prevPeak &&
            MathF.Abs(prevPeak - currentPeakNits) < 5f)
        {
            _hdrActive = shouldEnableHdr;
            if (!_isTransitionActive && !((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsFullscreenTransitioning ?? false))
            {
                UpdateBrightnessOverride();
            }
            else
            {
                _pendingFullscreenState = _isAppFullscreen;
            }
            return;
        }

        // Defer Media Foundation tone-mapping operator reconfiguration if mid-transition
        // to prevent display driver / DWM HDMI/MPO handshake glitches during morph animations.
        if (_isTransitionActive || ((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsFullscreenTransitioning ?? false))
        {
            LogHdr("[HDR] Deferring pipeline tone-mapping reconfiguration until fullscreen transition completes and window settles.");
            _pendingPipelineConfig = (player, item);
            return;
        }

        // 3. Ensure the native MPO pipeline handles HDR or inline-route Frame-Server GPU shader pipeline
        if (player.IsVideoFrameServerEnabled != wantFrameServer &&
            App.Services?.GetService(typeof(IShellChromeService)) is IShellChromeService shellChrome &&
            shellChrome.IsWindowAttached &&
            PlaybackSessionIsActiveForPipeline(player))
        {
            _ = shellChrome.SetVideoFrameServerModeAsync(wantFrameServer);
        }
        else
        {
            TryConfigureNativePipeline(player, shouldEnableHdr, _isDualGpuPresent);
        }

        // HDR-04: If tracks haven't been demuxed yet, defer tone-mapping configuration until VideoTracksChanged fires
        if (!hasVideoTracks && item != null)
        {
            Debug.WriteLine("[HDR] Deferring tone-mapping configuration: video tracks have not demuxed yet.");
            _pendingPipelineConfig = (player, item);
            _hdrActive = shouldEnableHdr;
            UpdateBrightnessOverride();
            return;
        }

        // 4. Configure Media Foundation tone-mapping operator and display-adaptive color grading
        ApplyToneMapping(item, settings.ToneMappingMode, shouldEnableHdr, isContentHdr, format, isFrameServer8Bit);

        _hdrActive = shouldEnableHdr;
        _lastConfiguredItem = item;
        _lastConfiguredHdr = shouldEnableHdr;
        _lastConfiguredToneMapMode = settings.ToneMappingMode;
        _lastConfiguredTrackId = currentTrack?.Id;
        _lastConfiguredTrackPath = currentTrack?.SourcePath;
        _lastConfiguredFormat = format;
        _lastConfiguredTrackHdrFormat = currentTrack?.HdrFormat;
        _lastConfiguredDisplayProfile = activeProfile;
        _lastConfiguredFrameServer8Bit = isFrameServer8Bit;
        _lastConfiguredHdrMode = settings.HdrMode;
        _lastConfiguredCanStreamHdr = currentCanStreamHdr;
        _lastConfiguredWantFrameServer = wantFrameServer;
        _lastConfiguredDisplayPeakNits = currentPeakNits;
        UpdateBrightnessOverride();

        var args = new HdrStateChangedEventArgs
        {
            IsHdrActive = _hdrActive,
            ContentFormat = _contentFormat,
            DisplayCapability = _displayCapability,
            ToneMappingMode = settings.ToneMappingMode,
            PeakBrightnessNits = (int)AppServices.DisplayManager.MaxLuminanceInNits,
            IsDualGpuEnvironment = _isDualGpuPresent,
            IsHdrStreamingCapableOnly = AppServices.DisplayManager.IsHdrStreamingCapableOnly
        };

        string currentSummary = $"{_hdrActive}|{_contentFormat}|{_displayCapability}|{settings.HdrMode}|{settings.ToneMappingMode}|{wantFrameServer}|{isFrameServer8Bit}|{AppServices.DisplayManager.MaxLuminanceInNits:F0}|{_sourceMaxLuminanceNits:F0}";
        if (currentSummary != _lastLoggedPipelineSummary)
        {
            _lastLoggedPipelineSummary = currentSummary;
            LogHdr($"[HDR] Pipeline — active={_hdrActive}, " +
                   $"content={_contentFormat} (srcMax={_sourceMaxLuminanceNits:F0} nits), " +
                   $"display={_displayCapability} (Profile={AppServices.DisplayManager.ActiveDisplayProfile}, HdrActive={AppServices.DisplayManager.IsHdrActive}, CanStream={AppServices.DisplayManager.CanStreamHdr}), " +
                   $"routing={(wantFrameServer ? (isFrameServer8Bit ? "FrameServer-8bit" : "FrameServer-FP16") : "Native-MPO")}, " +
                   $"dualGpu={_isDualGpuPresent}, hdrMode={settings.HdrMode}, toneMap={settings.ToneMappingMode}, peak={AppServices.DisplayManager.MaxLuminanceInNits:F0} nits");
        }

        HdrStateChanged?.Invoke(this, args);
    }

    private void UnsubscribeMonitoredItem()
    {
        if (_monitoredItem != null && _videoTracksChangedHandler != null)
        {
            try { _monitoredItem.VideoTracksChanged -= _videoTracksChangedHandler; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _monitoredItem = null;
            _videoTracksChangedHandler = null;
        }
    }

    // ── Native MPO pipeline ───────────────────────────────────────────

    private static void TryConfigureNativePipeline(MediaPlayer player, bool isHdrActive, bool isDualGpu)
    {
        try
        {
            bool wantFrameServer = Display.LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo;
            if (wantFrameServer)
            {
                Display.LiquidGlassVideoFrameService.Instance.AttachMediaPlayer(player);
                LogHdr("[HDR] Preserving VideoFrameServer for Liquid Glass / Frame-Server shader pipeline");
            }
            else if (player.IsVideoFrameServerEnabled)
            {
                // Always disable VideoFrameServer mode for HDR or Dual GPU environments so Media Foundation
                // uses native DXGI shared-surface Multi-Plane Overlay (MPO) and preserves 10-bit P010 HDR
                // color metadata across GPU adapters without PCIe system-memory readback.
                player.IsVideoFrameServerEnabled = false;
                LogHdr("[HDR] Disabled VideoFrameServer — native MPO pipeline active");
            }

            // Ensure RealTimePlayback is ALWAYS disabled for media file playback.
            // Enabling RealTimePlayback disables the preroll buffer and frame lookahead, causing
            // severe stuttering, dropped frames, and GPU driver buffer underflows/crashes on hybrid GPUs.
            if (player.RealTimePlayback)
            {
                player.RealTimePlayback = false;
                LogHdr("[HDR] Disabled RealTimePlayback to preserve Media Foundation preroll and frame queue stability");
            }
        }
        catch (Exception ex)
        {
            LogHdr($"[HDR] Pipeline configuration failed: {ex.Message}");
        }
    }

    internal void RefreshFrameServerToneMapping()
    {
        if (_lastConfiguredItem == null)
        {
            return;
        }

        var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
        if (player != null)
        {
            ConfigurePipeline(player, _lastConfiguredItem);
        }
    }

    internal static uint ResolveToneMappingOperator(
        ToneMappingMode mode,
        bool isDisplayHdr,
        Display.DisplayProfileKind displayProfile,
        bool isFrameServer8BitFallback = false)
    {
        if (isDisplayHdr && !isFrameServer8BitFallback)
        {
            return 3u;
        }

        return mode switch
        {
            ToneMappingMode.DisplayAdaptive => displayProfile switch
            {
                Display.DisplayProfileKind.TrueHdrOledOrMiniLed => isFrameServer8BitFallback ? 1u : 3u,
                Display.DisplayProfileKind.EntryHdr => (isDisplayHdr && !isFrameServer8BitFallback) ? 3u : 1u,
                Display.DisplayProfileKind.WideColorGamutSdr => 1u,
                _ => 1u
            },
            ToneMappingMode.Bt2408 => 2u,
            ToneMappingMode.Aces => 1u,
            ToneMappingMode.Reinhard => 0u,
            ToneMappingMode.Clip => 3u,
            _ => 1u
        };
    }

    private static void ApplyToneMapping(MediaPlaybackItem? item, ToneMappingMode mode, bool isHdrActive, bool isContentHdr, HdrContentFormat contentFormat, bool isFrameServer8BitFallback = false)
    {
        if (item == null || item.VideoTracks.Count == 0)
        {
            return;
        }

        try
        {
            var displayManager = AppServices.DisplayManager;
            var displayProfile = displayManager.ActiveDisplayProfile;
            float peakNits = displayManager.MaxLuminanceInNits;
            float sdrWhiteNits = displayManager.SdrWhiteLevelInNits;

            bool isDisplayHdr = isHdrActive && displayManager.IsHdrActive;

            // Use direct passthrough (3u) only when native MPO or true FP16 scRGB Frame-Server is active.
            // If Frame-Server fell back to 8-bit BGRA8, apply ACES / user tone-mapping so bright highlights roll off cleanly.
            uint toneMapOperatorIndex = ResolveToneMappingOperator(mode, isDisplayHdr, displayProfile, isFrameServer8BitFallback);

            foreach (var track in item.VideoTracks)
            {
                try
                {
                    var props = track.GetEncodingProperties();
                    if (props?.Properties != null)
                    {
                        if (isContentHdr)
                        {
                            // Tag verified SDK color attributes (reading/downstream inspection; GPU shader performs pixel tone-mapping in Frame-Server mode)
                            SafeSetProperty(props.Properties, MfMtVideoPrimariesGuid, 9u);      // MFVideoPrimaries_BT2020 (9)
                            SafeSetProperty(props.Properties, MfMtTransferFunctionGuid, (contentFormat == HdrContentFormat.Hlg) ? 16u : 15u);
                            SafeSetProperty(props.Properties, MfMtYuvMatrixGuid, 4u);           // MFVideoTransferMatrix_BT2020_10 (4)
                            SafeSetProperty(props.Properties, MfMtVideoNominalRangeGuid, 2u);   // MFNominalRange_16_235 / Wide (2) for studio-range BT.2020
                        }
                        else
                        {
                            // Standard SDR source: BT.709 sRGB Gamma 2.2
                            SafeSetProperty(props.Properties, MfMtVideoPrimariesGuid, 2u);      // MFVideoPrimaries_BT709 (2)
                            SafeSetProperty(props.Properties, MfMtTransferFunctionGuid, 5u);    // MFVideoTransFunc_709 (5)
                            SafeSetProperty(props.Properties, MfMtYuvMatrixGuid, 1u);           // MFVideoTransferMatrix_BT709 (1)
                            SafeSetProperty(props.Properties, MfMtVideoNominalRangeGuid, 1u);   // MFNominalRange_0_255 / Normal (1)
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            string toneSummary = $"{displayProfile}|{peakNits:F0}|{sdrWhiteNits:F0}|{mode}|{toneMapOperatorIndex}|{isHdrActive}|{contentFormat}|{isFrameServer8BitFallback}";
            if (toneSummary != _lastLoggedToneMapSummary)
            {
                _lastLoggedToneMapSummary = toneSummary;
                LogHdr($"[HDR Display-Adaptive ToneMapping] Profile: {displayProfile}, Screen Peak: {peakNits:F0} nits, White: {sdrWhiteNits:F0} nits, Mode: '{mode}' (operator index {toneMapOperatorIndex}, HdrActive={isHdrActive}, Format={contentFormat}, 8bitFallback={isFrameServer8BitFallback}) across {item.VideoTracks.Count} video tracks");
            }
        }
        catch (Exception ex)
        {
            LogHdr($"[HDR ToneMapping] Failed to apply tone mapping: {ex.Message}");
        }
    }

    private static void SafeSetProperty(Windows.Media.MediaProperties.MediaPropertySet? properties, Guid guid, object value)
    {
        if (properties == null) return;
        try
        {
            if (properties.TryGetValue(guid, out var currentVal))
            {
                if (currentVal is uint uCur && value is uint uVal && uCur == uVal) return;
                if (Equals(currentVal, value)) return;
            }
            properties[guid] = value;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private static bool SafeTryGetProperty(Windows.Media.MediaProperties.MediaPropertySet? properties, Guid guid, out object? value)
    {
        value = null;
        if (properties == null) return false;
        try
        {
            return properties.TryGetValue(guid, out value);
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        return false;
    }

    private static bool PlaybackSessionIsActiveForPipeline(MediaPlayer player)
    {
        try
        {
            return player.Source != null && AppServices.Playback?.CurrentTrack is { IsVideo: true };
        }
        catch
        {
            return false;
        }
    }

    private readonly BrightnessOverrideHelper _brightnessOverride = new();
    private bool _isAppFullscreen;
    private bool _isVideoPageActive;
    private bool _isSuspended;
    private EventHandler? _playbackStateChangedHandler;

    public void SetFullscreenState(bool isFullscreen)
    {
        _isAppFullscreen = isFullscreen;
        if (!isFullscreen && !_isVideoPageActive)
        {
            _brightnessOverride.Release();
        }

        if (_isTransitionActive || ((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsFullscreenTransitioning ?? false))
        {
            _pendingFullscreenState = isFullscreen;
            Debug.WriteLine($"[HDR Brightness] Fullscreen transition active — deferred brightness override (target: {isFullscreen})");
            return;
        }

        UpdateBrightnessOverride();
    }

    /// <summary>
    /// Signals that a fullscreen morph transition has begun. Defers all brightness overrides
    /// and tone-mapping reconfiguration until <see cref="CompleteFullscreenTransition"/> is called.
    /// </summary>
    public void BeginFullscreenTransition()
    {
        _isTransitionActive = true;
        Debug.WriteLine("[HDR] Fullscreen transition begun — brightness override and tone-mapping deferred");
    }

    /// <summary>
    /// Completes a fullscreen transition batch after the window has settled, committing any
    /// deferred brightness overrides and tone-mapping reconfiguration.
    /// </summary>
    public void CompleteFullscreenTransition(bool isFullscreen)
    {
        _isTransitionActive = false;
        _isAppFullscreen = isFullscreen;
        _pendingFullscreenState = null;
        Debug.WriteLine($"[HDR] Fullscreen transition completed (settled: {isFullscreen}) — committing deferred pipeline state");

        try
        {
            if (_pendingPipelineConfig.HasValue)
            {
                var (player, item) = _pendingPipelineConfig.Value;
                _pendingPipelineConfig = null;
                if (isFullscreen)
                {
                    ConfigurePipeline(player, item);
                }
            }

            if (!isFullscreen && !_isVideoPageActive)
            {
                _brightnessOverride.Release();
            }
            else
            {
                UpdateBrightnessOverride();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.Message);
        }
    }

    public void SetVideoPageActive(bool isActive)
    {
        if (_isVideoPageActive != isActive)
        {
            _isVideoPageActive = isActive;
            Debug.WriteLine($"[HDR Brightness] VideoPageActive changed to {isActive}");
            UpdateBrightnessOverride();
        }
    }

    public void SetSuspended(bool isSuspended)
    {
        if (_isSuspended != isSuspended)
        {
            _isSuspended = isSuspended;
            Debug.WriteLine($"[HDR Brightness] Suspended changed to {isSuspended}");
            UpdateBrightnessOverride();
        }
    }

    private void UpdateBrightnessOverride()
    {
        try
        {
            var dispatcher = App.MainDispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                dispatcher.TryEnqueue(UpdateBrightnessOverride);
                return;
            }

            var shell = App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService;
            bool isActuallyFullscreen = shell?.IsFullscreenPresenter == true;

            // Screen brightness automatically elevates during fullscreen HDR playback or active VideoPage playback
            bool isTargetPresentation = isActuallyFullscreen || _isVideoPageActive;
            if (!isTargetPresentation)
            {
                _brightnessOverride.Release();
                return;
            }

            if (_isTransitionActive || (shell?.IsFullscreenTransitioning ?? false))
            {
                _pendingFullscreenState = _isAppFullscreen;
                Debug.WriteLine("[HDR Brightness] Deferring UpdateBrightnessOverride mid-transition");
                return;
            }

            var settings = AppServices.Settings.Current;
            var currentTrack = AppServices.Playback.CurrentTrack;
            bool isVideo = currentTrack is { IsVideo: true };
            bool isPlaying = AppServices.Playback.IsPlaying;

            // Detect HDR format from inspected content format OR track metadata
            bool isContentHdr = _contentFormat != HdrContentFormat.None ||
                               (currentTrack != null && !string.IsNullOrEmpty(currentTrack.HdrFormat) && !currentTrack.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase));

            bool isPaused = false;
            try
            {
                isPaused = AppServices.PlaybackViewModel.Session.MediaPlayer.PlaybackSession?.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            bool isMediaActive = isPlaying || isPaused;

            var dm = AppServices.DisplayManager;
            // Windows manages HDR desktop brightness/tone-scaling natively via SdrWhiteLevelInNits when IsHdrActive is true;
            // manual WMI/DDC 100% boost targets Stream-Only EDR / non-HDR panels or explicit ForceOn requests.
            bool displayNeedsManualBoost = !dm.IsHdrActive &&
                                           ((dm.IsHdrStreamingCapableOnly && (isContentHdr || settings.HdrMode == HdrMode.ForceOn)) ||
                                            settings.HdrMode == HdrMode.ForceOn);

            bool shouldBoost = settings.AutoBoostHdrBrightness
                               && isTargetPresentation
                               && displayNeedsManualBoost
                               && settings.HdrMode != HdrMode.ForceSdr
                               && isVideo
                               && isMediaActive
                               && !_isSuspended;

            if (shouldBoost)
            {
                var hwnd = _hwnd != IntPtr.Zero ? _hwnd : ((App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.WindowHandle ?? IntPtr.Zero);
                _brightnessOverride.TryOverrideToMax(hwnd);
            }
            else
            {
                _brightnessOverride.Release();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] Brightness override logic failed: {ex.Message}");
        }
    }

    // ── Reset on stop ────────────────────────────────────────────────

    /// <summary>
    /// Reset tracked content format and release the brightness override
    /// when playback stops or is torn down.
    /// </summary>
    public void ResetContentState()
    {
        UnsubscribeMonitoredItem();
        _contentFormat = HdrContentFormat.None;
        _hdrActive = false;
        _sourceMinLuminanceNits = 0.001f;
        _sourceMaxFallNits = 0f;
        _lastDetectedItem = null; // clear cache so next media gets a fresh detection
        _detectionComplete = false;
        _lastConfiguredItem = null;
        _lastConfiguredHdr = null;
        _lastConfiguredToneMapMode = null;
        _lastConfiguredTrackId = null;
        _lastConfiguredTrackPath = null;
        _lastConfiguredFormat = null;
        _lastConfiguredTrackHdrFormat = null;
        _lastConfiguredDisplayProfile = null;
        _lastConfiguredFrameServer8Bit = null;
        _lastConfiguredHdrMode = null;
        _lastConfiguredCanStreamHdr = null;
        _lastConfiguredWantFrameServer = null;
        _lastConfiguredDisplayPeakNits = null;
        _isTransitionActive = false;
        _pendingFullscreenState = null;
        _pendingPipelineConfig = null;

        try
        {
            _brightnessOverride.Release();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] ResetContentState Release error: {ex.Message}");
        }

        if (_lastLoggedPipelineSummary != "RESET")
        {
            _lastLoggedPipelineSummary = "RESET";
            _lastLoggedToneMapSummary = "";
            LogHdr("[HDR] Content state reset");
        }
    }

    /// <summary>
    /// Waits for any pending background brightness restore operations to complete.
    /// </summary>
    public void WaitForPendingBrightnessRestore(TimeSpan timeout)
    {
        _brightnessOverride.WaitForPendingRestore(timeout);
    }
}

/// <summary>Event data for <see cref="HdrPipelineService.HdrStateChanged"/>.</summary>
public sealed class HdrStateChangedEventArgs : EventArgs
{
    public bool IsHdrActive { get; init; }
    public HdrContentFormat ContentFormat { get; init; }
    public DisplayHdrCapability DisplayCapability { get; init; }
    public ToneMappingMode ToneMappingMode { get; init; }
    public int PeakBrightnessNits { get; init; }
    public bool IsDualGpuEnvironment { get; init; }
    public bool IsHdrStreamingCapableOnly { get; init; }
}
