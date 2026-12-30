using System;

namespace LumiereMediaPlayer.Helpers;

public enum LumenStretchMode
{
    None,
    Fill,
    Uniform,
    UniformToFill
}

[Flags]
public enum LensBevelEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    All = Left | Top | Right | Bottom,
    TopOnly = Top,
    OptionARail = Top | Right | Bottom
}

public enum LumenVariant
{
    Regular,
    Clear,
    Identity,
    Acrylic
}

public enum MediaQueueOverlayKind
{
    None = 0,
    TvShowEpisodes = 1,
    VideoFolderQueue = 2,
    FilmCollection = 3
}

public enum TransportIndicatorRole
{
    Standalone,
    CapsuleStart,
    CapsuleMiddle,
    CapsuleEnd,
    Hero,
    MetadataCard
}

public readonly record struct AdaptiveIndicatorLayout(
    double Width,
    double Height,
    double TopLeftRadius,
    double TopRightRadius,
    double BottomRightRadius,
    double BottomLeftRadius);

public readonly record struct VideoLayoutRect(double X, double Y, double Width, double Height);

/// <summary>
/// Pure mathematical geometry and Direct2D displacement-map generators for Lumen refraction.
/// Decoupled from WinUI XAML types for direct headless unit testing.
/// </summary>
public static class LumenGeometry
{
    /// <summary>
    /// Computes concentric inner corner radius aligned to parent curvature (equivalent to .containerConcentric).
    /// </summary>
    public static double ComputeConcentricRadius(double outerRadius, double inset)
    {
        if (outerRadius <= 0.0)
        {
            return 0.0;
        }
        return Math.Max(2.0, outerRadius - Math.Max(0.0, inset));
    }

    /// <summary>
    /// Computes shape- and space-aware hover/click indicator dimensions and per-corner radii
    /// so capsule ends hug their parent curvature concentrically and wide/compound controls
    /// elongate naturally into surrounding space rather than forcing rigid squares or circles.
    /// Fullscreen Lumen strictly preserves circular/stadium-oval geometry.
    /// </summary>
    public static AdaptiveIndicatorLayout ComputeAdaptiveIndicatorLayout(
        double buttonWidth,
        double buttonHeight,
        double contentWidth,
        double contentHeight,
        double spacingBefore,
        double spacingAfter,
        double outerCapsuleRadius,
        double outerCapsulePadding,
        TransportIndicatorRole role,
        bool isFullscreenLumen)
    {
        double safeW = Math.Max(24.0, double.IsFinite(buttonWidth) ? buttonWidth : 36.0);
        double safeH = Math.Max(24.0, double.IsFinite(buttonHeight) ? buttonHeight : 36.0);
        double safeContentW = Math.Max(1.0, double.IsFinite(contentWidth) && contentWidth > 0 ? contentWidth : safeW * 0.45);
        double safeContentH = Math.Max(1.0, double.IsFinite(contentHeight) && contentHeight > 0 ? contentHeight : safeH * 0.45);
        double pad = Math.Max(0.0, double.IsFinite(outerCapsulePadding) ? outerCapsulePadding : 0.0);
        double gapBefore = Math.Max(0.0, double.IsFinite(spacingBefore) ? spacingBefore : 0.0);
        double gapAfter = Math.Max(0.0, double.IsFinite(spacingAfter) ? spacingAfter : 0.0);

        if (role == TransportIndicatorRole.MetadataCard)
        {
            double cardR = isFullscreenLumen
                ? safeH * 0.5
                : ComputeConcentricRadius(outerCapsuleRadius > 0 ? outerCapsuleRadius : 16.0, pad);
            cardR = Math.Min(cardR, Math.Min(safeW, safeH) * 0.5);
            return new AdaptiveIndicatorLayout(safeW, safeH, cardR, cardR, cardR, cardR);
        }

        if (isFullscreenLumen)
        {
            // Keep fullscreen dock indicators strictly circular and concentrically inset inside
            // LumenCluster.cso's physical-pixel Fresnel rim so hover fills never collide with the bezel.
            double inset = role == TransportIndicatorRole.Hero ? 3.0 : 2.5;
            double diameter = Math.Max(26.0, Math.Min(safeW, safeH) - inset * 2.0);
            double ovalR = diameter * 0.5;
            return new AdaptiveIndicatorLayout(diameter, diameter, ovalR, ovalR, ovalR, ovalR);
        }

        if (role == TransportIndicatorRole.Hero)
        {
            double hw = Math.Max(36.0, safeW - 2.0);
            double hh = Math.Max(36.0, safeH - 2.0);
            double heroR = Math.Clamp(Math.Round(Math.Min(hw, hh) * 0.30, 1), 11.0, 16.0);
            heroR = Math.Min(heroR, Math.Min(hw, hh) * 0.5);
            return new AdaptiveIndicatorLayout(hw, hh, heroR, heroR, heroR, heroR);
        }

        // Windowed Lumen: hug vertical capsule space comfortably, elongate subtly for wide/compound icons,
        // and apply asymmetric concentric radii at capsule start/end boundaries.
        double targetH = Math.Max(28.0, safeH - 2.0);
        double targetW = Math.Max(30.0, safeW - 2.0);

        double contentAspect = safeContentW / safeContentH;
        if (contentAspect > 1.12)
        {
            double availPerSide = (role == TransportIndicatorRole.CapsuleStart)
                ? Math.Min(4.0, gapAfter * 0.38)
                : (role == TransportIndicatorRole.CapsuleEnd)
                    ? Math.Min(4.0, gapBefore * 0.38)
                    : Math.Min(gapBefore, gapAfter) * 0.38;
            double desiredExtra = Math.Clamp((safeContentW - safeContentH) * 0.90 + (contentAspect - 1.12) * 8.0, 2.0, 10.0);
            targetW += Math.Min(desiredExtra, Math.Max(0.0, availPerSide * 2.0));
        }

        double maxRadius = Math.Min(targetW, targetH) * 0.5;
        double outerR = outerCapsuleRadius > 0
            ? Math.Min(maxRadius, ComputeConcentricRadius(outerCapsuleRadius, pad))
            : Math.Min(maxRadius, Math.Clamp(Math.Round(Math.Min(targetW, targetH) * 0.30, 1), 8.0, 14.0));
        double innerR = Math.Min(maxRadius, Math.Clamp(Math.Round(Math.Min(targetW, targetH) * 0.27, 1), 8.0, 11.0));

        return role switch
        {
            TransportIndicatorRole.CapsuleStart => new AdaptiveIndicatorLayout(targetW, targetH, outerR, innerR, innerR, outerR),
            TransportIndicatorRole.CapsuleEnd => new AdaptiveIndicatorLayout(targetW, targetH, innerR, outerR, outerR, innerR),
            TransportIndicatorRole.Standalone => new AdaptiveIndicatorLayout(targetW, targetH, outerR, outerR, outerR, outerR),
            _ => new AdaptiveIndicatorLayout(targetW, targetH, innerR, innerR, innerR, innerR)
        };
    }

