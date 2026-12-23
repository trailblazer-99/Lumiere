#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_COMPLEX
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

cbuffer LiquidGlassParams : register(b0)
{
    float2 LensSize;            // (width, height) in DIPs
    float2 PointerPos;          // cursor position in local lens DIPs
    float4 CornerRadii;         // (topLeft, topRight, bottomRight, bottomLeft) in DIPs
    float4 BevelMask;           // (left, top, right, bottom) weights [0..1]
    float4 TintColor;           // (r, g, b, semanticTintStrength)
    float4 BackdropBounds;      // (minX, minY, maxX, maxY) of valid backdrop in local DIPs
    float RefractAmount;        // normalized refraction strength [0..1.85]
    float PassThrough;          // clarity [0..1] (1.0 = crystal clear)
    float Sheen;                // specular sheen & rim glint [0..1] (0.0 = off)
    float MaterializeProgress;  // reveal progression [0..1]
    float IsLightUi;            // 1.0 = light UI theme, 0.0 = dark UI / video
    float IsVideoBackdrop;      // 1.0 = live video surface, 0.0 = UI surface
    float HasPointer;           // 1.0 = pointer hovering inside, 0.0 = none
    float DpiScale;             // CanvasControl Dpi / 96.0
    float TintStrength;         // optical capsule/button lift [0..1]
    float InteractivePulse;     // click/press pulse excitation [0..1]
    float HdrWhiteScale;        // > 0.0 for FP16 scRGB HDR backdrop (SdrWhiteNits / 80.0); 0.0 = SDR
    float ReadabilityLift;      // popover text readability floor & adaptive dark/bright protection [0..1]
    float CrystalMode;          // 1.0 = pure Win2D Liquid Glass (full bend, dispersion, caustics, zero frost overrides)
    float FrostedMode;          // 1.0 = silky frosted backing over transparent Mica gaps and busy content
    float2 LensPad;             // 16-byte cbuffer alignment padding
};

void EvalRoundBox4Grad(float2 p, float2 halfSize, float4 radii, out float sd, out float2 outNormal)
{
    float2 rightOrLeft = (p.x >= 0.0f) ? radii.yz : radii.xw;
    float cornerR = (p.y < 0.0f) ? rightOrLeft.x : rightOrLeft.y;
    cornerR = clamp(cornerR, 0.0f, min(halfSize.x, halfSize.y));
    float2 q = abs(p) - halfSize + cornerR;
    sd = min(max(q.x, q.y), 0.0f) + length(max(q, 0.0f)) - cornerR;

    float2 s = float2(p.x >= 0.0f ? 1.0f : -1.0f, p.y >= 0.0f ? 1.0f : -1.0f);
    if (max(q.x, q.y) > 0.0f)
    {
        float2 posQ = max(q, 1e-5f);
        outNormal = (posQ / max(length(posQ), 1e-5f)) * s;
    }
    else
    {
        outNormal = (q.x > q.y) ? float2(s.x, 0.0f) : float2(0.0f, s.y);
    }
}

