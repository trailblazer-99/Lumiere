#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_SIMPLE
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

cbuffer HdrToneMapParams : register(b0)
{
    float ToneOperator;         // 0=DisplayAdaptive, 1=Bt2408, 2=Aces, 3=Reinhard, 4=Clip
    float SourcePeakNits;       // e.g. 1000..4000 nits
    float TargetPeakNits;       // e.g. 200..250 SDR, 300 EDR, 400..1500 HDR
    float TargetFullFrameNits;  // Sustained full-frame luminance (nits)
    float SdrWhiteNits;         // Windows SDR white level (80..480 nits)
    float InputIsLinearFp16;    // 1.0 = FP16 linear scRGB input (1.0=80 nits), 0.0 = BGRA8 sRGB input
    float OutputIsHdrScRgb;     // 1.0 = output linear scRGB FP16 (1.0=80 nits), 0.0 = sRGB [0..1]
    float EdrBoostAmount;       // 0.0..1.0 adaptive EDR highlight/contrast optimization
    float IsHlgContent;         // 1.0 = HLG OOTF reference adjustment
    float IsForceSdr;           // 1.0 = HdrMode.ForceSdr explicit downmap
    float GamutScaleToSrgb;     // 1.0 = sRGB, ~1.35 = DCI-P3, >1.5 = BT.2020
    float ColorBlindEnabled;    // 1.0 = apply linear Daltonization matrix
    float4 ColorBlindRow0;      // RGB -> R weights
    float4 ColorBlindRow1;      // RGB -> G weights
    float4 ColorBlindRow2;      // RGB -> B weights
    float SourceMinNits;        // Mastering min luminance (0.0001..5.0 nits)
    float TargetMinNits;        // Display black floor from DXGI/ACI (0.0001..5.0 nits)
    float IsContentHdr;         // 1.0 = HDR10/HLG/DV source, 0.0 = SDR source
    float ContentMaxFallNits;   // Container MaxFALL (nits) or 0 if unknown
};

float3 SrgbToLinear(float3 srgb)
{
    float3 lo = srgb / 12.92f;
    float3 hi = pow(max((srgb + 0.055f) / 1.055f, 0.0f), 2.4f);
    return lerp(lo, hi, step(0.04045f, srgb));
}

float3 LinearToSrgb(float3 lin)
{
    lin = saturate(lin);
    float3 lo = lin * 12.92f;
    float3 hi = 1.055f * pow(max(lin, 1e-6f), 1.0f / 2.4f) - 0.055f;
    return lerp(lo, hi, step(0.0031308f, lin));
}

float LinearNitsToPq(float nits)
{
    float Y = clamp(nits / 10000.0f, 0.0f, 1.0f);
    float Ym1 = pow(max(Y, 0.0f), 0.1593017578125f);
    return pow(clamp((0.8359375f + 18.8515625f * Ym1) / (1.0f + 18.6875f * Ym1), 0.0f, 1.0f), 78.84375f);
}

float PqToLinearNits(float pq)
{
    float Ep = pow(clamp(pq, 0.0f, 1.0f), 1.0f / 78.84375f);
    float num = max(Ep - 0.8359375f, 0.0f);
    float den = max(18.8515625f - 18.6875f * Ep, 1e-6f);
    return 10000.0f * pow(num / den, 1.0f / 0.1593017578125f);
}

float3 SoftGamutMapToDisplay(float3 rgb, float luma, float allowWideGamut)
{
    float minC = min(rgb.r, min(rgb.g, rgb.b));
    if (minC >= 0.0f)
    {
        return rgb;
    }

    // Rec.2020 saturated colors require negative Rec.709 scRGB components up to ~ -0.60 * luma.
    // On 8-bit sRGB output swapchains (allowWideGamut == 0), pull cleanly to >= 0 along constant hue.
    float chromaKeep = lerp(0.0f, 0.65f, saturate(allowWideGamut));
    float targetFloor = -chromaKeep * max(luma, 0.05f);
    if (minC < targetFloor)
    {
        float denom = max(luma - minC, 1e-5f);
        float t = saturate((luma - targetFloor) / denom);
        rgb = lerp(float3(luma, luma, luma), rgb, t);
    }
    return max(rgb, targetFloor);
}

