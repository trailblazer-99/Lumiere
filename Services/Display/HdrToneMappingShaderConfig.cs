using System;
using System.IO;
using System.Numerics;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.Graphics.Canvas.Effects;

namespace LumiereMediaPlayer.Services.Display;

internal readonly record struct HdrToneMappingShaderParams(
    float ToneOperator,
    float SourcePeakNits,
    float TargetPeakNits,
    float TargetFullFrameNits,
    float SdrWhiteNits,
    float InputIsLinearFp16,
    float OutputIsHdrScRgb,
    float EdrBoostAmount,
    float IsHlgContent,
    float IsForceSdr,
    float GamutScaleToSrgb,
    float ColorBlindEnabled,
    Vector4 ColorBlindRow0,
    Vector4 ColorBlindRow1,
    Vector4 ColorBlindRow2,
    float SourceMinNits,
    float TargetMinNits,
    float IsContentHdr,
    float ContentMaxFallNits);

/// <summary>
/// Resolves GPU tone-mapping shader parameters, hybrid Native-MPO vs Frame-Server routing,
/// and human-readable pipeline diagnostics across SDR, EDR streaming, Entry HDR, and OLED displays.
/// </summary>
internal static class HdrToneMappingCoordinator
{
    private static readonly byte[]? s_shaderBytes = LoadEmbeddedShaderBytes("HdrToneMapping.cso");

    internal static byte[]? ShaderBytes => s_shaderBytes;

