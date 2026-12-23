#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_COMPLEX
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

#define MAX_SHAPES 10

cbuffer ClusterParams : register(b0)
{
    float4 ShapeRect0;
    float4 ShapeRect1;
    float4 ShapeRect2;
    float4 ShapeRect3;
    float4 ShapeRect4;
    float4 ShapeRect5;
    float4 ShapeRect6;
    float4 ShapeRect7;
    float4 ShapeRect8;
    float4 ShapeRect9;

    float4 ShapeMeta0;  // (cornerRadius, semanticTintWeight, pressPulse, activeFlag)
    float4 ShapeMeta1;
    float4 ShapeMeta2;
    float4 ShapeMeta3;
    float4 ShapeMeta4;
    float4 ShapeMeta5;
    float4 ShapeMeta6;
    float4 ShapeMeta7;
    float4 ShapeMeta8;
    float4 ShapeMeta9;

    float4 ClusterViewport;     // (width, height, mergeSpacingDip, shapeCount)
    float4 BackdropBounds;      // (minX, minY, maxX, maxY) valid backdrop DIPs
    float2 PointerPos;          // container-local pointer DIPs
    float  HasPointer;          // 0 or 1
    float  DpiScale;            // Canvas Dpi / 96.0
    float  RefractAmount;       // [0..1.85]
    float  PassThrough;         // [0..1]
    float  Sheen;               // [0..1]
    float  MaterializeProgress; // [0..1]
    float  IsLightUi;           // 0 or 1
    float  IsVideoBackdrop;     // 0 or 1
    float  TintLift;            // optical lift strength [0..1]
    float  HdrWhiteScale;       // > 0.0 for FP16 scRGB HDR backdrop (SdrWhiteNits / 80.0); 0.0 = SDR
    float4 AccentTintColor;     // (r, g, b, tintOpacity) semantic primary CTA tint
    float  ReadabilityLift;     // readability floor & adaptive dark/bright protection [0..1]
    float  CrystalMode;         // 1.0 = pure Win2D Liquid Glass (full bend, dispersion, caustics, zero frost overrides)
    float  FrostedMode;         // 1.0 = silky frosted backing over transparent Mica gaps and busy content
    float  ClusterPad;
};

void EvalRoundRectGrad(float2 delta, float2 halfSize, float radius, out float d, out float2 grad)
{
    float r = clamp(radius, 0.0f, min(halfSize.x, halfSize.y));
    float2 q = abs(delta) - halfSize + r;
    d = min(max(q.x, q.y), 0.0f) + length(max(q, 0.0f)) - r;

    float2 s = float2(delta.x >= 0.0f ? 1.0f : -1.0f, delta.y >= 0.0f ? 1.0f : -1.0f);
    if (max(q.x, q.y) > 0.0f)
    {
        float2 posQ = max(q, 1e-5f);
        grad = (posQ / max(length(posQ), 1e-5f)) * s;
    }
    else
    {
        grad = (q.x > q.y) ? float2(s.x, 0.0f) : float2(0.0f, s.y);
    }
}

float PolySmin(float a, float b, float k, float2 gA, float2 gB, out float2 gOut)
{
    float h = saturate(0.5f + 0.5f * (b - a) / k);
    gOut = lerp(gB, gA, h);
    return lerp(b, a, h) - k * h * (1.0f - h);
}

void GetShapeArrays(out float4 rects[MAX_SHAPES], out float4 metas[MAX_SHAPES])
{
    rects[0] = ShapeRect0; rects[1] = ShapeRect1; rects[2] = ShapeRect2; rects[3] = ShapeRect3; rects[4] = ShapeRect4;
    rects[5] = ShapeRect5; rects[6] = ShapeRect6; rects[7] = ShapeRect7; rects[8] = ShapeRect8; rects[9] = ShapeRect9;
    metas[0] = ShapeMeta0; metas[1] = ShapeMeta1; metas[2] = ShapeMeta2; metas[3] = ShapeMeta3; metas[4] = ShapeMeta4;
    metas[5] = ShapeMeta5; metas[6] = ShapeMeta6; metas[7] = ShapeMeta7; metas[8] = ShapeMeta8; metas[9] = ShapeMeta9;
}