float EvalBt2390EetfNits(float srcNits, float srcMinNits, float srcPeakNits, float tgtMinNits, float tgtPeakNits)
{
    float pqMinSrc = LinearNitsToPq(clamp(srcMinNits, 0.0001f, 5.0f));
    float pqMaxSrc = max(LinearNitsToPq(clamp(srcPeakNits, 100.0f, 10000.0f)), pqMinSrc + 1e-4f);
    float pqMinTgt = LinearNitsToPq(clamp(tgtMinNits, 0.0001f, 5.0f));
    float pqMaxTgt = LinearNitsToPq(clamp(tgtPeakNits, 80.0f, 10000.0f));

    float spanSrc = max(pqMaxSrc - pqMinSrc, 1e-4f);
    float e1 = clamp((LinearNitsToPq(max(srcNits, 1e-4f)) - pqMinSrc) / spanSrc, 0.0f, 1.0f);
    float minLum = clamp((pqMinTgt - pqMinSrc) / spanSrc, 0.0f, 0.15f);
    float maxLum = clamp((pqMaxTgt - pqMinSrc) / spanSrc, 0.10f, 1.0f);

    float e2;
    if (maxLum >= 0.999f)
    {
        // Panel peak meets or exceeds master peak: 1:1 bypass without highlight roll-off
        e2 = min(e1, maxLum);
    }
    else
    {
        float ks = clamp(1.5f * maxLum - 0.5f, 0.20f, 0.99f);
        if (e1 <= ks)
        {
            e2 = e1;
        }
        else
        {
            float denom = max(1.0f - ks, 1e-4f);
            float t = clamp((e1 - ks) / denom, 0.0f, 1.0f);
            float t2 = t * t;
            float t3 = t2 * t;
            e2 = (2.0f * t3 - 3.0f * t2 + 1.0f) * ks
               + (t3 - 2.0f * t2 + t) * denom
               + (-2.0f * t3 + 3.0f * t2) * maxLum;
        }
    }

    float oneMinusE2 = 1.0f - saturate(e2);
    float e3 = e2 + minLum * (oneMinusE2 * oneMinusE2 * oneMinusE2 * oneMinusE2);
    return PqToLinearNits(clamp(e3 * spanSrc + pqMinSrc, 0.0f, 1.0f));
}

float EvalSdrShoulderCompression(float y, float kneeStart, float srcMaxRatio)
{
    // Preserves diffuse midtones cleanly (<= kneeStart) and rolls HDR peaks [kneeStart .. srcMaxRatio] into [kneeStart .. 1.0]
    if (y <= kneeStart)
    {
        return max(y, 0.0f);
    }
    float spanIn = max(srcMaxRatio - kneeStart, 0.25f);
    float spanOut = max(1.0f - kneeStart, 0.05f);
    float x = max(y - kneeStart, 0.0f) / spanIn;
    float compressed = x / (x + (spanOut / max(spanIn, 1.0f)) * 0.85f + 0.15f);
    return saturate(kneeStart + spanOut * compressed);
}