    /// <summary>
    /// Polynomial smooth minimum for fluid Lumen cluster bridging (matches GPU HLSL PolySmin).
    /// </summary>
    public static float SmoothMin(float a, float b, float k)
    {
        if (k <= 0.0001f)
        {
            return MathF.Min(a, b);
        }
        float h = Math.Clamp(0.5f + 0.5f * (b - a) / k, 0.0f, 1.0f);
        return (b + (a - b) * h) - (k * h * (1.0f - h));
    }
    public static VideoLayoutRect ComputeVideoRenderRect(
        double hostWidth,
        double hostHeight,
        double videoWidth,
        double videoHeight,
        LumenStretchMode stretch)
    {
        if (hostWidth <= 0 || hostHeight <= 0)
        {
            return new VideoLayoutRect(0, 0, 0, 0);
        }

        if (videoWidth <= 0 || videoHeight <= 0 || stretch == LumenStretchMode.Fill)
        {
            return new VideoLayoutRect(0, 0, hostWidth, hostHeight);
        }

        if (stretch == LumenStretchMode.None)
        {
            double x = (hostWidth - videoWidth) * 0.5;
            double y = (hostHeight - videoHeight) * 0.5;
            return new VideoLayoutRect(x, y, videoWidth, videoHeight);
        }

        double scaleX = hostWidth / videoWidth;
        double scaleY = hostHeight / videoHeight;
        double scale = stretch == LumenStretchMode.UniformToFill
            ? Math.Max(scaleX, scaleY)
            : Math.Min(scaleX, scaleY);

        double drawW = videoWidth * scale;
        double drawH = videoHeight * scale;
        double offsetX = (hostWidth - drawW) * 0.5;
        double offsetY = (hostHeight - drawH) * 0.5;
        return new VideoLayoutRect(offsetX, offsetY, drawW, drawH);
    }

