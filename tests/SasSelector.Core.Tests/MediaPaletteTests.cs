using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

/// <summary>Covers the artwork tint used for the phone deck's media bar background.</summary>
public sealed class MediaPaletteTests
{
    private static int[] Fill(int count, int r, int g, int b)
    {
        var pixels = new int[count];
        for (int i = 0; i < count; i++)
            pixels[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
        return pixels;
    }

    [Fact]
    public void BlueArtwork_YieldsABlueLeaningDarkTint()
    {
        int tint = MediaPalette.TintFromPixels(Fill(400, 30, 70, 200));

        Assert.NotEqual(0, tint);
        int r = (tint >> 16) & 0xFF;
        int g = (tint >> 8) & 0xFF;
        int b = tint & 0xFF;

        Assert.True(b > r, $"expected blue dominant, got r={r} b={b}");
        Assert.True(b < 110, $"tint must stay dark for legibility, got b={b}");
    }

    [Fact]
    public void GreyscaleArtwork_FallsBackToTheRackPanel()
    {
        Assert.Equal(0, MediaPalette.TintFromPixels(Fill(400, 128, 128, 128)));
        Assert.Equal(0, MediaPalette.TintFromPixels(Fill(400, 12, 12, 12)));
        Assert.Equal(0, MediaPalette.TintFromPixels(Fill(400, 250, 250, 250)));
    }

    [Fact]
    public void EmptyOrTinyInput_ReturnsZero()
    {
        Assert.Equal(0, MediaPalette.TintFromPixels(ReadOnlySpan<int>.Empty));
        Assert.Equal(0, MediaPalette.TintFromPixels(Fill(4, 220, 40, 40)));
    }

    [Fact]
    public void TransparentPixelsAreIgnored()
    {
        var pixels = Fill(400, 220, 40, 40);
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] &= 0x00FFFFFF;   // alpha 0

        Assert.Equal(0, MediaPalette.TintFromPixels(pixels));
    }

    [Fact]
    public void BlendToDarkZero_KeepsTheRawColour()
    {
        int tint = MediaPalette.TintFromPixels(Fill(400, 210, 40, 40), blendToDark: 0);

        Assert.NotEqual(0, tint);
        Assert.InRange((tint >> 16) & 0xFF, 180, 230);
    }
}