float3 ApplyAcesFilmic(float3 rgb, float luma, float maxTargetRatio, float srcMaxRatio, bool isSdrOutput)
{
    float scaleRef = max(maxTargetRatio, 1.0f);
    float safeLuma = max(luma, 1e-6f);

    if (!isSdrOutput)
    {
        // Anchored HDR ACES filmic: preserves diffuse ~1.0 while smoothly rolling highlights toward maxTargetRatio
        // and preserving negative wide-gamut Rec.709 scRGB components via luminance scaling.
        float knee = 0.85f;
        float yMapped;
        if (safeLuma <= knee)
        {
            yMapped = safeLuma;
        }
        else
        {
            float hiSpan = max(scaleRef - knee, 0.15f);
            float x = (safeLuma - knee) / max(srcMaxRatio - knee, 0.5f);
            float acesHi = (x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f);
            yMapped = min(knee + hiSpan * saturate(acesHi), scaleRef);
        }

        float desat = saturate((safeLuma - max(scaleRef * 0.65f, 1.0f)) / max(scaleRef * 1.5f, 2.0f)) * 0.24f;
        float3 scaled = rgb * (yMapped / safeLuma);
        return lerp(scaled, float3(yMapped, yMapped, yMapped), desat);
    }

    // SDR ACES Filmic: evaluate curve per-channel around safe positive gamut + smooth highlight desaturation
    float3 rrt = mul(float3x3(
        0.856627f, 0.095121f, 0.048252f,
        0.046885f, 0.918238f, 0.034877f,
        0.021190f, 0.071319f, 0.907491f), max(rgb, 0.0f));

    float3 xSdr = rrt / 0.62f;
    float3 curved = (xSdr * (2.51f * xSdr + 0.03f)) / (xSdr * (2.43f * xSdr + 0.59f) + 0.14f);
    float desatSdr = saturate((safeLuma - 0.85f) / max(srcMaxRatio * 0.6f, 1.5f)) * 0.28f;
    float yCurved = max(dot(curved, float3(0.2126f, 0.7152f, 0.0722f)), 0.0f);
    return saturate(lerp(curved, float3(yCurved, yCurved, yCurved), desatSdr));
}

float3 ApplyDaltonization(float3 rgb)
{
    float3 cbInput = max(rgb, 0.0f);
    return float3(
        dot(cbInput, ColorBlindRow0.xyz),
        dot(cbInput, ColorBlindRow1.xyz),
        dot(cbInput, ColorBlindRow2.xyz));
}

float ComputeIgnDither()
{
    float2 scenePos = D2DGetScenePosition().xy;
    return frac(52.9829189f * frac(dot(scenePos, float2(0.06711056f, 0.00583715f))));
}