    /// <summary>
    /// Generates a 2-channel Direct2D displacement map (Red = X, Green = Y, 128 = neutral)
    /// encoding Snell's-law curved rim refraction and subtle convex lens curvature.
    /// </summary>
    public static byte[] GenerateDisplacementMapBytes(int width, int height, float cornerRadius, bool topEdgeOnly) =>
        GenerateDisplacementMapBytes(width, height, cornerRadius, topEdgeOnly ? LensBevelEdges.TopOnly : LensBevelEdges.All);

    /// <summary>
    /// Generates an edge-aware, aspect-proportional 2-channel Direct2D displacement map with ordered
    /// Bayer dithering to prevent narrow-rail folding, left-edge clamp smear, and 8-bit gradient banding.
    /// </summary>
    public static byte[] GenerateDisplacementMapBytes(int width, int height, float cornerRadius, LensBevelEdges activeEdges) =>
        GenerateDisplacementMapBytes(width, height, cornerRadius, cornerRadius, cornerRadius, cornerRadius, activeEdges);

    /// <summary>
    /// Generates a 2-channel Direct2D displacement map supporting independent asymmetric corner radii.
    /// </summary>
    public static byte[] GenerateDisplacementMapBytes(
        int width,
        int height,
        float topLeftRadius,
        float topRightRadius,
        float bottomRightRadius,
        float bottomLeftRadius,
        LensBevelEdges activeEdges)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        byte[] bgra = new byte[width * height * 4];
        FillDisplacementMapBytes(
            bgra,
            width,
            height,
            topLeftRadius,
            topRightRadius,
            bottomRightRadius,
            bottomLeftRadius,
            activeEdges);
        return bgra;
    }

    /// <summary>
    /// Fills a caller-provided BGRA buffer (e.g. from ArrayPool) with a 2-channel Direct2D displacement map
    /// using independent per-corner radii to avoid LOH allocations during continuous resizes.
    /// </summary>
    public static void FillDisplacementMapBytes(
        Span<byte> bgra,
        int width,
        int height,
        float topLeftRadius,
        float topRightRadius,
        float bottomRightRadius,
        float bottomLeftRadius,
        LensBevelEdges activeEdges)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        float halfW = width * 0.5f;
        float halfH = height * 0.5f;
        float minHalf = MathF.Min(halfW, halfH);
        float tl = Math.Clamp(topLeftRadius, 0f, minHalf);
        float tr = Math.Clamp(topRightRadius, 0f, minHalf);
        float br = Math.Clamp(bottomRightRadius, 0f, minHalf);
        float bl = Math.Clamp(bottomLeftRadius, 0f, minHalf);
        float bevel = Math.Clamp(minHalf * 0.35f, 2.0f, 22.0f);
        float centerScale = Math.Clamp(minHalf / 48f, 0.15f, 1.0f);
        bool topEdgeOnly = activeEdges == LensBevelEdges.TopOnly;

        for (int y = 0; y < height; y++)
        {
            float py = y + 0.5f - halfH;
            for (int x = 0; x < width; x++)
            {
                float dx = 0f;
                float dy = 0f;

                if (topEdgeOnly)
                {
                    float distFromTop = y + 0.5f;
                    if (distFromTop < bevel && bevel > 0.01f)
                    {
                        float edgeT = 1.0f - (distFromTop / bevel);
                        float slope = MathF.Pow(Math.Clamp(edgeT, 0f, 1f), 1.65f);
                        dy = slope * 0.90f;
                    }
                }
                else
                {
                    float px = x + 0.5f - halfW;
                    float d = SdRoundBox(px, py, halfW, halfH, tl, tr, br, bl);

                    // Attenuated convex center lens magnification so narrow rails stay crisp
                    dx = -px / MathF.Max(halfW, 1f) * 0.055f * centerScale;
                    dy = -py / MathF.Max(halfH, 1f) * 0.055f * centerScale;

                    if (d > -bevel && bevel > 0.01f)
                    {
                        float dRight = SdRoundBox(px + 1f, py, halfW, halfH, tl, tr, br, bl);
                        float dLeft = SdRoundBox(px - 1f, py, halfW, halfH, tl, tr, br, bl);
                        float dDown = SdRoundBox(px, py + 1f, halfW, halfH, tl, tr, br, bl);
                        float dUp = SdRoundBox(px, py - 1f, halfW, halfH, tl, tr, br, bl);
                        float gx = dRight - dLeft;
                        float gy = dDown - dUp;
                        float len = MathF.Sqrt(gx * gx + gy * gy);
                        if (len > 0.0005f)
                        {
                            float nx = gx / len;
                            float ny = gy / len;

                            // Zero normal components pointing across docked edges (e.g., flat left x=0 on Option A rail)
                            if ((activeEdges & LensBevelEdges.Left) == 0 && nx < 0f) nx = 0f;
                            if ((activeEdges & LensBevelEdges.Right) == 0 && nx > 0f) nx = 0f;
                            if ((activeEdges & LensBevelEdges.Top) == 0 && ny < 0f) ny = 0f;
                            if ((activeEdges & LensBevelEdges.Bottom) == 0 && ny > 0f) ny = 0f;

                            if (MathF.Abs(nx) > 0.001f || MathF.Abs(ny) > 0.001f)
                            {
                                float t = Math.Clamp((d + bevel) / bevel, 0f, 1f);
                                float smooth = t * t * (3f - 2f * t);
                                float slope = MathF.Pow(smooth, 1.6f);
                                dx -= nx * slope * 0.90f;
                                dy -= ny * slope * 0.90f;
                            }
                        }
                    }
                }

                // True 4-level 2x2 Bayer ordered dither applied only on active refraction slopes
                int bayerIdx = ((x & 1) << 1) | ((x ^ y) & 1);
                float dither = (bayerIdx - 1.5f) * 0.33f;
                float ditherX = MathF.Abs(dx) > 0.001f ? dither : 0f;
                float ditherY = MathF.Abs(dy) > 0.001f ? dither : 0f;
                byte red = (byte)Math.Clamp((int)MathF.Round(128f + Math.Clamp(dx, -1f, 1f) * 127f + ditherX), 0, 255);
                byte green = (byte)Math.Clamp((int)MathF.Round(128f + Math.Clamp(dy, -1f, 1f) * 127f + ditherY), 0, 255);

                int idx = (y * width + x) * 4;
                bgra[idx] = 128;       // B (unused)
                bgra[idx + 1] = green; // G -> Y channel
                bgra[idx + 2] = red;   // R -> X channel
                bgra[idx + 3] = 255;   // A
            }
        }
    }

    private static float SdRoundBox(float px, float py, float bx, float by, float tl, float tr, float br, float bl)
    {
        float r = (px < 0f) ? (py < 0f ? tl : bl) : (py < 0f ? tr : br);
        float qx = MathF.Abs(px) - bx + r;
        float qy = MathF.Abs(py) - by + r;
        float ox = MathF.Max(qx, 0f);
        float oy = MathF.Max(qy, 0f);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
    }

    /// <summary>
    /// Returns true if a surface at <paramref name="originX"/>, <paramref name="originY"/> with size
    /// (<paramref name="targetW"/>, <paramref name="targetH"/>) intersects the source rectangle expanded by <paramref name="margin"/>.
    /// </summary>
    public static bool IsRectOverlapping(
        double rectLeft,
        double rectTop,
        double rectWidth,
        double rectHeight,
        double originX,
        double originY,
        double targetW,
        double targetH,
        double margin) =>
        rectWidth > 1 && rectHeight > 1 &&
        (rectLeft + rectWidth) > originX - margin &&
        rectLeft < originX + targetW + margin &&
        (rectTop + rectHeight) > originY - margin &&
        rectTop < originY + targetH + margin;

    /// <summary>
    /// Returns the UI snapshot capture scale factor: half-resolution during active scroll
    /// momentum to cut RenderTargetBitmap/readback traffic ~4x+, full resolution when settled.
    /// </summary>
    public static double ComputeScrollCaptureScale(bool isInteractionActive, double baseScale)
    {
        double safeBase = double.IsFinite(baseScale) && baseScale > 0.0 ? baseScale : 1.0;
        return isInteractionActive ? Math.Clamp(safeBase * 0.5, 0.25, 0.5) : safeBase;
    }

    /// <summary>
    /// Returns an adaptive UI snapshot capture scale factor during active scrolling based on
    /// rolling capture latency so capable GPUs stay crisp (1.0x / 0.75x) with minimal settle pop
    /// while heavier pages gracefully step down to 0.50x.
    /// </summary>
    public static double ComputeAdaptiveScrollCaptureScale(bool isInteractionActive, double baseScale, double avgCaptureMs)
    {
        double safeBase = double.IsFinite(baseScale) && baseScale > 0.0 ? baseScale : 1.0;
        if (!isInteractionActive)
        {
            return safeBase;
        }
        if (double.IsFinite(avgCaptureMs) && avgCaptureMs > 0.0)
        {
            if (avgCaptureMs <= 14.0)
            {
                return safeBase;
            }
            if (avgCaptureMs <= 24.0)
            {
                return Math.Clamp(safeBase * 0.75, 0.5, safeBase);
            }
        }
        return Math.Clamp(safeBase * 0.5, 0.25, 0.5);
    }

    /// <summary>
    /// Bounds live scroll-offset translation of a stale snapshot so brisk flicks keep the
    /// glass populated instead of blanking out or shifting entirely off-viewport.
    /// </summary>
    public static double ClampLiveScrollDelta(double rawDelta, double maxAbsShift = 180.0)
    {
        if (!double.IsFinite(rawDelta))
        {
            return 0.0;
        }
        double limit = double.IsFinite(maxAbsShift) && maxAbsShift > 0.0 ? maxAbsShift : 180.0;
        return Math.Clamp(rawDelta, -limit, limit);
    }

    /// <summary>
    /// Returns true only when BOTH the minimum frame interval has elapsed AND the pointer
    /// moved far enough to visibly alter specular tilt lighting.
    /// </summary>
    public static bool ShouldAllowPointerMoveInvalidate(
        float dx,
        float dy,
        long elapsedMs,
        float minDistanceSq = 2.25f,
        long minIntervalMs = 16) =>
        elapsedMs >= minIntervalMs && (dx * dx + dy * dy) >= minDistanceSq;

    /// <summary>
    /// Defers windowed Light-mode ink luminance readbacks until scrolling settles so synchronous
    /// GetPixelBytes() readbacks never flush the GPU pipeline on the UI thread mid-scroll.
    /// </summary>
    public static bool ShouldSampleTransportInk(
        long currentRawVersion,
        long lastSampledRawVersion,
        bool isInteractionActive,
        long elapsedSinceLastSampleMs,
        long activeDebounceMs = 180)
    {
        _ = elapsedSinceLastSampleMs;
        _ = activeDebounceMs;
        if (currentRawVersion <= 0 || currentRawVersion == lastSampledRawVersion)
        {
            return false;
        }
        return !isInteractionActive;
    }

    /// <summary>
    /// Adaptive idle backoff for DXGI Desktop Duplication polling: runs at 30 Hz steady
    /// (16 ms / 60 Hz only during active drag/foreground move), then steps down when static.
    /// </summary>
    public static int ComputeLiveDesktopPollIntervalMs(int consecutiveTimeouts, bool isActiveDrag = false)
    {
        if (isActiveDrag && consecutiveTimeouts <= 2) return 16;
        if (consecutiveTimeouts <= 5) return 33;
        if (consecutiveTimeouts <= 11) return 66;
        return 100;
    }

    /// <summary>
    /// Computes a tight Direct2D shader MaxSamplerOffset matching Lumen.hlsl refraction bounds.
    /// Thin horizontal strips (e.g. scrubber bar) bend far less than tall cards/capsules,
    /// avoiding oversized Direct2D intermediate tile overdraw without clipping rims.
    /// </summary>
    public static int ComputeMaxSamplerOffsetPx(
        float lensWidth,
        float lensHeight,
        float dipScale,
        float interactivePulse,
        int gpuSamplerCap)
    {
        float safeW = MathF.Max(2f, float.IsFinite(lensWidth) ? lensWidth : 2f);
        float safeH = MathF.Max(2f, float.IsFinite(lensHeight) ? lensHeight : 2f);
        float safeDpi = MathF.Max(0.5f, float.IsFinite(dipScale) ? dipScale : 1f);
        float pulse = Math.Clamp(float.IsFinite(interactivePulse) ? interactivePulse : 0f, 0f, 1f);
        int cap = Math.Max(8, gpuSamplerCap);

        float halfMin = MathF.Max(1f, MathF.Min(safeW, safeH) * 0.5f);
        float halfMax = MathF.Max(1f, MathF.Max(safeW, safeH) * 0.5f);
        float aspect = halfMax / halfMin;

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        float isThinStrip = SmoothStep(3.5f, 8.0f, aspect) * (1f - Math.Clamp((halfMin - 16f) / 14f, 0f, 1f));
        float baseMaxDip = 62f + 6f * pulse;
        float stripMaxDip = Math.Clamp(halfMin * 0.85f, 14f, 22f) * 1.45f * (1f + 0.18f * pulse);
        float expectedMaxDip = baseMaxDip + (stripMaxDip - baseMaxDip) * isThinStrip;
        return Math.Clamp((int)MathF.Ceiling(expectedMaxDip * safeDpi * 1.06f) + 6, 8, cap);
    }

    /// <summary>
    /// Computes a tight Direct2D shader MaxSamplerOffset for a LumenContainerCanvas cluster
    /// based on the tallest active slot and whether any press pulse is active.
    /// </summary>
    public static int ComputeClusterMaxSamplerOffsetPx(
        float maxSlotHalfMinDip,
        bool anyPulseActive,
        float dipScale,
        int gpuSamplerCap)
    {
        float safeHalfMin = MathF.Max(2f, float.IsFinite(maxSlotHalfMinDip) ? maxSlotHalfMinDip : 2f);
        float safeDpi = MathF.Max(0.5f, float.IsFinite(dipScale) ? dipScale : 1f);
        int cap = Math.Max(8, gpuSamplerCap);
        float pulseBoost = anyPulseActive ? 1.18f : 1.0f;
        float maxAllowedDip = anyPulseActive ? 68f : 62f;
        float slabDip = Math.Clamp(safeHalfMin * 2.85f, 34f, 64f) * pulseBoost;
        float expectedDip = MathF.Min(maxAllowedDip, slabDip * 1.06f);
        return Math.Clamp((int)MathF.Ceiling(expectedDip * safeDpi) + 6, 8, cap);
    }

    /// <summary>
    /// Classifies whether the queue overlay should present as a TV Show Episode Picker,
    /// a Film Collection (duology / trilogy / saga), a multi-video folder/playlist queue,
    /// or stay hidden (standalone film or single normal video).
    /// </summary>
    public static MediaQueueOverlayKind ResolveMediaQueueOverlayKind(
        bool isCurrentVideo,
        bool isCurrentSeriesItem,
        bool hasMultipleVideosInQueue) =>
        ClassifyMediaQueueOverlay(
            isCurrentVideo,
            isCurrentSeriesItem,
            hasFilmCollectionPeers: false,
            hasMultipleVideosInQueue);

    /// <summary>
    /// Full smart classifier differentiating TV shows, film collections (duology/trilogy/saga),
    /// explicit multi-video queues/folder playlists, and standalone films.
    /// </summary>
    public static MediaQueueOverlayKind ClassifyMediaQueueOverlay(
        bool isCurrentVideo,
        bool isCurrentSeriesItem,
        bool hasFilmCollectionPeers,
        bool hasMultipleVideosInQueue)
    {
        if (!isCurrentVideo)
        {
            return MediaQueueOverlayKind.None;
        }
        if (isCurrentSeriesItem)
        {
            return MediaQueueOverlayKind.TvShowEpisodes;
        }
        if (hasFilmCollectionPeers)
        {
            return MediaQueueOverlayKind.FilmCollection;
        }
        return hasMultipleVideosInQueue
            ? MediaQueueOverlayKind.VideoFolderQueue
            : MediaQueueOverlayKind.None;
    }

    /// <summary>
    /// Returns the concise badge label for a classified queue overlay.
    /// </summary>
    public static string ResolveQueueKindBadge(MediaQueueOverlayKind kind, int itemCount, bool areFromSameFolder = false) =>
        kind switch
        {
            MediaQueueOverlayKind.TvShowEpisodes => "EPISODES",
            MediaQueueOverlayKind.FilmCollection => itemCount switch
            {
                2 => "DUOLOGY",
                3 => "TRILOGY",
                >= 4 => "COLLECTION",
                _ => "COLLECTION"
            },
            MediaQueueOverlayKind.VideoFolderQueue => areFromSameFolder ? "FOLDER QUEUE" : "QUEUE",
            _ => string.Empty
        };

    /// <summary>
    /// Computes a content-fitted centered max width for the queue overlay drawer so 1–2 items
    /// never stretch a vast empty glass strip across the video viewport.
    /// </summary>
    public static double ComputeQueueDrawerMaxWidth(int itemCount, double viewportWidth)
    {
        double safeViewport = double.IsFinite(viewportWidth) && viewportWidth > 320.0 ? viewportWidth : 1280.0;
        double maxAllowed = Math.Max(420.0, Math.Min(safeViewport - 32.0, 1180.0));
        double desired = itemCount switch
        {
            <= 1 => 560.0,
            2 => 680.0,
            3 => 900.0,
            _ => maxAllowed
        };
        return Math.Min(desired, maxAllowed);
    }
}
