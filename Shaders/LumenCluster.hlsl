#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_COMPLEX
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

#define MAX_SHAPES 10

// Canonical Lumière Lumen cluster shader (pure-zero Clear Lumen physics).
// Zero-blur native-resolution backdrop, convex squircle Snell's-law refraction (IOR 1.48)
// fused continuously across polynomial smin droplet bridges, dual-surface Fresnel + inner caustic,
// 5-tap rim chromatic dispersion, pointer-reactive light tilt, and per-droplet gel press impulse.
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

    float4 ShapeMeta0;
    float4 ShapeMeta1;
    float4 ShapeMeta2;
    float4 ShapeMeta3;
    float4 ShapeMeta4;
    float4 ShapeMeta5;
    float4 ShapeMeta6;
    float4 ShapeMeta7;
    float4 ShapeMeta8;
    float4 ShapeMeta9;

    float4 ClusterViewport;
    float4 BackdropBounds;
    float2 PointerPos;
    float  HasPointer;
    float  DpiScale;
    float  MaterializeProgress;
    float  IsLightUi;
    float  HdrWhiteScale;
    float  CrystalMode;
    float4 AccentTintColor;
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

float3 ToneMapSample(float3 straightRgb)
{
    if (HdrWhiteScale > 0.01f)
    {
        float3 normHdr = max(straightRgb / HdrWhiteScale, 0.0f);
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
        float3 s1 = sqrt(max(lin, 0.0f));
        float3 s2 = sqrt(s1);
        float3 s3 = sqrt(s2);
        float3 hi = 0.662002687f * s1 + 0.684122060f * s2 - 0.323583601f * s3 - 0.022541147f * lin;
        return lerp(lo, saturate(hi), step(0.0031308f, lin));
    }
    return saturate(straightRgb);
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

    float sd = 1e5f;
    float2 outNormal = float2(0.0f, -1.0f);
    float bestMinHalf = 20.0f;
    float2 bestVec = float2(0.0f, 0.0f);
    float bestDist = 1e5f;
    float accumTint = 0.0f;
    float accumPulse = 0.0f;
    float accumW = 0.0f;

    [loop]
    for (int i = 0; i < shapeCount; i++)
    {
        float active = step(0.5f, metas[i].w);
        if (active < 0.5f)
        {
            continue;
        }
        float2 center = rects[i].xy;
        float2 halfSize = max(rects[i].zw - aaInset, float2(2.0f, 2.0f));
        float adjRadius = max(metas[i].x - aaInset, 0.0f);
        float2 delta = pos - center;
        float maxAxisDist = max(abs(delta.x) - halfSize.x, abs(delta.y) - halfSize.y);
        if (maxAxisDist > max(bestDist + mergeK, 15.0f))
        {
            continue;
        }

        float di;
        float2 diGrad;
        EvalRoundRectGrad(delta, halfSize, adjRadius, di, diGrad);

        sd = PolySmin(di, sd, mergeK, diGrad, outNormal, outNormal);

        float proximityW = saturate(1.0f - max(di, 0.0f) * 0.07f);
        accumTint += metas[i].y * proximityW;
        accumPulse += metas[i].z * proximityW;
        accumW += proximityW;

        if (di < bestDist)
        {
            bestDist = di;
            bestVec = delta;
            bestMinHalf = min(halfSize.x, halfSize.y);
        }
    }

    outNormal = outNormal / max(length(outNormal), 1e-4f);
    float semanticTint = saturate(accumTint / max(accumW, 1e-4f));
    float pulse = saturate(accumPulse);

    float mat = saturate(MaterializeProgress);
    float shapeAlpha = smoothstep(0.65f, -0.65f, sd * dipScale) * saturate(mat * 3.5f);
    if (shapeAlpha <= 0.001f)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }
    float inward = max(0.0f, -sd);

    // Convex squircle height profile h(u) = (1 - (1 - u)^4)^(1/4) fused across smin bridges
    float bezelWidth = clamp(bestMinHalf * 0.56f, 10.0f, 30.0f);
    float u = saturate(inward / bezelWidth);
    float hairlineGuard = lerp(0.55f, 1.0f, saturate((bestMinHalf - 10.0f) / 10.0f));
    float cosI = 1.0f;
    float2 snellProj = float2(0.0f, 0.0f);
    if (u < 1.0f)
    {
        float rNorm = 1.0f - u;
        float r2 = rNorm * rNorm;
        float r4 = r2 * r2;
        float h = sqrt(sqrt(max(1.0f - r4, 1e-4f)));
        float slope = (r2 * rNorm) / max(h * h * h, 0.16f);

        float3 surfN = normalize(float3(outNormal * (slope * 0.76f * hairlineGuard), 1.0f));
        cosI = clamp(surfN.z, 0.0f, 1.0f);

        const float eta = 1.0f / 1.48f;
        float k = max(1.0f - eta * eta * (1.0f - cosI * cosI), 0.0f);
        float sqrtK = sqrt(k);
        float2 refrXY = (eta * cosI - sqrtK) * surfN.xy;
        float negRefrZ = max(eta + (sqrtK - eta * cosI) * cosI, 0.25f);
        snellProj = refrXY / negRefrZ;
    }

    float pulseBoost = 1.0f + 0.18f * pulse;
    float slabDip = clamp(bestMinHalf * 2.85f, 34.0f, 64.0f) * hairlineGuard * saturate(mat * 1.4f) * pulseBoost;
    float rimFoldBoost = 1.0f + 0.78f * smoothstep(0.45f, 0.0f, u);
    float2 domeCenterPull = bestVec * 0.044f * pulseBoost;
    float2 offsetDip = snellProj * (slabDip * rimFoldBoost) - domeCenterPull;

    float offsetLen = length(offsetDip);
    float maxAllowedDip = lerp(62.0f, 68.0f, pulse);
    if (offsetLen > maxAllowedDip)
    {
        offsetDip *= (maxAllowedDip / offsetLen);
        offsetLen = maxAllowedDip;
    }
    float2 offsetPx = offsetDip * dipScale;

    float2 samplePos = pos + offsetDip;
    float inBounds =
        smoothstep(-0.5f, 0.5f, samplePos.x - BackdropBounds.x) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.z - samplePos.x) *
        smoothstep(-0.5f, 0.5f, samplePos.y - BackdropBounds.y) *
        smoothstep(-0.5f, 0.5f, BackdropBounds.w - samplePos.y);

    float rimDispGate = (u < 1.0f) ? (1.0f - smoothstep(0.55f, 1.0f, u)) : 0.0f;
    float bendNorm = saturate(offsetLen / 18.0f);
    float dispSpread = 0.115f * pow(bendNorm, 1.15f) * smoothstep(0.35f, 2.0f, inward) * rimDispGate;
    float4 sC = D2DSampleInputAtOffset(0, offsetPx);
    float bgAlpha = clamp(sC.a * inBounds, 0.0f, 1.0f);
    float3 centerRgb = max(sC.rgb / max(sC.a, 1e-4f), 0.0f);
    float3 straightBg = centerRgb;
    if (dispSpread > 1e-4f)
    {
        float4 sRm = D2DSampleInputAtOffset(0, offsetPx * (1.0f + dispSpread));
        float4 sRh = D2DSampleInputAtOffset(0, offsetPx * (1.0f + dispSpread * 0.5f));
        float4 sBh = D2DSampleInputAtOffset(0, offsetPx * (1.0f - dispSpread * 0.5f));
        float4 sBm = D2DSampleInputAtOffset(0, offsetPx * (1.0f - dispSpread));
        float aMin = min(sC.a, min(min(sRm.a, sRh.a), min(sBh.a, sBm.a)));
        float3 rM = sRm.rgb / max(sRm.a, 1e-4f);
        float3 rH = sRh.rgb / max(sRh.a, 1e-4f);
        float3 bH = sBh.rgb / max(sBh.a, 1e-4f);
        float3 bM = sBm.rgb / max(sBm.a, 1e-4f);
        float3 dispRgb = float3(
            rM.r * 0.55f + rH.r * 0.35f + centerRgb.r * 0.10f,
            rH.g * 0.25f + centerRgb.g * 0.50f + bH.g * 0.25f,
            centerRgb.b * 0.10f + bH.b * 0.35f + bM.b * 0.55f);
        straightBg = lerp(centerRgb, max(dispRgb, 0.0f), smoothstep(0.25f, 0.90f, aMin));
    }
    straightBg = ToneMapSample(straightBg);

    float luma = dot(straightBg, float3(0.299f, 0.587f, 0.114f));
    float3 glassRgb = saturate(lerp(float3(luma, luma, luma), straightBg, 1.14f));

    // Pure transparent crystal droplets; subtle semantic accent tint strictly on Play/Pause
    float3 baseNeutral = (IsLightUi > 0.5f) ? float3(0.97f, 0.985f, 1.0f) : float3(0.06f, 0.07f, 0.10f);
    float3 tintBase = lerp(baseNeutral, AccentTintColor.rgb, saturate(semanticTint * AccentTintColor.a * 0.55f));
    float baseTintAlpha = 0.015f + (1.0f - saturate(luma * 1.4f)) * 0.015f + semanticTint * AccentTintColor.a * 0.14f;

    float2 keyDir = float2(-0.70710678f, -0.70710678f);
    if (HasPointer > 0.5f)
    {
        float2 vpHalf = max(ClusterViewport.xy * 0.5f, float2(1.0f, 1.0f));
        float2 ptrNorm = clamp((PointerPos - vpHalf) / vpHalf, -1.0f, 1.0f);
        float angleShift = clamp(ptrNorm.x * 0.22f - ptrNorm.y * 0.16f, -0.28f, 0.28f);
        float cs = cos(angleShift);
        float sn = sin(angleShift);
        keyDir = normalize(float2(keyDir.x * cs - keyDir.y * sn, keyDir.x * sn + keyDir.y * cs));
    }

    float bgPresence = (CrystalMode > 0.5f) ? 1.0f : smoothstep(0.05f, 0.55f, bgAlpha);
    float ndl = dot(outNormal, keyDir);
    float fresnel = 0.0f;
    float outerCrest = 0.0f;
    float innerCaustic = 0.0f;
    float innerThicknessShade = 0.0f;
    float keySpec = 0.0f;
    float oppBounce = 0.0f;
    float causticGlow = 0.0f;
    float crestGlint = 0.0f;
    float bottomShade = 0.0f;
    if (u < 1.0f)
    {
        fresnel = pow(saturate(1.0f - cosI), 3.1f) * mat;
        outerCrest = smoothstep(1.35f / dipScale, 0.18f / dipScale, inward);
        innerCaustic = smoothstep(0.05f, 0.12f, u) * (1.0f - smoothstep(0.12f, 0.28f, u)) * mat * bgPresence;
        innerThicknessShade = smoothstep(0.02f, 0.10f, u) * (1.0f - smoothstep(0.10f, 0.26f, u)) * ((IsLightUi > 0.5f) ? 0.068f : 0.088f) * bgPresence;

        keySpec = fresnel * (0.22f + 0.64f * pow(saturate(ndl), 2.10f)) * lerp(0.55f, 1.0f, bgPresence);
        oppBounce = fresnel * 0.30f * pow(saturate(-ndl), 2.00f) * lerp(0.48f, 1.0f, bgPresence);
        causticGlow = innerCaustic * (0.09f + 0.24f * pow(saturate(-ndl * 0.8f + 0.2f), 1.5f));
        crestGlint = outerCrest * (0.045f + 0.42f * pow(saturate(ndl), 2.10f) + 0.18f * pow(saturate(-ndl), 2.10f));
        bottomShade = outerCrest * saturate(-ndl - 0.15f) * ((IsLightUi > 0.5f) ? 0.22f : 0.18f) * lerp(0.32f, 1.0f, bgPresence);
    }
    float pulseGlow = pulse * (0.10f + 0.26f * fresnel + 0.18f * outerCrest);
    float rimGlint = saturate((keySpec + oppBounce) * 0.44f + causticGlow + crestGlint + pulseGlow);
    float vertNorm = saturate((pos.y / max(ClusterViewport.y, 1.0f)));
    float emptySheen = (1.0f - bgPresence) * lerp(0.028f, 0.008f, vertNorm);

    float overlayAlpha = saturate(baseTintAlpha + emptySheen + rimGlint * (1.0f - baseTintAlpha - emptySheen));
    float3 overlayRgb = lerp(tintBase, float3(1.0f, 1.0f, 1.0f), saturate(rimGlint / max(overlayAlpha, 1e-4f)));

    float outAlpha = overlayAlpha + bgAlpha * (1.0f - overlayAlpha);
    float3 premulRgb = overlayRgb * overlayAlpha + glassRgb * bgAlpha * (1.0f - overlayAlpha);
    float shadeAmt = saturate(innerThicknessShade + bottomShade * 0.40f);
    float bgShade = bgAlpha * shadeAmt;
    float liveShade = (1.0f - bgAlpha) * shadeAmt;
    premulRgb = max(premulRgb - bgShade * outAlpha, 0.0f) * (1.0f - liveShade);
    outAlpha = liveShade + outAlpha * (1.0f - liveShade);
    return float4(premulRgb, outAlpha) * shapeAlpha;
}
