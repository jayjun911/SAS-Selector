namespace SasSelector.Core.Models;

/// <summary>
/// Derives a dark UI tint from album artwork. Used for the phone deck's media bar background, the
/// mobile counterpart of the desktop rack's colour accent. Pure integer maths so it is unit tested.
/// </summary>
public static class MediaPalette
{
    /// <summary>Rack panel colour the tint is blended towards (keeps the bar dark and legible).</summary>
    private const int RackPanel = 0x0E1116;

    /// <summary>Hue buckets used to find the dominant colour family (12 x 30°).</summary>
    private const int Buckets = 12;

    /// <summary>
    /// Returns an opaque ARGB tint (e.g. <c>0xFF1B2027</c>), or <c>0</c> when the artwork has no
    /// usable colour (greyscale / near-black / near-white / empty) so callers can fall back.
    /// </summary>
    /// <param name="argbPixels">Pixels as 0xAARRGGBB (as returned by Android's Bitmap.GetPixels).</param>
    /// <param name="blendToDark">0 = raw dominant colour, 1 = rack panel colour.</param>
    public static int TintFromPixels(ReadOnlySpan<int> argbPixels, double blendToDark = 0.74)
    {
        if (argbPixels.Length == 0)
            return 0;

        blendToDark = double.IsNaN(blendToDark) ? 0.74 : Math.Clamp(blendToDark, 0, 1);

        Span<double> weight = stackalloc double[Buckets];
        Span<double> sumR = stackalloc double[Buckets];
        Span<double> sumG = stackalloc double[Buckets];
        Span<double> sumB = stackalloc double[Buckets];

        int usable = 0;
        for (int i = 0; i < argbPixels.Length; i++)
        {
            int pixel = argbPixels[i];
            int a = (pixel >> 24) & 0xFF;
            if (a < 128)
                continue;

            int r = (pixel >> 16) & 0xFF;
            int g = (pixel >> 8) & 0xFF;
            int b = pixel & 0xFF;

            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            int lum = (max + min) / 2;

            // Skip the flat background/foreground bands: they carry no "album colour".
            if (lum < 26 || lum > 232 || max - min < 24)
                continue;

            double saturation = max == 0 ? 0 : (double)(max - min) / max;
            if (saturation < 0.12)
                continue;

            double hue = Hue(r, g, b, max, min);
            int bucket = Math.Clamp((int)(hue / (360.0 / Buckets)), 0, Buckets - 1);

            // Saturation-weighted: vivid pixels dominate, muddy ones barely count.
            double w = saturation * saturation;
            weight[bucket] += w;
            sumR[bucket] += r * w;
            sumG[bucket] += g * w;
            sumB[bucket] += b * w;
            usable++;
        }

        // Not enough coloured pixels (greyscale art, logos, ...): let the caller keep the rack panel.
        if (usable < 12)
            return 0;

        int best = 0;
        for (int i = 1; i < Buckets; i++)
        {
            if (weight[i] > weight[best])
                best = i;
        }

        if (weight[best] <= 0)
            return 0;

        double r0 = sumR[best] / weight[best];
        double g0 = sumG[best] / weight[best];
        double b0 = sumB[best] / weight[best];

        int pr = (RackPanel >> 16) & 0xFF;
        int pg = (RackPanel >> 8) & 0xFF;
        int pb = RackPanel & 0xFF;

        int r1 = Blend(r0, pr, blendToDark);
        int g1 = Blend(g0, pg, blendToDark);
        int b1 = Blend(b0, pb, blendToDark);

        return unchecked((int)0xFF000000) | (r1 << 16) | (g1 << 8) | b1;
    }

    /// <summary>Convenience overload: raw BGRA/ARGB bytes from a decoded 32-bit bitmap little-endian
    /// (Android Bitmap.GetPixels writes ARGB ints, so this is rarely needed).</summary>
    public static int TintFromPixels(int width, int height, ReadOnlySpan<int> argbPixels) =>
        TintFromPixels(argbPixels);

    private static int Blend(double value, int target, double amount) =>
        (int)Math.Round(value * (1 - amount) + target * amount);

    /// <summary>Standard hue in degrees (0..360).</summary>
    private static double Hue(int r, int g, int b, int max, int min)
    {
        int delta = max - min;
        if (delta == 0)
            return 0;

        double hue;
        if (max == r)
            hue = 60.0 * (((g - b) / (double)delta) % 6);
        else if (max == g)
            hue = 60.0 * (((b - r) / (double)delta) + 2);
        else
            hue = 60.0 * (((r - g) / (double)delta) + 4);

        return hue < 0 ? hue + 360 : hue;
    }
}
