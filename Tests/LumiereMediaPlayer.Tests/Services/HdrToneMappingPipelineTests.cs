using System;
using System.IO;
using System.Numerics;
using System.Text;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Foundation;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public sealed class HdrToneMappingPipelineTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "Lumiere_HdrShaderTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch { }
    }

    [TestMethod]
    public void DisplayDetection_HdrStreamingOnlyLaptop_DetectsEdrStreamingAndLuminance()
    {
        // Mirrors Windows Settings: "HDR video streaming: Supported" + "HDR games, apps and more: Not supported"
        var videoSettings = new WindowsVideoHdrStreamingSettings(
            EnableHdrForPlayback: true,
            EdrMaxLuminance: 300f,
            VideoQualityOnBattery: true);

        var profile = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            isHdrKind: false,
            isWcgKind: false,
            availableHdrKind: false,
            availableWcgKind: false,
            supportsHdr10Meta: false,
            aciMaxLuminance: 250f,
            aciFullFrameLuminance: 250f,
            aciMinLuminance: 0.2f,
            aciSdrWhiteLevel: 80f,
            aciRed: new Point(0.640, 0.330),
            aciGreen: new Point(0.300, 0.600),
            aciBlue: new Point(0.150, 0.060),
            videoSettings: videoSettings);

        Assert.IsFalse(profile.IsHdrActive);
        Assert.IsTrue(profile.CanStreamHdr);
        Assert.IsTrue(profile.EnableHdrForPlayback);
        Assert.AreEqual(300f, profile.EdrMaxLuminanceInNits);
        Assert.IsTrue(profile.MaxLuminanceInNits >= 300f);
        Assert.AreEqual(DisplayProfileKind.StandardSdr, profile.ActiveProfile);
    }

    [TestMethod]
    public void DisplayDetection_AllMonitorClasses_ResolvedAccurately()
    {
        // 1. Standard SDR monitor
        var sdr = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            false, false, false, false, false,
            240f, 240f, 0.2f, 80f,
            new Point(0.640, 0.330), new Point(0.300, 0.600), new Point(0.150, 0.060));
        Assert.AreEqual(DisplayProfileKind.StandardSdr, sdr.ActiveProfile);
        Assert.IsFalse(sdr.CanStreamHdr);

        // 2. Wide Color Gamut DCI-P3 SDR monitor inferred from primaries
        var p3Sdr = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            false, false, false, false, false,
            300f, 300f, 0.1f, 80f,
            new Point(0.680, 0.320), new Point(0.265, 0.690), new Point(0.150, 0.060));
        Assert.AreEqual(DisplayProfileKind.WideColorGamutSdr, p3Sdr.ActiveProfile);
        Assert.IsTrue(p3Sdr.SupportsWcg);
        Assert.IsTrue(p3Sdr.GamutAreaRatioToSrgb >= 1.25f);

        // 3. Entry HDR DisplayHDR 400
        var hdr400 = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            true, false, true, true, true,
            450f, 380f, 0.05f, 160f,
            new Point(0.680, 0.320), new Point(0.265, 0.690), new Point(0.150, 0.060));
        Assert.AreEqual(DisplayProfileKind.EntryHdr, hdr400.ActiveProfile);
        Assert.IsTrue(hdr400.IsHdrActive);

        // 4. True HDR OLED (1000 peak / 260 sustained full-frame preserved independently)
        var oled = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            true, false, true, true, true,
            1000f, 260f, 0.0005f, 200f,
            new Point(0.680, 0.320), new Point(0.265, 0.690), new Point(0.150, 0.060));
        Assert.AreEqual(DisplayProfileKind.TrueHdrOledOrMiniLed, oled.ActiveProfile);
        Assert.AreEqual(1000f, oled.MaxLuminanceInNits);
        Assert.AreEqual(260f, oled.MaxFullFrameLuminanceInNits);
    }

    [TestMethod]
    public void HdrPipelineService_MfColorGuids_MatchWindowsSdkMfApi()
    {
        Assert.AreEqual(new Guid("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), HdrPipelineService.MfMtVideoPrimariesGuid);
        Assert.AreEqual(new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93"), HdrPipelineService.MfMtTransferFunctionGuid);
        Assert.AreEqual(new Guid("3e23d450-2c75-4d25-a00e-b91670d12327"), HdrPipelineService.MfMtYuvMatrixGuid);
        Assert.AreEqual(new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11"), HdrPipelineService.MfMtVideoNominalRangeGuid);
    }

    [TestMethod]
    public void ContainerMetadata_ExtractsMaxCllAndMasteringLuminance_MkvAndMp4()
    {
        // MKV EBML test with Transfer=16 (PQ), MaxCLL=4000 (0x0FA0), Mastering LuminanceMax=4000f
        string mkvPath = Path.Combine(_tempDir, "mastering_4000.mkv");
        byte[] cllVal = [0x0F, 0xA0];
        byte[] maxLumBytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteSingleBigEndian(maxLumBytes, 4000f);

        using (var fs = File.Create(mkvPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x84, 0x42, 0x86, 0x81, 0x01 });
            byte[] colourPayload =
            [
                0x55, 0xBA, 0x81, 0x10,
                0x55, 0xBC, 0x82, cllVal[0], cllVal[1],
                0x55, 0xD0, 0x87,
                0x55, 0xD9, 0x84, maxLumBytes[0], maxLumBytes[1], maxLumBytes[2], maxLumBytes[3]
            ];
            int videoSize = 3 + colourPayload.Length;
            int trackSize = 3 + 3 + 2 + videoSize;
            int tracksPayloadLen = 2 + trackSize;
            int segSize = 4 + 1 + tracksPayloadLen;

            // Segment (0x18538067) -> Tracks (0x1654AE6B) -> TrackEntry
            bw.Write(new byte[] { 0x18, 0x53, 0x80, 0x67 });
            bw.Write((byte)(0x80 | segSize));
            bw.Write(new byte[] { 0x16, 0x54, 0xAE, 0x6B });
            bw.Write((byte)(0x80 | tracksPayloadLen));
            bw.Write((byte)0xAE); bw.Write((byte)(0x80 | trackSize));
            bw.Write(new byte[] { 0xD7, 0x81, 0x01, 0x83, 0x81, 0x01 });
            bw.Write((byte)0xE0); bw.Write((byte)(0x80 | videoSize));
            bw.Write((byte)0x55); bw.Write((byte)0xB0); bw.Write((byte)(0x80 | colourPayload.Length));
            bw.Write(colourPayload);
        }

        var mkvTracks = MediaTrackFormatHelper.GetContainerTracks(mkvPath);
        Assert.AreEqual(1, mkvTracks.Count);
        Assert.AreEqual("HDR10", mkvTracks[0].HdrFormat);
        Assert.AreEqual(4000f, mkvTracks[0].MaxCllNits);
        Assert.AreEqual(4000f, mkvTracks[0].MasteringMaxLuminanceNits);

        // MP4 test with 'colr', 'clli', 'mdcv' boxes
        string mp4Path = Path.Combine(_tempDir, "mastering_1000.mp4");
        byte[] mp4 = new byte[128];
        mp4[16] = (byte)'c'; mp4[17] = (byte)'o'; mp4[18] = (byte)'l'; mp4[19] = (byte)'r';
        mp4[20] = (byte)'n'; mp4[21] = (byte)'c'; mp4[22] = (byte)'l'; mp4[23] = (byte)'x';
        mp4[25] = 9; mp4[27] = 16; mp4[29] = 9;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(32, 4), 12u);
        mp4[36] = (byte)'c'; mp4[37] = (byte)'l'; mp4[38] = (byte)'l'; mp4[39] = (byte)'i';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(mp4.AsSpan(40, 2), 1200);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(mp4.AsSpan(42, 2), 450);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(48, 4), 32u);
        mp4[52] = (byte)'m'; mp4[53] = (byte)'d'; mp4[54] = (byte)'c'; mp4[55] = (byte)'v';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(72, 4), 1000u * 10000u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mp4.AsSpan(76, 4), 500u);

        File.WriteAllBytes(mp4Path, mp4);
        var mp4Tracks = MediaTrackFormatHelper.GetContainerTracks(mp4Path);
        Assert.AreEqual(1, mp4Tracks.Count);
        Assert.AreEqual("HDR10", mp4Tracks[0].HdrFormat);
        Assert.AreEqual(1200f, mp4Tracks[0].MaxCllNits);
        Assert.AreEqual(450f, mp4Tracks[0].MaxFallNits);
        Assert.AreEqual(1000f, mp4Tracks[0].MasteringMaxLuminanceNits);
    }

    [TestMethod]
    public void HybridRouting_EngagesShaderForCustomToneCurvesAndForceSdr_KeepsNativeMpoForAutoDisplayAdaptive()
    {
        var baseSettings = new AppSettings
        {
            HdrMode = HdrMode.Auto,
            ToneMappingMode = ToneMappingMode.DisplayAdaptive,
            ColorBlindMode = ColorBlindMode.Off
        };

        Assert.IsFalse(HdrToneMappingCoordinator.RequiresToneMappingShaderOutsideGlass(
            baseSettings, isContentHdr: true, isDisplayHdrOrEdrStreaming: true));

        foreach (ToneMappingMode curve in new[] { ToneMappingMode.Bt2408, ToneMappingMode.Aces, ToneMappingMode.Reinhard, ToneMappingMode.Clip })
        {
            baseSettings.ToneMappingMode = curve;
            Assert.IsTrue(HdrToneMappingCoordinator.RequiresToneMappingShaderOutsideGlass(
                baseSettings, isContentHdr: true, isDisplayHdrOrEdrStreaming: true),
                $"Mode {curve} must route via GPU shader outside glass.");
        }

        baseSettings.ToneMappingMode = ToneMappingMode.DisplayAdaptive;
        baseSettings.HdrMode = HdrMode.ForceSdr;
        Assert.IsTrue(HdrToneMappingCoordinator.RequiresToneMappingShaderOutsideGlass(
            baseSettings, isContentHdr: true, isDisplayHdrOrEdrStreaming: true));

        baseSettings.HdrMode = HdrMode.ForceOn;
        Assert.IsTrue(HdrToneMappingCoordinator.RequiresToneMappingShaderOutsideGlass(
            baseSettings, isContentHdr: true, isDisplayHdrOrEdrStreaming: false));
    }

    [TestMethod]
    public void ShaderParams_AllOperatorsForceSdrEdrAndColorBlind_ResolvedAccurately()
    {
        var edrLaptop = new Moq.Mock<IDisplayManager>();
        edrLaptop.Setup(m => m.IsHdrActive).Returns(false);
        edrLaptop.Setup(m => m.CanStreamHdr).Returns(true);
        edrLaptop.Setup(m => m.MaxLuminanceInNits).Returns(300f);
        edrLaptop.Setup(m => m.MaxFullFrameLuminanceInNits).Returns(300f);
        edrLaptop.Setup(m => m.SdrWhiteLevelInNits).Returns(80f);

        var edrParams = HdrToneMappingCoordinator.ResolveShaderParams(
            ToneMappingMode.Bt2408,
            HdrMode.Auto,
            HdrContentFormat.Hdr10,
            sourcePeakNits: 4000f,
            displayManager: edrLaptop.Object,
            colorBlindMode: ColorBlindMode.Protanopia,
            inputIsLinearFp16: true,
            swapChainIsHdrScRgb: false);

        Assert.AreEqual(1f, edrParams.ToneOperator);
        Assert.AreEqual(4000f, edrParams.SourcePeakNits);
        Assert.AreEqual(300f, edrParams.TargetPeakNits);
        Assert.AreEqual(0f, edrParams.OutputIsHdrScRgb);
        Assert.IsTrue(edrParams.EdrBoostAmount >= 0.45f);
        Assert.AreEqual(1f, edrParams.ColorBlindEnabled);
        Assert.AreEqual(new Vector4(1.00f, 0.00f, 0.00f, 0f), edrParams.ColorBlindRow0);
        Assert.AreEqual(new Vector4(0.25f, 0.75f, 0.00f, 0f), edrParams.ColorBlindRow1);
        Assert.AreEqual(new Vector4(0.45f, -0.35f, 0.90f, 0f), edrParams.ColorBlindRow2);

        // True HDR OLED with ForceSdr must override output down to SDR
        var oled = new Moq.Mock<IDisplayManager>();
        oled.Setup(m => m.IsHdrActive).Returns(true);
        oled.Setup(m => m.CanStreamHdr).Returns(true);
        oled.Setup(m => m.MaxLuminanceInNits).Returns(1000f);
        oled.Setup(m => m.MaxFullFrameLuminanceInNits).Returns(260f);
        oled.Setup(m => m.SdrWhiteLevelInNits).Returns(200f);

        var forceSdrParams = HdrToneMappingCoordinator.ResolveShaderParams(
            ToneMappingMode.Aces,
            HdrMode.ForceSdr,
            HdrContentFormat.Hlg,
            sourcePeakNits: 1000f,
            displayManager: oled.Object,
            colorBlindMode: ColorBlindMode.Off,
            inputIsLinearFp16: true,
            swapChainIsHdrScRgb: true);

        Assert.AreEqual(2f, forceSdrParams.ToneOperator);
        Assert.AreEqual(1f, forceSdrParams.IsForceSdr);
        Assert.AreEqual(0f, forceSdrParams.OutputIsHdrScRgb);
        Assert.AreEqual(1f, forceSdrParams.IsHlgContent);
        Assert.IsTrue(forceSdrParams.TargetPeakNits <= 250f);
    }

    [TestMethod]
    public void ResolutionOptimization_ScalesForDisplayMonitorWidthAndTrimsWindowedCapture()
    {
        var activeIgpu = new ActiveDxgiAdapterInfo("Intel Iris Xe", 0x8086, 128, IsSoftwareAdapter: false, IsLowVramOrIntegrated: true);
        var hybridEnv = new GpuEnvironmentInfo
        {
            AvailableGpus =
            [
                new GpuDeviceInfo { Name = "Intel Iris Xe", Type = GpuType.Integrated, DedicatedMemoryMB = 128 }
            ]
        };

        var qhdProfile = LumenVideoFrameService.ResolveGpuProfile(
            hybridEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 3840, activeAdapter: activeIgpu, displayPixelWidth: 2560);
        Assert.AreEqual(2560, qhdProfile.MaxCaptureWidth);

        var uhdProfile = LumenVideoFrameService.ResolveGpuProfile(
            hybridEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 3840, activeAdapter: activeIgpu, displayPixelWidth: 3840);
        Assert.AreEqual(3840, uhdProfile.MaxCaptureWidth);

        int fsW = LumenVideoFrameService.ComputeOptimalCaptureWidth(3840, 2160, 3840, 3840, isFullscreen: true, out int fsH);
        Assert.AreEqual(3840, fsW);
        Assert.AreEqual(2160, fsH);

        int winW = LumenVideoFrameService.ComputeOptimalCaptureWidth(3840, 2160, 3840, 960, isFullscreen: false, out int winH);
        Assert.AreEqual(1280, winW);
        Assert.AreEqual(720, winH);
    }

    [TestMethod]
    public void EmbeddedShader_HdrToneMappingCso_ContainsValidDxbcAndAllUniforms()
    {
        byte[]? bytecode = HdrToneMappingCoordinator.ShaderBytes;
        Assert.IsNotNull(bytecode, "Embedded HdrToneMapping.cso resource must exist.");
        Assert.IsTrue(bytecode!.Length > 512);
        Assert.AreEqual("DXBC", Encoding.ASCII.GetString(bytecode, 0, 4));

        string ascii = Encoding.ASCII.GetString(bytecode);
        Assert.IsTrue(ascii.Contains("RDEF") && ascii.Contains("SHDR"), "Compiled CSO must contain RDEF reflection and SM4 SHDR bytecode.");
        foreach (string uniform in new[]
        {
            "ToneOperator", "SourcePeakNits", "TargetPeakNits", "TargetFullFrameNits",
            "SdrWhiteNits", "InputIsLinearFp16", "OutputIsHdrScRgb", "EdrBoostAmount",
            "IsHlgContent", "IsForceSdr", "GamutScaleToSrgb", "ColorBlindEnabled",
            "ColorBlindRow0", "ColorBlindRow1", "ColorBlindRow2",
            "SourceMinNits", "TargetMinNits", "IsContentHdr", "ContentMaxFallNits"
        })
        {
            Assert.IsTrue(ascii.Contains(uniform), $"Compiled shader CSO missing expected uniform '{uniform}'.");
        }
    }

    [TestMethod]
    public void DisplayDetection_HdrStreamingOnly_RespectsBatteryPolicy()
    {
        var batterySaverVideoSettings = new WindowsVideoHdrStreamingSettings(
            EnableHdrForPlayback: true,
            EdrMaxLuminance: 400f,
            VideoQualityOnBattery: false);

        var onBatteryProfile = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            isHdrKind: false,
            isWcgKind: false,
            availableHdrKind: false,
            availableWcgKind: false,
            supportsHdr10Meta: false,
            aciMaxLuminance: 250f,
            aciFullFrameLuminance: 250f,
            aciMinLuminance: 0.2f,
            aciSdrWhiteLevel: 80f,
            aciRed: new Point(0.640, 0.330),
            aciGreen: new Point(0.300, 0.600),
            aciBlue: new Point(0.150, 0.060),
            videoSettings: batterySaverVideoSettings,
            isOnBattery: true);

        Assert.IsFalse(onBatteryProfile.CanStreamHdr, "Windows disables EDR video streaming on battery when VideoQualityOnBattery=false.");

        var onAcProfile = AdvancedColorDisplayManager.ResolveDisplayColorProfile(
            isHdrKind: false,
            isWcgKind: false,
            availableHdrKind: false,
            availableWcgKind: false,
            supportsHdr10Meta: false,
            aciMaxLuminance: 250f,
            aciFullFrameLuminance: 250f,
            aciMinLuminance: 0.2f,
            aciSdrWhiteLevel: 80f,
            aciRed: new Point(0.640, 0.330),
            aciGreen: new Point(0.300, 0.600),
            aciBlue: new Point(0.150, 0.060),
            videoSettings: batterySaverVideoSettings,
            isOnBattery: false);

        Assert.IsTrue(onAcProfile.CanStreamHdr);
        Assert.AreEqual(400f, onAcProfile.MaxLuminanceInNits);
    }

    [TestMethod]
    public void HdrPipelineService_EvaluateDisplayCapability_HdrOffInWindows_DoesNotClaimHdr10()
    {
        var mockDm = new Moq.Mock<IDisplayManager>();
        mockDm.Setup(m => m.IsHdrActive).Returns(false);
        mockDm.Setup(m => m.CanStreamHdr).Returns(false);
        mockDm.Setup(m => m.SupportsHdr10).Returns(true);
        mockDm.Setup(m => m.SupportsWcg).Returns(false);
        mockDm.Setup(m => m.MaxLuminanceInNits).Returns(600f);

        Assert.AreEqual(DisplayHdrCapability.Sdr, HdrPipelineService.EvaluateDisplayCapability(mockDm.Object));

        mockDm.Setup(m => m.SupportsWcg).Returns(true);
        Assert.AreEqual(DisplayHdrCapability.Wcg, HdrPipelineService.EvaluateDisplayCapability(mockDm.Object));
    }

    [TestMethod]
    public void ShouldRunShaderInPresenter_PreventsDoubleTonemappingOnBgra8Fallback()
    {
        var settings = new AppSettings
        {
            HdrMode = HdrMode.Auto,
            ToneMappingMode = ToneMappingMode.Bt2408,
            ColorBlindMode = ColorBlindMode.Off
        };

        Assert.IsFalse(HdrToneMappingCoordinator.ShouldRunShaderInPresenter(
            settings,
            isContentHdr: true,
            inputIsLinearFp16: false,
            isDisplayHdrActive: false,
            canStreamHdr: true));

        settings.ColorBlindMode = ColorBlindMode.Deuteranopia;
        Assert.IsTrue(HdrToneMappingCoordinator.ShouldRunShaderInPresenter(
            settings,
            isContentHdr: true,
            inputIsLinearFp16: false,
            isDisplayHdrActive: false,
            canStreamHdr: true));
    }

    [TestMethod]
    public void ShaderParams_WcgSdrAndMetadataPlumbing_ResolvedAccurately()
    {
        var wcgDm = new Moq.Mock<IDisplayManager>();
        wcgDm.Setup(m => m.IsHdrActive).Returns(false);
        wcgDm.Setup(m => m.CanStreamHdr).Returns(false);
        wcgDm.Setup(m => m.IsWcgActive).Returns(true);
        wcgDm.Setup(m => m.MaxLuminanceInNits).Returns(350f);
        wcgDm.Setup(m => m.MaxFullFrameLuminanceInNits).Returns(350f);
        wcgDm.Setup(m => m.MinLuminanceInNits).Returns(0.08f);
        wcgDm.Setup(m => m.SdrWhiteLevelInNits).Returns(120f);

        var p = HdrToneMappingCoordinator.ResolveShaderParams(
            ToneMappingMode.DisplayAdaptive,
            HdrMode.Auto,
            HdrContentFormat.Hdr10,
            sourcePeakNits: 4000f,
            displayManager: wcgDm.Object,
            colorBlindMode: ColorBlindMode.Off,
            inputIsLinearFp16: true,
            swapChainIsHdrScRgb: true,
            sourceMinNits: 0.0005f,
            contentMaxFallNits: 320f);

        Assert.AreEqual(1f, p.OutputIsHdrScRgb);
        Assert.AreEqual(120f, p.TargetPeakNits);
        Assert.AreEqual(0.0005f, p.SourceMinNits, 1e-6f);
        Assert.AreEqual(0.08f, p.TargetMinNits, 1e-5f);
        Assert.AreEqual(1f, p.IsContentHdr);
        Assert.AreEqual(320f, p.ContentMaxFallNits);

        wcgDm.Setup(m => m.IsHdrStreamingCapableOnly).Returns(true);
        wcgDm.Setup(m => m.CanStreamHdr).Returns(true);
        wcgDm.Setup(m => m.IsWcgActive).Returns(false);
        var streamOnlySettings = new AppSettings { HdrMode = HdrMode.Auto, ToneMappingMode = ToneMappingMode.Aces };
        var mockHdr = new Moq.Mock<IHdrPipelineService>();
        mockHdr.Setup(h => h.ContentFormatLabel).Returns("HDR10");
        string desc = HdrToneMappingCoordinator.DescribeActiveVideoPipeline(streamOnlySettings, wcgDm.Object, mockHdr.Object);
        Assert.IsTrue(desc.Contains("8-bit", StringComparison.OrdinalIgnoreCase), $"Expected honest 8-bit SDR indicator, got: {desc}");
    }

    [TestMethod]
    public void HardwareDetection_ClassifiesIgpuVsDiscreteAndCrossAdapterAffinity()
    {
        Assert.IsTrue(HardwareDetectionService.ClassifyIsIntegratedOrLowVram("Intel(R) Arc(TM) Graphics", 0x8086, 128, isSoftware: false));
        Assert.IsFalse(HardwareDetectionService.ClassifyIsIntegratedOrLowVram("Intel(R) Arc(TM) A770 Graphics", 0x8086, 16384, isSoftware: false));
        Assert.IsTrue(HardwareDetectionService.ClassifyIsIntegratedOrLowVram("AMD Radeon(TM) Graphics", 0x1002, 2048, isSoftware: false));
        Assert.IsTrue(HardwareDetectionService.ClassifyIsIntegratedOrLowVram("AMD Radeon 780M Graphics", 0x1002, 4096, isSoftware: false));
        Assert.IsFalse(HardwareDetectionService.ClassifyIsIntegratedOrLowVram("NVIDIA GeForce RTX 4070 Laptop GPU", 0x10DE, 8192, isSoftware: false));

        var dGpu = new ActiveDxgiAdapterInfo("NVIDIA GeForce RTX 4070 Laptop GPU", 0x10DE, 8192, IsSoftwareAdapter: false, IsLowVramOrIntegrated: false, AdapterLuid: 0x1111UL);
        var env = new GpuEnvironmentInfo
        {
            AvailableGpus =
            [
                new GpuDeviceInfo { Name = "AMD Radeon(TM) Graphics", Type = GpuType.Integrated, DedicatedMemoryMB = 512 },
                new GpuDeviceInfo { Name = "NVIDIA GeForce RTX 4070 Laptop GPU", Type = GpuType.Discrete, DedicatedMemoryMB = 8192 }
            ]
        };

        var cross = LumenVideoFrameService.ResolveGpuProfile(env, GpuPreference.HighPerformance, false, 3840, dGpu, 3840, displayAdapterLuid: 0x2222UL);
        Assert.IsTrue(cross.IsCrossAdapterCopy);
        Assert.AreEqual(3840, cross.MaxCaptureWidth);
    }

    [TestMethod]
    public void ContainerMetadata_Mp4BoxWalk_LocatesTrailingMoovPastLargeMdat()
    {
        string mp4Path = Path.Combine(_tempDir, "large_trailing_moov.mp4");
        using (var fs = File.Create(mp4Path))
        {
            // ftyp (20 bytes)
            byte[] ftyp = new byte[20];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(ftyp.AsSpan(0, 4), 20u);
            ftyp[4] = (byte)'f'; ftyp[5] = (byte)'t'; ftyp[6] = (byte)'y'; ftyp[7] = (byte)'p';
            ftyp[8] = (byte)'i'; ftyp[9] = (byte)'s'; ftyp[10] = (byte)'o'; ftyp[11] = (byte)'m';
            fs.Write(ftyp);

            // mdat > 9 MB (pushes moov well past 4 MB head/tail slices if moov has large padding)
            const uint mdatSize = 9 * 1024 * 1024;
            byte[] mdatHdr = new byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mdatHdr.AsSpan(0, 4), mdatSize);
            mdatHdr[4] = (byte)'m'; mdatHdr[5] = (byte)'d'; mdatHdr[6] = (byte)'a'; mdatHdr[7] = (byte)'t';
            fs.Write(mdatHdr);
            fs.SetLength(fs.Position + (mdatSize - 8) + 128);
            fs.Seek(20L + mdatSize, SeekOrigin.Begin);

            // moov (128 bytes) containing 'colr', 'clli', 'mdcv'
            byte[] moov = new byte[128];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(0, 4), 128u);
            moov[4] = (byte)'m'; moov[5] = (byte)'o'; moov[6] = (byte)'o'; moov[7] = (byte)'v';
            moov[16] = (byte)'c'; moov[17] = (byte)'o'; moov[18] = (byte)'l'; moov[19] = (byte)'r';
            moov[20] = (byte)'n'; moov[21] = (byte)'c'; moov[22] = (byte)'l'; moov[23] = (byte)'x';
            moov[25] = 9; moov[27] = 16; moov[29] = 9;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(32, 4), 12u);
            moov[36] = (byte)'c'; moov[37] = (byte)'l'; moov[38] = (byte)'l'; moov[39] = (byte)'i';
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(moov.AsSpan(40, 2), 4000);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(moov.AsSpan(42, 2), 620);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(48, 4), 32u);
            moov[52] = (byte)'m'; moov[53] = (byte)'d'; moov[54] = (byte)'c'; moov[55] = (byte)'v';
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(72, 4), 4000u * 10000u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(76, 4), 50u); // 0.005 nits
            fs.Write(moov);
        }

        var tracks = MediaTrackFormatHelper.GetContainerTracks(mp4Path);
        Assert.AreEqual(1, tracks.Count);
        Assert.AreEqual("HDR10", tracks[0].HdrFormat);
        Assert.AreEqual(4000f, tracks[0].MaxCllNits);
        Assert.AreEqual(620f, tracks[0].MaxFallNits);
        Assert.AreEqual(4000f, tracks[0].MasteringMaxLuminanceNits);
        Assert.AreEqual(0.005f, tracks[0].MasteringMinLuminanceNits, 1e-5f);
    }

    [TestMethod]
    public void FrameServerAndSettings_WiringInvariants_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string presenterCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string settingsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml"));
        string hdrVmCs = File.ReadAllText(Path.Combine(dir.FullName, "ViewModels", "Settings", "VideoHdrSettingsViewModel.cs"));

        Assert.IsTrue(presenterCs.Contains("HdrToneMappingCoordinator.ResolveShaderParams") &&
                      presenterCs.Contains("ShouldSwapChainUseHdrScRgb") &&
                      presenterCs.Contains("CanvasImageInterpolation.HighQualityCubic"),
            "FrameServerPresenterController must invoke HdrToneMapping.cso, decouple output scRGB vs capture FP16, and use cubic scaling.");

        Assert.IsTrue(frameServiceCs.Contains("_videoFrostedToneMapEffect") &&
                      frameServiceCs.Contains("ComputeOptimalCaptureWidth") &&
                      frameServiceCs.Contains("RequiresToneMappingShaderOutsideGlass"),
            "LumenVideoFrameService must apply shader tone-mapping to frosted glass and optimize capture dimensions.");

        Assert.IsTrue(settingsXaml.Contains("ActiveVideoPipelineSummary") &&
                      hdrVmCs.Contains("DescribeActiveVideoPipeline"),
            "Settings UI must display live active video pipeline diagnostics.");
    }

    [TestMethod]
    public void HdrPipelineService_IsConfirmed8BitSdrAvcEncoding_BlocksFalseHdrTaggingOnTranscodedAvc()
    {
        // Standard 8-bit H.264 / AVC outputs from live fallback transcoding (BT.709 or unspecified VUI)
        Assert.IsTrue(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 100, transferFunction: 5, videoPrimaries: 2));
        Assert.IsTrue(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 66, transferFunction: null, videoPrimaries: null));
        Assert.IsTrue(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("{34363248-0000-0010-8000-00AA00389B71}", mpeg2Profile: 77, transferFunction: 1, videoPrimaries: 1));
        Assert.IsTrue(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("AVC1", mpeg2Profile: null, transferFunction: null, videoPrimaries: null));

        // 10-bit AVC High 10, PQ/HLG transfer, BT.2020 primaries, or non-AVC codecs (HEVC/DV) must NOT suppress HDR detection
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 110, transferFunction: null, videoPrimaries: null));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 100, transferFunction: 15, videoPrimaries: 2));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 100, transferFunction: 16, videoPrimaries: 2));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("H264", mpeg2Profile: 100, transferFunction: 5, videoPrimaries: 9));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("HEVC", mpeg2Profile: 2, transferFunction: 15, videoPrimaries: 9));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding("DOLBY_VISION", mpeg2Profile: null, transferFunction: null, videoPrimaries: null));
        Assert.IsFalse(HdrPipelineService.IsConfirmed8BitSdrAvcEncoding(null, mpeg2Profile: null, transferFunction: null, videoPrimaries: null));
    }

    [TestMethod]
    public void DescribeFullscreenSchemePipeline_ReportsNativeForTransparentAndGpuShaderForOverrides()
    {
        var dm = new Moq.Mock<IDisplayManager>();
        dm.Setup(m => m.IsHdrActive).Returns(false);
        dm.Setup(m => m.IsHdrStreamingCapableOnly).Returns(true);
        dm.Setup(m => m.CanStreamHdr).Returns(true);
        dm.Setup(m => m.IsWcgActive).Returns(false);
        dm.Setup(m => m.MaxLuminanceInNits).Returns(300f);
        dm.Setup(m => m.SdrWhiteLevelInNits).Returns(80f);

        var hdrContent = new Moq.Mock<IHdrPipelineService>();
        hdrContent.Setup(h => h.ContentFormatLabel).Returns("HDR10");

        var settings = new AppSettings
        {
            HdrMode = HdrMode.Auto,
            ToneMappingMode = ToneMappingMode.DisplayAdaptive,
            ColorBlindMode = ColorBlindMode.Off
        };

        string transparentDesc = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            settings, dm.Object, hdrContent.Object, FullscreenControlsScheme.Transparent);
        Assert.IsTrue(transparentDesc.StartsWith("Native •", StringComparison.Ordinal), $"Expected Native prefix, got: {transparentDesc}");
        Assert.IsFalse(transparentDesc.Contains("MPO", StringComparison.OrdinalIgnoreCase), $"Unexpected MPO label: {transparentDesc}");

        string acrylicDesc = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            settings, dm.Object, hdrContent.Object, FullscreenControlsScheme.Acrylic);
        Assert.IsTrue(acrylicDesc.StartsWith("GPU ", StringComparison.Ordinal), $"Expected GPU shader for Acrylic, got: {acrylicDesc}");
        Assert.IsTrue(acrylicDesc.Contains("Native EDR", StringComparison.Ordinal), $"Expected Native EDR hint, got: {acrylicDesc}");
        Assert.IsFalse(acrylicDesc.Contains("Acrylic blur", StringComparison.OrdinalIgnoreCase), $"Unexpected fallback suffix: {acrylicDesc}");

        string lumenDesc = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            settings, dm.Object, hdrContent.Object, FullscreenControlsScheme.Lumen);
        Assert.IsTrue(lumenDesc.StartsWith("GPU ", StringComparison.Ordinal), $"Expected GPU shader for Lumen, got: {lumenDesc}");

        settings.ColorBlindMode = ColorBlindMode.Protanopia;
        string cbDesc = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            settings, dm.Object, hdrContent.Object, FullscreenControlsScheme.Transparent);
        Assert.IsTrue(cbDesc.StartsWith("GPU ", StringComparison.Ordinal), $"Expected GPU shader for ColorBlindMode, got: {cbDesc}");

        settings.ColorBlindMode = ColorBlindMode.Off;
        settings.HdrMode = HdrMode.ForceSdr;
        string forceSdrDesc = HdrToneMappingCoordinator.DescribeFullscreenSchemePipeline(
            settings, dm.Object, hdrContent.Object, FullscreenControlsScheme.Transparent);
        Assert.IsTrue(forceSdrDesc.Contains("Forced SDR", StringComparison.Ordinal), $"Expected Forced SDR label, got: {forceSdrDesc}");
    }

    [TestMethod]
    public void ShouldCaptureHdrFloat_RequiresActiveHdrScRgbSwapChain()
    {
        // StandardSdr / ForceSdr (non-scRGB swapchain) must capture BGRA8 so MF handles DolbyVision/HDR->sRGB accurately
        Assert.IsFalse(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: false, frameServerNeeded: true, swapChainUsesHdrScRgb: false, isHdrRelevant: true, fp16Supported: true));
        // Active HDR/WCG scRGB swapchain keeps FP16 capture when supported and not rejected
        Assert.IsTrue(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: false, frameServerNeeded: true, swapChainUsesHdrScRgb: true, isHdrRelevant: true, fp16Supported: true));
        Assert.IsFalse(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: true, frameServerNeeded: true, swapChainUsesHdrScRgb: true, isHdrRelevant: true, fp16Supported: true));
        Assert.IsFalse(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: false, frameServerNeeded: false, swapChainUsesHdrScRgb: true, isHdrRelevant: true, fp16Supported: true));
        Assert.IsFalse(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: false, frameServerNeeded: true, swapChainUsesHdrScRgb: true, isHdrRelevant: false, fp16Supported: true));
        Assert.IsFalse(LumenVideoFrameService.ShouldCaptureHdrFloat(
            fp16RejectedForTrack: false, frameServerNeeded: true, swapChainUsesHdrScRgb: true, isHdrRelevant: true, fp16Supported: false));
    }
}
