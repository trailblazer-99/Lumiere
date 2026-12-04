using System;

namespace LumiereMediaPlayer.Helpers;

public enum LiquidGlassStretchMode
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

public enum LiquidGlassVariant
{
    Regular,
    Clear,
    Identity,
    Acrylic
}

public readonly record struct VideoLayoutRect(double X, double Y, double Width, double Height);

/// <summary>
/// Pure mathematical geometry and Direct2D displacement-map generators for Liquid Glass refraction.
/// Decoupled from WinUI XAML types for direct headless unit testing.
/// </summary>
public static class LiquidGlassGeometry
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
    /// Polynomial smooth minimum for fluid Liquid Glass cluster bridging (matches GPU HLSL PolySmin).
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
        LiquidGlassStretchMode stretch)
    {
        if (hostWidth <= 0 || hostHeight <= 0)
        {
            return new VideoLayoutRect(0, 0, 0, 0);
        }

        if (videoWidth <= 0 || videoHeight <= 0 || stretch == LiquidGlassStretchMode.Fill)
        {
            return new VideoLayoutRect(0, 0, hostWidth, hostHeight);
        }

        if (stretch == LiquidGlassStretchMode.None)
        {
            double x = (hostWidth - videoWidth) * 0.5;
            double y = (hostHeight - videoHeight) * 0.5;
            return new VideoLayoutRect(x, y, videoWidth, videoHeight);
        }

        double scaleX = hostWidth / videoWidth;
        double scaleY = hostHeight / videoHeight;
        double scale = stretch == LiquidGlassStretchMode.UniformToFill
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
}