    private static byte[]? LoadEmbeddedShaderBytes(string fileName)
    {
        try
        {
            var asm = typeof(HdrToneMappingCoordinator).Assembly;
            string suffix = $".{fileName}";
            foreach (string resName in asm.GetManifestResourceNames())
            {
                if (resName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    using Stream? stream = asm.GetManifestResourceStream(resName);
                    if (stream == null) return null;
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return null;
    }

    internal static float ToShaderOperatorIndex(ToneMappingMode mode) => mode switch
    {
        ToneMappingMode.DisplayAdaptive => 0f,
        ToneMappingMode.Bt2408 => 1f,
        ToneMappingMode.Aces => 2f,
        ToneMappingMode.Reinhard => 3f,
        ToneMappingMode.Clip => 4f,
        _ => 0f
    };

    /// <summary>
    /// Hybrid MPO vs GPU Shader routing check: returns true when non-glass modes
    /// (Mica / Transparent fullscreen) must still route through Frame-Server so user HDR
    /// and tone-mapping preferences actually take effect on pixels.
    /// </summary>
    internal static bool RequiresToneMappingShaderOutsideGlass(
        AppSettings? settings,
        bool isContentHdr,
        bool isDisplayHdrOrEdrStreaming)
    {
        if (settings == null)
        {
            return false;
        }

        if (settings.ColorBlindMode != ColorBlindMode.Off)
        {
            return true;
        }

        bool hdrWorkActive = isContentHdr || settings.HdrMode == HdrMode.ForceOn;
        if (!hdrWorkActive)
        {
            return false;
        }

        // Custom curves (anything besides DisplayAdaptive) or explicit ForceSdr down-mapping
        // require GPU shader execution because Microsoft's closed MPO pipeline ignores them.
        if (settings.ToneMappingMode != ToneMappingMode.DisplayAdaptive || settings.HdrMode == HdrMode.ForceSdr)
        {
            return true;
        }

        // ForceOn on a pure non-EDR SDR screen needs GPU EDR contrast/tonemap rather than SDR passthrough.
        if (settings.HdrMode == HdrMode.ForceOn && !isDisplayHdrOrEdrStreaming)
        {
            return true;
        }

        return false;
    }

    internal static bool ShouldRunShaderInPresenter(
        AppSettings? settings,
        bool isContentHdr,
        bool inputIsLinearFp16,
        bool isDisplayHdrActive,
        bool canStreamHdr)
    {
        if (settings?.ColorBlindMode != ColorBlindMode.Off)
        {
            return true;
        }

        if (!inputIsLinearFp16 && isContentHdr)
        {
            // Media Foundation has already tone-mapped CopyFrameToVideoSurface into [0..1] BGRA8;
            // only apply ColorBlind Daltonization when needed (never re-run HDR tone curves).
            return false;
        }

        if (inputIsLinearFp16 || isContentHdr)
        {
            return true;
        }

        if (settings?.HdrMode == HdrMode.ForceOn)
        {
            return true;
        }

        return RequiresToneMappingShaderOutsideGlass(settings, isContentHdr, isDisplayHdrActive || canStreamHdr);
    }

    internal static HdrToneMappingShaderParams ResolveShaderParams(
        ToneMappingMode toneMappingMode,
        HdrMode hdrMode,
        HdrContentFormat contentFormat,
        float sourcePeakNits,
        IDisplayManager? displayManager,
        ColorBlindMode colorBlindMode,
        bool inputIsLinearFp16,
        bool swapChainIsHdrScRgb,
        float sourceMinNits = 0.001f,
        float contentMaxFallNits = 0f)
    {
        bool displayHdrActive = displayManager?.IsHdrActive == true;
        bool displayWcgActive = displayManager?.IsWcgActive == true;
        bool canStreamHdr = displayManager?.CanStreamHdr == true;
        float whiteNits = displayManager != null ? Math.Clamp(displayManager.SdrWhiteLevelInNits, 80f, 480f) : 80f;
        float dispPeakNits = displayManager != null ? Math.Clamp(displayManager.MaxLuminanceInNits, 80f, 4000f) : 250f;
        float dispFullNits = displayManager != null ? Math.Clamp(displayManager.MaxFullFrameLuminanceInNits, 80f, dispPeakNits) : dispPeakNits;
        float dispMinNits = displayManager != null ? Math.Clamp(displayManager.MinLuminanceInNits, 0.0001f, 5f) : 0.05f;
        float gamutRatio = displayManager is AdvancedColorDisplayManager acdm ? acdm.GamutAreaRatioToSrgb : 1.0f;

        bool forceSdr = hdrMode == HdrMode.ForceSdr;
        bool isHdrOut = swapChainIsHdrScRgb && displayHdrActive && !forceSdr;
        bool isWcgScRgbOut = swapChainIsHdrScRgb && !displayHdrActive && displayWcgActive && !forceSdr;
        bool outputScRgb = isHdrOut || isWcgScRgbOut;

        float effectiveTargetPeak = forceSdr
            ? MathF.Min(whiteNits * 1.15f, 250f)
            : (isHdrOut
                ? dispPeakNits
                : (isWcgScRgbOut
                    ? whiteNits
                    : (canStreamHdr ? MathF.Max(dispPeakNits, 300f) : MathF.Max(whiteNits, MathF.Min(dispPeakNits, 260f)))));

        float effectiveFullFrame = forceSdr || isWcgScRgbOut
            ? effectiveTargetPeak
            : MathF.Min(effectiveTargetPeak, dispFullNits);

        // Adaptive EDR boost helps "HDR video streaming: Supported / HDR games, apps and more: Not supported"
        // (and ForceOn on SDR screens) keep rich shadow clarity + highlight headroom within the panel ceiling.
        float edrBoost = 0f;
        if (!isHdrOut && !forceSdr && (canStreamHdr || hdrMode == HdrMode.ForceOn))
        {
            float baseBoost = Math.Clamp((effectiveTargetPeak - 200f) / 200f, 0.25f, 1.0f);
            edrBoost = hdrMode == HdrMode.ForceOn ? MathF.Max(baseBoost, 0.45f) : baseBoost;
        }

        float srcPeak = sourcePeakNits >= 100f
            ? Math.Clamp(sourcePeakNits, 200f, 10000f)
            : 1000f;

        float srcMin = float.IsFinite(sourceMinNits) && sourceMinNits >= 0f
            ? Math.Clamp(sourceMinNits, 0.0001f, 5f)
            : 0.001f;

        float srcFall = float.IsFinite(contentMaxFallNits) && contentMaxFallNits >= 10f
            ? Math.Clamp(contentMaxFallNits, 10f, srcPeak)
            : 0f;

        bool cbEnabled = colorBlindMode != ColorBlindMode.Off;
        float[] cb = AccessibilityHelper.GetColorBlindCompensationMatrixValues(colorBlindMode);

        // ColorMatrixEffect encodes rgb_out = rgb_in * M, so shader dot(rgb_in, col) uses column elements (0,4,8), (1,5,9), (2,6,10).
        var cbRow0 = cbEnabled ? new Vector4(cb[0], cb[4], cb[8], 0f) : new Vector4(1f, 0f, 0f, 0f);
        var cbRow1 = cbEnabled ? new Vector4(cb[1], cb[5], cb[9], 0f) : new Vector4(0f, 1f, 0f, 0f);
        var cbRow2 = cbEnabled ? new Vector4(cb[2], cb[6], cb[10], 0f) : new Vector4(0f, 0f, 1f, 0f);

        return new HdrToneMappingShaderParams(
            ToneOperator: ToShaderOperatorIndex(toneMappingMode),
            SourcePeakNits: srcPeak,
            TargetPeakNits: effectiveTargetPeak,
            TargetFullFrameNits: effectiveFullFrame,
            SdrWhiteNits: whiteNits,
            InputIsLinearFp16: inputIsLinearFp16 ? 1f : 0f,
            OutputIsHdrScRgb: outputScRgb ? 1f : 0f,
            EdrBoostAmount: edrBoost,
            IsHlgContent: contentFormat == HdrContentFormat.Hlg ? 1f : 0f,
            IsForceSdr: forceSdr ? 1f : 0f,
            GamutScaleToSrgb: gamutRatio,
            ColorBlindEnabled: cbEnabled ? 1f : 0f,
            ColorBlindRow0: cbRow0,
            ColorBlindRow1: cbRow1,
            ColorBlindRow2: cbRow2,
            SourceMinNits: srcMin,
            TargetMinNits: dispMinNits,
            IsContentHdr: contentFormat != HdrContentFormat.None ? 1f : 0f,
            ContentMaxFallNits: srcFall);
    }

    internal static void ApplyParams(
        PixelShaderEffect effect,
        in HdrToneMappingShaderParams p,
        ref HdrToneMappingShaderParams? lastApplied,
        ref PixelShaderEffect? lastAppliedEffect)
    {
        bool forceWrite = !ReferenceEquals(lastAppliedEffect, effect) || lastApplied is null;
        var prev = lastApplied.GetValueOrDefault();
        var props = effect.Properties;

        if (forceWrite || prev.ToneOperator != p.ToneOperator) props["ToneOperator"] = p.ToneOperator;
        if (forceWrite || prev.SourcePeakNits != p.SourcePeakNits) props["SourcePeakNits"] = p.SourcePeakNits;
        if (forceWrite || prev.TargetPeakNits != p.TargetPeakNits) props["TargetPeakNits"] = p.TargetPeakNits;
        if (forceWrite || prev.TargetFullFrameNits != p.TargetFullFrameNits) props["TargetFullFrameNits"] = p.TargetFullFrameNits;
        if (forceWrite || prev.SdrWhiteNits != p.SdrWhiteNits) props["SdrWhiteNits"] = p.SdrWhiteNits;
        if (forceWrite || prev.InputIsLinearFp16 != p.InputIsLinearFp16) props["InputIsLinearFp16"] = p.InputIsLinearFp16;
        if (forceWrite || prev.OutputIsHdrScRgb != p.OutputIsHdrScRgb) props["OutputIsHdrScRgb"] = p.OutputIsHdrScRgb;
        if (forceWrite || prev.EdrBoostAmount != p.EdrBoostAmount) props["EdrBoostAmount"] = p.EdrBoostAmount;
        if (forceWrite || prev.IsHlgContent != p.IsHlgContent) props["IsHlgContent"] = p.IsHlgContent;
        if (forceWrite || prev.IsForceSdr != p.IsForceSdr) props["IsForceSdr"] = p.IsForceSdr;
        if (forceWrite || prev.GamutScaleToSrgb != p.GamutScaleToSrgb) props["GamutScaleToSrgb"] = p.GamutScaleToSrgb;
        if (forceWrite || prev.ColorBlindEnabled != p.ColorBlindEnabled) props["ColorBlindEnabled"] = p.ColorBlindEnabled;
        if (forceWrite || prev.ColorBlindRow0 != p.ColorBlindRow0) props["ColorBlindRow0"] = p.ColorBlindRow0;
        if (forceWrite || prev.ColorBlindRow1 != p.ColorBlindRow1) props["ColorBlindRow1"] = p.ColorBlindRow1;
        if (forceWrite || prev.ColorBlindRow2 != p.ColorBlindRow2) props["ColorBlindRow2"] = p.ColorBlindRow2;
        if (forceWrite || prev.SourceMinNits != p.SourceMinNits) props["SourceMinNits"] = p.SourceMinNits;
        if (forceWrite || prev.TargetMinNits != p.TargetMinNits) props["TargetMinNits"] = p.TargetMinNits;
        if (forceWrite || prev.IsContentHdr != p.IsContentHdr) props["IsContentHdr"] = p.IsContentHdr;
        if (forceWrite || prev.ContentMaxFallNits != p.ContentMaxFallNits) props["ContentMaxFallNits"] = p.ContentMaxFallNits;

        lastApplied = p;
        lastAppliedEffect = effect;
    }

    internal static string DescribeActiveVideoPipeline(
        AppSettings? settings,
        IDisplayManager? displayManager,
        IHdrPipelineService? hdrPipeline)
    {
        bool glassActive = LumenVideoFrameService.IsLumenEnabledForVideo
                        || LumenVideoFrameService.IsFullscreenAcrylicVideoActive;
        return DescribeVideoPipelineCore(settings, displayManager, hdrPipeline, glassActive);
    }

    internal static string DescribeFullscreenSchemePipeline(
        AppSettings? settings,
        IDisplayManager? displayManager,
        IHdrPipelineService? hdrPipeline,
        FullscreenControlsScheme schemeOverride)
    {
        bool glassActive = schemeOverride != FullscreenControlsScheme.Transparent;
        return DescribeVideoPipelineCore(settings, displayManager, hdrPipeline, glassActive);
    }

    private static string DescribeVideoPipelineCore(
        AppSettings? settings,
        IDisplayManager? displayManager,
        IHdrPipelineService? hdrPipeline,
        bool glassActive)
    {
        if (settings == null || displayManager == null)
        {
            return "Standard Display Pipeline";
        }

        bool isContentHdr = hdrPipeline != null && !string.Equals(hdrPipeline.ContentFormatLabel, "SDR", StringComparison.OrdinalIgnoreCase);
        bool shaderNeeded = glassActive
                         || RequiresToneMappingShaderOutsideGlass(settings, isContentHdr, displayManager.IsHdrActive || displayManager.CanStreamHdr);

        string curve = FormatToneMappingCurveName(settings.ToneMappingMode);

        if (!shaderNeeded)
        {
            string selectedCurveNote = settings.ToneMappingMode != ToneMappingMode.DisplayAdaptive
                ? $" • {curve} when HDR plays"
                : string.Empty;
            if (displayManager.IsHdrActive)
                return $"Native • True HDR ({displayManager.MaxLuminanceInNits:F0} nits){selectedCurveNote}";
            if (displayManager.IsHdrStreamingCapableOnly)
                return $"Native • Windows HDR Video Streaming ({displayManager.MaxLuminanceInNits:F0} nits EDR){selectedCurveNote}";
            if (displayManager.IsWcgActive)
                return $"Native • Wide Color Gamut{selectedCurveNote}";
            return $"Native • SDR ({displayManager.SdrWhiteLevelInNits:F0} nits){selectedCurveNote}";
        }

        bool wcgActive = displayManager.IsWcgActive;
        if (displayManager.IsHdrActive && settings.HdrMode != HdrMode.ForceSdr)
        {
            return $"GPU FP16 Shader ({curve} → scRGB HDR {displayManager.MaxLuminanceInNits:F0} nits)";
        }

        if (wcgActive && settings.HdrMode != HdrMode.ForceSdr)
        {
            return $"GPU FP16 Shader ({curve} → scRGB WCG {displayManager.SdrWhiteLevelInNits:F0} nits)";
        }

        if (settings.HdrMode == HdrMode.ForceSdr)
        {
            return $"GPU 8-bit Shader ({curve} → Forced SDR)";
        }

        if (displayManager.IsHdrStreamingCapableOnly)
        {
            return $"GPU 8-bit SDR Shader ({curve}; use Transparent + Display-Adaptive for Native EDR)";
        }

        return $"GPU 8-bit SDR Shader ({curve} → {displayManager.SdrWhiteLevelInNits:F0} nits sRGB)";
    }

    private static string FormatToneMappingCurveName(ToneMappingMode mode) => mode switch
    {
        ToneMappingMode.Bt2408 => "BT.2408",
        ToneMappingMode.Aces => "ACES Film",
        ToneMappingMode.Reinhard => "Reinhard",
        ToneMappingMode.Clip => "Clip",
        _ => "Display-Adaptive"
    };
}