D2D_PS_ENTRY(main)
{
    float dipScale = max(DpiScale, 0.5f);
    float2 pos = D2DGetScenePosition().xy / dipScale;

    // Inset SDF by half a physical pixel so the [-0.65px, +0.65px] AA fringe fits cleanly inside [0..w]x[0..h] without straight-edge clipping
    float2 safeSize = max(LensSize, float2(2.0f, 2.0f));
    float aaInset = min(0.60f / dipScale, min(safeSize.x, safeSize.y) * 0.25f);
    float2 halfSize = max(safeSize * 0.5f - aaInset, float2(1.0f, 1.0f));
    float4 adjRadii = max(CornerRadii - aaInset, 0.0f);
    float2 p = pos - safeSize * 0.5f;

    // 1. Exact symmetric analytical SDF + gradient normal
    float sd;
    float2 outNormal;
    EvalRoundBox4Grad(p, halfSize, adjRadii, sd, outNormal);

    float mat = saturate(MaterializeProgress);
    float matSmooth = mat * mat * (3.0f - 2.0f * mat);
    float shapeAlpha = smoothstep(0.65f, -0.65f, sd * dipScale) * saturate(mat * 3.5f);
    if (shapeAlpha <= 0.001f)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }
    float inward = max(0.0f, -sd);

    // 2. Active-edge bevel weighting
    float2 normPos = saturate(p / max(halfSize, float2(1.0f, 1.0f)) * 0.5f + 0.5f);
    float maskH = lerp(BevelMask.x, BevelMask.z, normPos.x);
    float maskV = lerp(BevelMask.y, BevelMask.w, normPos.y);
    float absNx = abs(outNormal.x);
    float absNy = abs(outNormal.y);
    float edgeWeight = saturate((absNx * maskH + absNy * maskV) / max(absNx + absNy, 1e-4f));

    // 3. Meniscus refraction calibrated cleanly per preset (Crystal = full Liquid Glass bend, Balanced = smart clamp)
    float isCrystal = saturate(CrystalMode);
    float isFrosted = saturate(FrostedMode);
    float effRefract = max(RefractAmount, 0.0f) * matSmooth;
    float minHalf = min(halfSize.x, halfSize.y);
    float maxHalf = max(halfSize.x, halfSize.y);
    float aspect = maxHalf / max(minHalf, 1.0f);
    float stripDampen = lerp(1.0f, lerp(0.24f, 0.52f, isCrystal), saturate((aspect - 2.4f) / 4.0f));
    float circularFactor = 1.0f - saturate((aspect - 1.8f) / 1.8f);
    float stripHeightDampen = lerp(lerp(0.55f, 0.78f, isCrystal), 1.0f, saturate((minHalf - 12.0f) / 12.0f));

    float rimWidth = clamp(minHalf * lerp(0.42f, 0.58f, isCrystal), 3.0f, lerp(14.0f, 22.0f, isCrystal));
    float t = saturate(inward / rimWidth);
    float oneMinusT = 1.0f - t;

    float rimCurve = oneMinusT * oneMinusT;
    float maxOffsetDipRaw = clamp(minHalf * lerp(0.28f, 0.40f, isCrystal), 1.8f, lerp(12.5f, 18.0f, isCrystal)) * effRefract * edgeWeight * stripDampen * stripHeightDampen;
    float isTextBearing = saturate(max(step(0.01f, ReadabilityLift), step(1.5f, aspect)));
    float clampWeight = isTextBearing * (1.0f - isCrystal);
    float maxOffsetDip = lerp(maxOffsetDipRaw, min(maxOffsetDipRaw, 9.5f), clampWeight);
    float allowCenterBend = (IsVideoBackdrop > 0.5f || isCrystal > 0.5f) ? 1.0f : (1.0f - isTextBearing);
    float compactButton = saturate(1.0f - (minHalf - lerp(16.0f, 22.0f, isCrystal)) / lerp(36.0f, 48.0f, isCrystal)) * edgeWeight * circularFactor * allowCenterBend;
    float2 offsetDip = outNormal * (rimCurve * maxOffsetDip) - p * (lerp(0.045f, 0.085f, isCrystal) * compactButton * effRefract * t);
    float2 offsetPx = offsetDip * dipScale;

    // 4. Bounds-clamped sampling & artifact-free 3-tap wavelength dispersion
    float2 samplePos = pos + offsetDip;
    float inBounds =
        smoothstep(-0.5f, 0.5f, samplePos.x - BackdropBounds.x) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.z - samplePos.x) *
        smoothstep(-0.5f, 0.5f, samplePos.y - BackdropBounds.y) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.w - samplePos.y);

    float dispSpread = lerp(0.042f, 0.072f, isCrystal) * saturate(effRefract) * edgeWeight * stripDampen * smoothstep(0.6f, 2.5f, inward);
    float4 sG = D2DSampleInputAtOffset(0, offsetPx);

    // Anchor coverage strictly to center sample (sG.a) & skip extra R/B dispersion taps when refraction spread is 0
    float bgAlpha = clamp(sG.a * inBounds, 0.0f, 1.0f);
    float3 centerRgb = max(sG.rgb / max(sG.a, 1e-4f), 0.0f);
    float3 straightBg = centerRgb;
    if (dispSpread > 1e-4f)
    {
        float4 sR = D2DSampleInputAtOffset(0, offsetPx * (1.0f + dispSpread));
        float4 sB = D2DSampleInputAtOffset(0, offsetPx * (1.0f - dispSpread));
        float aMin = min(sG.a, min(sR.a, sB.a));
        float3 dispRgb = max(float3(
            sR.r / max(sR.a, 1e-4f),
            centerRgb.g,
            sB.b / max(sB.a, 1e-4f)), 0.0f);
        straightBg = lerp(centerRgb, dispRgb, smoothstep(0.25f, 0.92f, aMin));
    }
    if (HdrWhiteScale > 0.01f)
    {
        // Match HdrToneMapping.hlsl SDR ACES Filmic + sRGB transfer so Blur=0% matches frosted ACES output
        float3 normHdr = max(straightBg / HdrWhiteScale, 0.0f);
        float safeLuma = max(dot(normHdr, float3(0.2126f, 0.7152f, 0.0722f)), 1e-6f);
        float3 rrt = mul(float3x3(
            0.856627f, 0.095121f, 0.048252f,
            0.046885f, 0.918238f, 0.034877f,
            0.021190f, 0.071319f, 0.907491f), normHdr);
        float3 xSdr = rrt / 0.62f;
        float3 curved = (xSdr * (2.51f * xSdr + 0.03f)) / (xSdr * (2.43f * xSdr + 0.59f) + 0.14f);
        float desatSdr = saturate((safeLuma - 0.85f) / 1.5f) * 0.28f;
        float yCurved = max(dot(curved, float3(0.2126f, 0.7152f, 0.0722f)), 0.0f);
        float3 lin = saturate(lerp(curved, float3(yCurved, yCurved, yCurved), desatSdr));
        float3 lo = lin * 12.92f;
        float3 hi = 1.055f * pow(max(lin, 1e-6f), 1.0f / 2.4f) - 0.055f;
        straightBg = lerp(lo, hi, step(0.0031308f, lin));
    }
    else
    {
        straightBg = saturate(straightBg);
    }

    float luma = dot(straightBg, float3(0.299f, 0.587f, 0.114f));
    float3 vibrantBg = saturate(lerp(float3(luma, luma, luma), straightBg, 1.0f + lerp(0.20f, 0.34f, isCrystal) * saturate(effRefract)));

    // Frosted-only backing so Frosted stays unmistakably frosted over transparent DWM Mica gaps (zero effect in Crystal/Balanced)
    float frostedBackerAlpha = isFrosted * (1.0f - IsVideoBackdrop) * 0.86f;
    float3 frostedShellRgb = (IsLightUi > 0.5f) ? float3(0.945f, 0.960f, 0.980f) : float3(0.078f, 0.098f, 0.135f);
    float effectiveBgAlpha = saturate(bgAlpha + frostedBackerAlpha * (1.0f - bgAlpha));
    float3 effectiveBgRgb = (frostedBackerAlpha > 0.001f)
        ? (vibrantBg * bgAlpha + frostedShellRgb * frostedBackerAlpha * (1.0f - bgAlpha)) / max(effectiveBgAlpha, 1e-4f)
        : vibrantBg;

    // 5. Pass-through optical veil + semantic CTA tint + Adaptive Smoked Obsidian Crystal (suppressed in CrystalMode)
    float veilDensity = pow(saturate(1.0f - PassThrough), 1.35f);
    float smokedMode = (1.0f - IsLightUi) * (1.0f - IsVideoBackdrop) * saturate(ReadabilityLift) * (1.0f - isCrystal);
    float3 baseVeilRgb = (IsLightUi > 0.5f)
        ? lerp(float3(0.97f, 0.985f, 1.0f), frostedShellRgb, isFrosted * 0.65f)
        : ((IsVideoBackdrop > 0.5f)
            ? float3(0.09f, 0.12f, 0.18f)
            : lerp(float3(0.12f, 0.15f, 0.22f), float3(0.055f, 0.075f, 0.115f), smokedMode));
    float3 veilRgb = lerp(baseVeilRgb, TintColor.rgb, saturate(TintColor.a * 0.65f));
    float baseVeilAlpha = veilDensity * ((IsLightUi > 0.5f) ? 0.52f : ((IsVideoBackdrop > 0.5f) ? 0.40f : 0.46f));
    baseVeilAlpha = max(baseVeilAlpha, saturate(TintColor.a) * 0.28f);
    baseVeilAlpha = max(baseVeilAlpha, isFrosted * ((IsLightUi > 0.5f) ? 0.52f : 0.46f));

    float coreZone = smoothstep(0.25f, 0.85f, t);
    float adaptEnable = 1.0f - isCrystal;
    float lumBrightAdapt = (1.0f - IsLightUi) * saturate((luma - 0.34f) * 1.65f) * bgAlpha * adaptEnable;
    float videoAdaptGain = (IsVideoBackdrop > 0.5f) ? (saturate((luma - 0.68f) * 2.6f) * coreZone * 0.14f * adaptEnable) : 0.0f;
    float darkUiBrightGuard = (1.0f - IsLightUi) * (1.0f - IsVideoBackdrop) * lumBrightAdapt * 0.14f * saturate(PassThrough + 0.35f);
    float smokedBase = smokedMode * 0.34f;
    float lightTextFrost = IsLightUi * (1.0f - IsVideoBackdrop) * saturate(ReadabilityLift) * 0.28f * adaptEnable;
    float smokedBrightGuard = smokedMode * lumBrightAdapt * 0.28f;
    baseVeilAlpha = max(baseVeilAlpha, max(smokedBase, lightTextFrost));
    float lumaProtect = max(videoAdaptGain, max(smokedBrightGuard, darkUiBrightGuard));
    baseVeilAlpha = saturate(baseVeilAlpha + lumaProtect);

    float rimCaustic = saturate(TintStrength) * rimCurve * lerp(0.10f, 0.22f, isCrystal) * saturate(effRefract);

    // 6. Bidirectional diagonal interior meniscus sheen + Fresnel rim + interactive illumination
    float sheenScale = saturate(Sheen) * matSmooth;
    float pulseBoost = saturate(InteractivePulse);
    float2 lightDir = float2(-0.70710678f, -0.70710678f);
    float rawDot = dot(outNormal, lightDir);
    float diagSpec = pow(abs(rawDot), lerp(1.55f, 1.25f, isCrystal));

    float edgeFadeIn = smoothstep(0.0f, 1.5f / dipScale, inward);
    float innerMeniscusGlow = edgeFadeIn * smoothstep(rimWidth * 0.70f, 0.8f / dipScale, inward) * edgeWeight * oneMinusT;
    float specAlpha = sheenScale * (
        innerMeniscusGlow * (lerp(0.04f, 0.08f, isCrystal) + lerp(0.12f, 0.24f, isCrystal) * diagSpec + lerp(0.12f, 0.20f, isCrystal) * pulseBoost));

    float microRimBand = smoothstep(lerp(1.4f, 2.0f, isCrystal) / dipScale, 0.25f / dipScale, inward) * edgeWeight * matSmooth;
    float crystalOppositeGlint = isCrystal * saturate(-rawDot - 0.15f) * 0.18f;
    float microTopLeftGlint = microRimBand * (lerp(0.05f, 0.12f, isCrystal) + lerp(0.10f, 0.22f, isCrystal) * saturate(rawDot) + crystalOppositeGlint);
    float microBottomRightShade = microRimBand * saturate(-rawDot - 0.12f) * ((IsLightUi > 0.5f) ? 0.12f : 0.22f) * (1.0f - isCrystal * 0.55f);

    float spotRadius = max(64.0f, minHalf * 1.45f);
    float2 dPtr = pos - PointerPos;
    float ptrGlow = (HasPointer * sheenScale + pulseBoost * 0.65f) * exp(-dot(dPtr, dPtr) / (spotRadius * spotRadius)) * lerp(0.16f, 0.30f, isCrystal);

    float highlightAlpha = saturate(specAlpha + ptrGlow + rimCaustic + microTopLeftGlint);
    float overlayAlpha = saturate(baseVeilAlpha + highlightAlpha * (1.0f - baseVeilAlpha));
    float3 specTint = lerp(float3(1.0f, 1.0f, 1.0f), TintColor.rgb, saturate(TintColor.a * 0.35f));
    float3 overlayRgb = lerp(veilRgb, specTint, saturate(highlightAlpha / max(overlayAlpha, 1e-4f)));

    float outAlpha = overlayAlpha + effectiveBgAlpha * (1.0f - overlayAlpha);
    float3 premulRgb = overlayRgb * overlayAlpha + effectiveBgRgb * effectiveBgAlpha * (1.0f - overlayAlpha);
    float shadowAlpha = microBottomRightShade * (1.0f - outAlpha * 0.35f);
    premulRgb = max(premulRgb - shadowAlpha * 0.28f, 0.0f);
    outAlpha = saturate(outAlpha + shadowAlpha * 0.45f);
    return float4(premulRgb, outAlpha) * shapeAlpha;
}