D2D_PS_ENTRY(main)
{
    float4 samplePx = D2DGetInput(0);
    float alpha = saturate(samplePx.a);
    float3 rawRgb = (alpha > 1e-4f) ? (samplePx.rgb / alpha) : float3(0.0f, 0.0f, 0.0f);

    float whiteNits = clamp(SdrWhiteNits, 80.0f, 480.0f);
    float srcPeakNits = clamp(SourcePeakNits, 200.0f, 10000.0f);
    float tgtPeakNits = clamp(TargetPeakNits, 80.0f, 4000.0f);
    float tgtFullNits = clamp(TargetFullFrameNits, 80.0f, tgtPeakNits);
    bool isHdrOutput = (OutputIsHdrScRgb > 0.5f) && (IsForceSdr < 0.5f);
    bool isFp16In = (InputIsLinearFp16 > 0.5f);
    bool contentIsHdr = (IsContentHdr > 0.5f);

    float3 outRgb = float3(0.0f, 0.0f, 0.0f);

    // 1. Guard against double tone-mapping on BGRA8 fallback or native SDR tracks:
    //    When InputIsLinearFp16 == 0, Media Foundation has already tone-mapped to [0..1] sRGB.
    if (!isFp16In)
    {
        float3 linSrgb = SrgbToLinear(saturate(rawRgb));
        if (ColorBlindEnabled > 0.5f)
        {
            linSrgb = ApplyDaltonization(linSrgb);
        }

        if (isHdrOutput)
        {
            float maxScRgb = tgtPeakNits / 80.0f;
            outRgb = clamp(linSrgb * (whiteNits / 80.0f), float3(0.0f, 0.0f, 0.0f), float3(maxScRgb, maxScRgb, maxScRgb));
        }
        else
        {
            float ignSdr = (ComputeIgnDither() - 0.5f) / 255.0f;
            outRgb = saturate(LinearToSrgb(linSrgb) + float3(ignSdr, ignSdr, ignSdr));
        }
    }
    else
    {
        // 2. Linear FP16 scRGB input path (1.0 == 80 nits): normalize diffuse reference consistently to whiteNits.
        float3 linRgb = rawRgb * (80.0f / whiteNits);
        float3 mappedRgb = linRgb;

        if (!contentIsHdr && IsForceSdr < 0.5f)
        {
            // Genuine SDR content in an FP16 scRGB Frame-Server session: preserve linear [0..1]
            // (with mild ForceOn specular clarity if enabled) rather than running HDR highlight compression.
            float ySdr = max(dot(linRgb, float3(0.2126f, 0.7152f, 0.0722f)), 0.0f);
            if (EdrBoostAmount > 0.01f && !isHdrOutput && ySdr > 1e-5f)
            {
                float lift = 1.0f + saturate(EdrBoostAmount) * 0.08f * smoothstep(0.05f, 0.40f, ySdr) * (1.0f - smoothstep(0.70f, 1.0f, ySdr));
                mappedRgb = linRgb * lift;
            }
            mappedRgb = SoftGamutMapToDisplay(mappedRgb, ySdr, isHdrOutput ? saturate((GamutScaleToSrgb - 1.0f) / 0.45f) : 0.0f);
        }
        else
        {
            // HLG OOTF adaptation: convert Rec.709 scRGB -> Rec.2020 luminance and scale system gamma per ITU-R BT.2100.
            if (IsHlgContent > 0.5f)
            {
                float3 rgb2020 = mul(float3x3(
                    0.627404f, 0.329283f, 0.043313f,
                    0.069097f, 0.919540f, 0.011362f,
                    0.016391f, 0.088013f, 0.895595f), max(linRgb, 0.0f));
                float yHlg = max(dot(rgb2020, float3(0.2627f, 0.6780f, 0.0593f)), 1e-5f);
                float hlgSysGamma = clamp(1.20f * pow(1.111f, log2(clamp(tgtPeakNits, 100.0f, 10000.0f) / 1000.0f)), 1.0f, 1.35f);
                float hlgExp = hlgSysGamma - 1.06f;
                linRgb *= pow(yHlg, hlgExp);
            }

            // Gamut map cleanly: preserve wide-gamut scRGB negative coordinates on WCG/HDR scRGB outputs,
            // and hue-preserve into [0..+inf] on 8-bit sRGB swapchains so saturate() never clips into hue skew.
            float allowWide = isHdrOutput ? saturate((GamutScaleToSrgb - 1.0f) / 0.45f) : 0.0f;
            float y0 = max(dot(linRgb, float3(0.2126f, 0.7152f, 0.0722f)), 0.0f);
            linRgb = SoftGamutMapToDisplay(linRgb, y0, allowWide);

            float targetRatio = max(tgtPeakNits / whiteNits, 1.0f);
            float srcMaxRatio = max(srcPeakNits / whiteNits, 1.25f);
            float luma = max(dot(linRgb, float3(0.2126f, 0.7152f, 0.0722f)), 0.0f);
            mappedRgb = linRgb;

            int op = (int)(ToneOperator + 0.5f);

            if (op == 4)
            {
                // 4: Clip (passthrough up to display peak / 1.0 SDR ceiling)
                float clipCeiling = isHdrOutput ? targetRatio : 1.0f;
                mappedRgb = min(linRgb, float3(clipCeiling, clipCeiling, clipCeiling));
            }
            else if (op == 3)
            {
                // 3: Luminance-Preserving Extended Reinhard (consistent numerator/denominator on HDR & SDR)
                float targetScale = isHdrOutput ? targetRatio : 1.0f;
                float yExposed = isHdrOutput ? luma : (luma * 1.35f);
                float lw = max(srcMaxRatio * (isHdrOutput ? 1.0f : 1.35f), targetScale);
                float reinhardNum = yExposed * (1.0f + yExposed / max(lw * lw, 1.0f));
                float yOut = reinhardNum / (1.0f + (yExposed / max(targetScale, 1.0f)));
                yOut = min(yOut, targetScale);
                mappedRgb = linRgb * (yOut / max(luma, 1e-6f));
            }
            else if (op == 2)
            {
                // 2: ACES Filmic
                mappedRgb = ApplyAcesFilmic(linRgb, luma, targetRatio, srcMaxRatio, !isHdrOutput);
            }
            else if (op == 1)
            {
                // 1: BT.2408 / BT.2390 EETF
                float outRatio;
                if (isHdrOutput)
                {
                    float srcNits = max(luma * whiteNits, 1e-4f);
                    float dstNits = EvalBt2390EetfNits(srcNits, SourceMinNits, srcPeakNits, TargetMinNits, tgtPeakNits);
                    outRatio = dstNits / whiteNits;
                }
                else
                {
                    float edrScale = 0.68f + saturate(EdrBoostAmount) * 0.10f;
                    outRatio = EvalSdrShoulderCompression(luma, edrScale, srcMaxRatio);
                }
                mappedRgb = linRgb * (outRatio / max(luma, 1e-5f));
            }
            else
            {
                // 0: DisplayAdaptive (adapts to panel MaxPeak, MaxFALL/ABL headroom, MinLuminance, and gamut)
                float outRatio;
                if (isHdrOutput)
                {
                    float ablBlend = (ContentMaxFallNits > 20.0f)
                        ? clamp((ContentMaxFallNits - 120.0f) / 380.0f, 0.05f, 0.45f)
                        : 0.15f;
                    float adaptivePeak = lerp(tgtPeakNits, tgtFullNits, ablBlend);
                    float srcNits = max(luma * whiteNits, 1e-4f);
                    float dstNits = EvalBt2390EetfNits(srcNits, SourceMinNits, srcPeakNits, TargetMinNits, adaptivePeak);
                    outRatio = dstNits / whiteNits;
                }
                else
                {
                    float panelWide = saturate((GamutScaleToSrgb - 1.0f) / 0.45f);
                    float knee = 0.62f + saturate(EdrBoostAmount) * 0.14f + panelWide * 0.04f;
                    float baseRatio = EvalSdrShoulderCompression(luma, knee, srcMaxRatio);
                    float midLift = 1.0f + saturate(EdrBoostAmount) * 0.10f * smoothstep(0.02f, 0.35f, baseRatio) * (1.0f - smoothstep(0.55f, 0.95f, baseRatio));
                    outRatio = saturate(baseRatio * midLift);
                }
                mappedRgb = linRgb * (outRatio / max(luma, 1e-5f));
            }
        }

        // Apply ColorBlind Daltonization matrix in linear light
        if (ColorBlindEnabled > 0.5f)
        {
            mappedRgb = ApplyDaltonization(mappedRgb);
        }

        if (isHdrOutput)
        {
            // Preserve full negative BT.2020/DCI-P3 scRGB coordinates proportional to display headroom.
            float maxScRgb = tgtPeakNits / 80.0f;
            float scNegFloor = max(maxScRgb * 0.75f, 1.0f);
            outRgb = clamp(mappedRgb * (whiteNits / 80.0f), float3(-scNegFloor, -scNegFloor, -scNegFloor), float3(maxScRgb, maxScRgb, maxScRgb));
        }
        else
        {
            float ign = (ComputeIgnDither() - 0.5f) / 255.0f;
            outRgb = saturate(LinearToSrgb(mappedRgb) + float3(ign, ign, ign));
        }
    }

    return float4(outRgb * alpha, alpha);
}