D2D_PS_ENTRY(main)
{
    float dipScale = max(DpiScale, 0.5f);
    float2 pos = D2DGetScenePosition().xy / dipScale;
    float mergeK = max(ClusterViewport.z, 0.001f);
    float aaInset = 0.60f / dipScale;
    int shapeCount = (int)clamp(ClusterViewport.w, 1.0f, (float)MAX_SHAPES);

    float4 rects[MAX_SHAPES];
    float4 metas[MAX_SHAPES];
    GetShapeArrays(rects, metas);

    // Single-pass analytical SDF + gradient + smooth-min fusion (6x fewer ALU ops than 3-pass FD)
    float sd = 1e5f;
    float2 outNormal = float2(0.0f, -1.0f);
    float bestMinHalf = 20.0f;
    float bestMaxHalf = 20.0f;
    float2 bestVec = float2(0.0f, 0.0f);
    float bestDist = 1e5f;
    float accumTint = 0.0f;
    float accumPulse = 0.0f;
    float accumW = 0.0f;

    [loop]
    for (int i = 0; i < shapeCount; i++)
    {
        float active = step(0.5f, metas[i].w);
        float2 center = rects[i].xy;
        float2 halfSize = max(rects[i].zw - aaInset, float2(2.0f, 2.0f));
        float adjRadius = max(metas[i].x - aaInset, 0.0f);
        float2 delta = pos - center;

        float diRaw;
        float2 diGrad;
        EvalRoundRectGrad(delta, halfSize, adjRadius, diRaw, diGrad);
        float di = lerp(1e5f, diRaw, active);

        sd = PolySmin(di, sd, mergeK, diGrad, outNormal, outNormal);

        float proximityW = saturate(1.0f - max(di, 0.0f) * 0.07f) * active;
        accumTint += metas[i].y * proximityW;
        accumPulse += metas[i].z * proximityW;
        accumW += proximityW;

        if (di < bestDist)
        {
            bestDist = di;
            bestVec = delta;
            bestMinHalf = min(halfSize.x, halfSize.y);
            bestMaxHalf = max(halfSize.x, halfSize.y);
        }
    }

    outNormal = outNormal / max(length(outNormal), 1e-4f);
    float semanticTint = saturate(accumTint / max(accumW, 1e-4f));
    float interactivePulse = saturate(accumPulse);

    float mat = saturate(MaterializeProgress);
    float matSmooth = mat * mat * (3.0f - 2.0f * mat);
    float shapeAlpha = smoothstep(0.65f, -0.65f, sd * dipScale) * saturate(mat * 3.5f);
    if (shapeAlpha <= 0.001f)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }
    float inward = max(0.0f, -sd);

    // Meniscus refraction + compact marble magnification with wide-capsule anti-smear dampening (unclamped in CrystalMode)
    float isCrystal = saturate(CrystalMode);
    float isFrosted = saturate(FrostedMode);
    float effRefract = max(RefractAmount, 0.0f) * matSmooth;
    float aspect = bestMaxHalf / max(bestMinHalf, 1.0f);
    float stripDampen = lerp(1.0f, lerp(0.24f, 0.52f, isCrystal), saturate((aspect - 2.4f) / 4.0f));
    float stripHeightDampen = lerp(lerp(0.55f, 0.78f, isCrystal), 1.0f, saturate((bestMinHalf - 12.0f) / 12.0f));
    float rimWidth = clamp(bestMinHalf * lerp(0.42f, 0.58f, isCrystal), 3.0f, lerp(14.0f, 22.0f, isCrystal));
    float t = saturate(inward / rimWidth);
    float oneMinusT = 1.0f - t;

    float rimCurve = oneMinusT * oneMinusT;
    float maxOffsetDipRaw = clamp(bestMinHalf * lerp(0.36f, 0.44f, isCrystal), 2.5f, lerp(13.5f, 18.0f, isCrystal)) * effRefract * stripDampen * stripHeightDampen;
    float isWidePill = step(2.2f, aspect);
    float clampWeight = isWidePill * (1.0f - isCrystal);
    float maxOffsetDip = lerp(maxOffsetDipRaw, min(maxOffsetDipRaw, 9.5f), clampWeight);
    float allowCenterWide = (IsVideoBackdrop > 0.5f || isCrystal > 0.5f) ? 0.0f : 1.0f;
    float compactButton = saturate(1.0f - (bestMinHalf - lerp(16.0f, 22.0f, isCrystal)) / lerp(36.0f, 48.0f, isCrystal)) * (1.0f - isWidePill * allowCenterWide);
    float2 offsetDip = outNormal * (rimCurve * maxOffsetDip) - bestVec * (lerp(0.045f, 0.085f, isCrystal) * compactButton * effRefract * t);
    float2 offsetPx = offsetDip * dipScale;

    // Bounds-clamped shared 3-tap dispersion pass (zero neon tearing across alpha transitions)
    float2 samplePos = pos + offsetDip;
    float inBounds =
        smoothstep(-0.5f, 0.5f, samplePos.x - BackdropBounds.x) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.z - samplePos.x) *
        smoothstep(-0.5f, 0.5f, samplePos.y - BackdropBounds.y) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.w - samplePos.y);

    float dispSpread = lerp(0.045f, 0.072f, isCrystal) * saturate(effRefract) * stripDampen * smoothstep(0.6f, 2.5f, inward);
    float4 sG = D2DSampleInputAtOffset(0, offsetPx);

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

    // Pass-through veil + optional semantic primary tint + adaptive readability lift (suppressed in CrystalMode)
    float veilDensity = pow(saturate(1.0f - PassThrough), 1.35f);
    float adaptEnable = 1.0f - isCrystal;
    float smokedMode = (1.0f - IsLightUi) * (1.0f - IsVideoBackdrop) * saturate(ReadabilityLift) * adaptEnable;
    float3 baseVeilRgb = (IsLightUi > 0.5f)
        ? lerp(float3(0.97f, 0.985f, 1.0f), frostedShellRgb, isFrosted * 0.65f)
        : ((IsVideoBackdrop > 0.5f)
            ? float3(0.09f, 0.12f, 0.18f)
            : lerp(float3(0.12f, 0.15f, 0.22f), float3(0.055f, 0.075f, 0.115f), smokedMode));
    float tintWeight = saturate(semanticTint * AccentTintColor.a);
    float3 veilRgb = lerp(baseVeilRgb, AccentTintColor.rgb, tintWeight * 0.72f);
    float baseVeilAlpha = veilDensity * ((IsLightUi > 0.5f) ? 0.52f : ((IsVideoBackdrop > 0.5f) ? 0.40f : 0.46f));
    baseVeilAlpha = max(baseVeilAlpha, tintWeight * 0.34f);
    baseVeilAlpha = max(baseVeilAlpha, isFrosted * ((IsLightUi > 0.5f) ? 0.52f : 0.46f));

    float coreZone = smoothstep(0.25f, 0.85f, t);
    float lumBrightAdapt = (1.0f - IsLightUi) * saturate((luma - 0.34f) * 1.65f) * bgAlpha * adaptEnable;
    float videoAdaptGain = (IsVideoBackdrop > 0.5f) ? (saturate((luma - 0.68f) * 2.6f) * coreZone * 0.14f * adaptEnable) : 0.0f;
    float darkUiBrightGuard = (1.0f - IsLightUi) * (1.0f - IsVideoBackdrop) * lumBrightAdapt * 0.14f * saturate(PassThrough + 0.35f);
    float smokedBase = smokedMode * 0.34f;
    float lightTextFrost = IsLightUi * (1.0f - IsVideoBackdrop) * saturate(ReadabilityLift) * 0.28f * adaptEnable;
    float smokedBrightGuard = smokedMode * lumBrightAdapt * 0.28f;
    baseVeilAlpha = max(baseVeilAlpha, max(smokedBase, lightTextFrost));
    float lumaProtect = max(videoAdaptGain, max(smokedBrightGuard, darkUiBrightGuard));
    baseVeilAlpha = saturate(baseVeilAlpha + lumaProtect);

    float rimCaustic = saturate(TintLift) * rimCurve * lerp(0.10f, 0.22f, isCrystal) * saturate(effRefract);

    // Bidirectional diagonal interior meniscus sheen + Fresnel rim + radiant container-wide cursor/press light
    float sheenScale = saturate(Sheen) * matSmooth;
    float2 lightDir = float2(-0.70710678f, -0.70710678f);
    float rawDot = dot(outNormal, lightDir);
    float diagSpec = pow(abs(rawDot), lerp(1.55f, 1.25f, isCrystal));

    float edgeFadeIn = smoothstep(0.0f, 1.5f / dipScale, inward);
    float innerMeniscusGlow = edgeFadeIn * smoothstep(rimWidth * 0.70f, 0.8f / dipScale, inward) * oneMinusT;

    float2 dPtr = pos - PointerPos;
    float ptrDist2 = dot(dPtr, dPtr);
    float rimRadiate = HasPointer * saturate(1.0f - ptrDist2 / (85.0f * 85.0f));
    float specBoost = saturate(rimRadiate * 0.55f + interactivePulse * 0.75f);

    float specAlpha = sheenScale * (
        innerMeniscusGlow * (lerp(0.04f, 0.08f, isCrystal) + lerp(0.12f, 0.24f, isCrystal) * diagSpec + lerp(0.12f, 0.20f, isCrystal) * specBoost));

    float microRimBand = smoothstep(lerp(1.4f, 2.0f, isCrystal) / dipScale, 0.25f / dipScale, inward) * matSmooth;
    float crystalOppositeGlint = isCrystal * saturate(-rawDot - 0.15f) * 0.18f;
    float microTopLeftGlint = microRimBand * (lerp(0.05f, 0.12f, isCrystal) + lerp(0.10f, 0.22f, isCrystal) * saturate(rawDot) + crystalOppositeGlint);
    float microBottomRightShade = microRimBand * saturate(-rawDot - 0.12f) * ((IsLightUi > 0.5f) ? 0.12f : 0.22f) * (1.0f - isCrystal * 0.55f);

    float ptrGlow = (HasPointer * sheenScale * saturate(1.0f - ptrDist2 / (58.0f * 58.0f)) * lerp(0.16f, 0.30f, isCrystal)) +
                    (interactivePulse * lerp(0.12f, 0.20f, isCrystal));

    float highlightAlpha = saturate(specAlpha + ptrGlow + rimCaustic + microTopLeftGlint);
    float overlayAlpha = saturate(baseVeilAlpha + highlightAlpha * (1.0f - baseVeilAlpha));
    float3 specTint = lerp(float3(1.0f, 1.0f, 1.0f), AccentTintColor.rgb, tintWeight * 0.30f);
    float3 overlayRgb = lerp(veilRgb, specTint, saturate(highlightAlpha / max(overlayAlpha, 1e-4f)));

    float outAlpha = overlayAlpha + effectiveBgAlpha * (1.0f - overlayAlpha);
    float3 premulRgb = overlayRgb * overlayAlpha + effectiveBgRgb * effectiveBgAlpha * (1.0f - overlayAlpha);
    float shadowAlpha = microBottomRightShade * (1.0f - outAlpha * 0.35f);
    premulRgb = max(premulRgb - shadowAlpha * 0.28f, 0.0f);
    outAlpha = saturate(outAlpha + shadowAlpha * 0.45f);
    return float4(premulRgb, outAlpha) * shapeAlpha;
}
