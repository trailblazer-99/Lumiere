#define D2D_INPUT_COUNT 1
#define D2D_INPUT0_COMPLEX
#define D2D_REQUIRES_SCENE_POSITION

#include "d2d1effecthelpers.hlsli"

// Canonical Lumière Lumen shader (pure-zero Clear Lumen physics).
// Zero-blur native-resolution backdrop, G2 superellipse corners, convex squircle
// Snell's-law refraction (IOR 1.48), zero-wash crystal body, dual-surface Fresnel
// + inner meniscus caustic bounce, subtle 5-tap rim chromatic dispersion,
// scoped pointer-reactive light tilt, and gel press impulse.
cbuffer LumenParams : register(b0)
{
    float2 LensSize;
    float2 PointerPos;
    float4 CornerRadii;
    float4 BevelMask;
    float4 TintColor;
    float4 BackdropBounds;
    float MaterializeProgress;
    float IsLightUi;
    float HasPointer;
    float DpiScale;
    float InteractivePulse;
    float HdrWhiteScale;
    float CrystalMode;
    float LensPad;
};

void EvalSquircleBox4Grad(float2 p, float2 halfSize, float4 radii, out float sd, out float2 outNormal)
{
    float2 rightOrLeft = (p.x >= 0.0f) ? radii.yz : radii.xw;
    float cornerR = (p.y < 0.0f) ? rightOrLeft.x : rightOrLeft.y;
    float minHalf = min(halfSize.x, halfSize.y);
    cornerR = clamp(cornerR, 0.0f, minHalf);
    float2 q = abs(p) - halfSize + cornerR;
    float2 s = float2(p.x >= 0.0f ? 1.0f : -1.0f, p.y >= 0.0f ? 1.0f : -1.0f);
    if (max(q.x, q.y) > 0.0f)
    {
        float isCapsuleCorner = smoothstep(minHalf * 0.72f, minHalf * 0.96f, cornerR);
        float2 posQ = max(q, 1e-5f);
        if (isCapsuleCorner > 0.99f)
        {
            float lenQ = length(posQ);
            sd = lenQ - cornerR;
            outNormal = (posQ / max(lenQ, 1e-5f)) * s;
        }
        else
        {
            float pExp = lerp(3.4f, 2.0f, isCapsuleCorner);
            float norm = pow(pow(posQ.x, pExp) + pow(posQ.y, pExp), 1.0f / pExp);
            sd = norm - cornerR;
            float2 gradAbs = pow(posQ, pExp - 1.0f);
            outNormal = (gradAbs / max(length(gradAbs), 1e-5f)) * s;
        }
    }
    else
    {
        sd = max(q.x, q.y) - cornerR;
        outNormal = (q.x > q.y) ? float2(s.x, 0.0f) : float2(0.0f, s.y);
    }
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

    float2 safeSize = max(LensSize, float2(2.0f, 2.0f));
    float aaInset = min(0.60f / dipScale, min(safeSize.x, safeSize.y) * 0.25f);
    float2 halfSize = max(safeSize * 0.5f - aaInset, float2(1.0f, 1.0f));
    float4 adjRadii = max(CornerRadii - aaInset, 0.0f);
    float2 p = pos - safeSize * 0.5f;

    float sd;
    float2 outNormal;
    EvalSquircleBox4Grad(p, halfSize, adjRadii, sd, outNormal);

    float mat = saturate(MaterializeProgress);
    float shapeAlpha = smoothstep(0.65f, -0.65f, sd * dipScale) * saturate(mat * 3.5f);
    if (shapeAlpha <= 0.001f)
    {
        return float4(0.0f, 0.0f, 0.0f, 0.0f);
    }
    float inward = max(0.0f, -sd);

    float2 normPos = saturate(p / max(halfSize, float2(1.0f, 1.0f)) * 0.5f + 0.5f);
    float maskH = lerp(BevelMask.x, BevelMask.z, normPos.x);
    float maskV = lerp(BevelMask.y, BevelMask.w, normPos.y);
    float absNx = abs(outNormal.x);
    float absNy = abs(outNormal.y);
    float edgeWeight = saturate((absNx * maskH + absNy * maskV) / max(absNx + absNy, 1e-4f));

    // Convex squircle height profile h(u) = (1 - (1 - u)^4)^(1/4) with sleek Liquid Glass bevel width.
    // On thin elongated strips (e.g. ProgressCapsuleGlassHost ~30px tall), refine bevel/dip proportionally
    // so distant artwork edges never stretch or duplicate vertically across the scrubber.
    float minHalf = min(halfSize.x, halfSize.y);
    float maxHalf = max(halfSize.x, halfSize.y);
    float aspect = maxHalf / max(minHalf, 1.0f);
    float isTallPanel = saturate((minHalf - 52.0f) / 56.0f);
    float isThinStrip = smoothstep(3.5f, 8.0f, aspect) * (1.0f - saturate((minHalf - 16.0f) / 14.0f));
    float baseBevelWidth = clamp(lerp(minHalf * 0.56f, 30.0f, isTallPanel), 10.0f, 30.0f);
    float stripBevelWidth = clamp(minHalf * 0.52f, 9.0f, 13.0f);
    float bezelWidth = lerp(baseBevelWidth, stripBevelWidth, isThinStrip);
    float u = saturate(inward / bezelWidth);
    float hairlineGuard = lerp(0.55f, 1.0f, saturate((minHalf - 10.0f) / 10.0f));
    float cosI = 1.0f;
    float2 snellProj = float2(0.0f, 0.0f);
    if (u < 1.0f)
    {
        float rNorm = 1.0f - u;
        float r2 = rNorm * rNorm;
        float r4 = r2 * r2;
        float h = sqrt(sqrt(max(1.0f - r4, 1e-4f)));
        float slope = (r2 * rNorm) / max(h * h * h, 0.16f);

        float slopeStrength = lerp(0.76f, 0.58f, isThinStrip);
        float3 surfN = normalize(float3(outNormal * (slope * slopeStrength * edgeWeight * hairlineGuard), 1.0f));
        cosI = clamp(surfN.z, 0.0f, 1.0f);

        // Pure-zero Clear Lumen Snell's-law refraction (IOR 1.48 optical crown glass)
        const float eta = 1.0f / 1.48f;
        float k = max(1.0f - eta * eta * (1.0f - cosI * cosI), 0.0f);
        float sqrtK = sqrt(k);
        float2 refrXY = (eta * cosI - sqrtK) * surfN.xy;
        float negRefrZ = max(eta + (sqrtK - eta * cosI) * cosI, 0.25f);
        snellProj = refrXY / negRefrZ;
    }

    float pulse = saturate(InteractivePulse);
    float pulseBoost = 1.0f + 0.18f * pulse;
    float baseSlabDip = clamp(minHalf * 2.85f, 34.0f, 64.0f);
    float stripSlabDip = clamp(minHalf * 0.85f, 14.0f, 22.0f);
    float slabDip = lerp(baseSlabDip, stripSlabDip, isThinStrip) * hairlineGuard * saturate(mat * 1.4f) * pulseBoost;
    float rimFoldAmp = lerp(0.78f, 0.42f, isThinStrip);
    float rimFoldBoost = 1.0f + rimFoldAmp * smoothstep(0.45f, 0.0f, u) * edgeWeight;

    float circularFactor = 1.0f - saturate((aspect - 1.8f) / 1.8f);
    float2 domePullFactor = lerp(float2(0.008f, 0.028f), float2(0.044f, 0.044f), circularFactor) * (1.0f - isThinStrip * 0.78f);
    float2 domeCenterPull = p * domePullFactor * (1.0f - isTallPanel * 0.90f) * edgeWeight * pulseBoost;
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

    // 5-tap smooth optical chromatic dispersion gated strictly to the curved Snell rim (u < 1.0f)
    float rimDispGate = (u < 1.0f) ? (1.0f - smoothstep(0.55f, 1.0f, u)) : 0.0f;
    float bendNorm = saturate(offsetLen / 18.0f);
    float dispSpread = 0.115f * pow(bendNorm, 1.15f) * edgeWeight * smoothstep(0.35f, 2.0f, inward) * rimDispGate;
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

    // Pure transparent crystal body (zero milky or dark Acrylic wash); supports opt-in SemanticTintColor glass.
    float3 baseNeutral = (IsLightUi > 0.5f) ? float3(0.97f, 0.985f, 1.0f) : float3(0.06f, 0.07f, 0.10f);
    float tintA = saturate(TintColor.a);
    float3 tintBase = lerp(baseNeutral, TintColor.rgb, (tintA > 0.001f) ? 1.0f : 0.0f);
    float baseTintAlpha = 0.015f + (1.0f - saturate(luma * 1.4f)) * 0.015f + tintA * 0.30f;
    float3 opticalFilter = lerp(float3(1.0f, 1.0f, 1.0f), saturate(TintColor.rgb * 0.62f + 0.38f), tintA * 0.52f);
    glassRgb = saturate(glassRgb * opticalFilter);

    float2 keyDir = float2(-0.70710678f, -0.70710678f);
    if (HasPointer > 0.5f)
    {
        float2 ptrNorm = clamp((PointerPos - safeSize * 0.5f) / max(halfSize, float2(1.0f, 1.0f)), -1.0f, 1.0f);
        float angleShift = clamp(ptrNorm.x * 0.22f - ptrNorm.y * 0.16f, -0.28f, 0.28f);
        float cs = cos(angleShift);
        float sn = sin(angleShift);
        keyDir = normalize(float2(keyDir.x * cs - keyDir.y * sn, keyDir.x * sn + keyDir.y * cs));
    }

    // Dual-surface optical bevel depth scaled by bgPresence:
    // - Real backdrop (Desktop / Live Desktop / Video): pure-zero crystal Snell optics, jewel Fresnel crest & inner caustic.
    // - Empty backdrop (Acrylic default): crisp thin directional specular glass arc + whisper vertical sheen, zero hollow moat.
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
        fresnel = pow(saturate(1.0f - cosI), 3.1f) * edgeWeight * mat;
        outerCrest = smoothstep(1.35f / dipScale, 0.18f / dipScale, inward) * edgeWeight;
        innerCaustic = smoothstep(0.05f, 0.12f, u) * (1.0f - smoothstep(0.12f, 0.28f, u)) * edgeWeight * mat * bgPresence;
        innerThicknessShade = smoothstep(0.02f, 0.10f, u) * (1.0f - smoothstep(0.10f, 0.26f, u)) * ((IsLightUi > 0.5f) ? 0.068f : 0.088f) * edgeWeight * bgPresence;

        keySpec = fresnel * (0.22f + 0.64f * pow(saturate(ndl), 2.10f)) * lerp(0.55f, 1.0f, bgPresence);
        oppBounce = fresnel * 0.30f * pow(saturate(-ndl), 2.00f) * lerp(0.48f, 1.0f, bgPresence);
        causticGlow = innerCaustic * (0.09f + 0.24f * pow(saturate(-ndl * 0.8f + 0.2f), 1.5f));
        crestGlint = outerCrest * (0.045f + 0.42f * pow(saturate(ndl), 2.10f) + 0.18f * pow(saturate(-ndl), 2.10f));
        bottomShade = outerCrest * saturate(-ndl - 0.15f) * ((IsLightUi > 0.5f) ? 0.22f : 0.18f) * lerp(0.32f, 1.0f, bgPresence);
    }
    float pulseGlow = pulse * (0.10f + 0.26f * fresnel + 0.18f * outerCrest);
    float rimGlint = saturate((keySpec + oppBounce) * 0.44f + causticGlow + crestGlint + pulseGlow);

    float emptySheen = (1.0f - bgPresence) * lerp(0.028f, 0.008f, saturate(normPos.y));

    float3 specColor = lerp(float3(1.0f, 1.0f, 1.0f), lerp(float3(1.0f, 1.0f, 1.0f), TintColor.rgb, 0.36f), tintA);
    float overlayAlpha = saturate(baseTintAlpha + emptySheen + rimGlint * (1.0f - baseTintAlpha - emptySheen));
    float3 overlayRgb = lerp(tintBase, specColor, saturate(rimGlint / max(overlayAlpha, 1e-4f)));

    float outAlpha = overlayAlpha + bgAlpha * (1.0f - overlayAlpha);
    float3 premulRgb = overlayRgb * overlayAlpha + glassRgb * bgAlpha * (1.0f - overlayAlpha);
    float shadeAmt = saturate(innerThicknessShade + bottomShade * 0.40f);
    float bgShade = bgAlpha * shadeAmt;
    float liveShade = (1.0f - bgAlpha) * shadeAmt;
    premulRgb = max(premulRgb - bgShade * outAlpha, 0.0f) * (1.0f - liveShade);
    outAlpha = liveShade + outAlpha * (1.0f - liveShade);
    return float4(premulRgb, outAlpha) * shapeAlpha;
}
