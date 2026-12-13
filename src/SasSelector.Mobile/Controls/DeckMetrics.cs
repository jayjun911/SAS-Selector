namespace SasSelector.Mobile.Controls;

/// <summary>
/// Deck sizing rules. Width is the only driver: heights are derived from the artwork aspect ratio and
/// from explicit font sizes, so a tile can never be clipped by image loading or system font scaling.
/// </summary>
/// <remarks>
/// Rule table (see handoff §9):
///   &lt;360dp  : lamp 40-44, slot 9,   title 10, VU min(W/2.0156, 150), bar 60
///   360-599dp : lamp 56,    slot 9.5, title 11, VU min(W/2.0156, 186), bar 64
///   &gt;=600dp : lamp 72,    slot 11,  title 13, VU min(W/2.0156, 260), bar 72
///   lamp = clamp(tileWidth * 0.55, 40, 72); tileWidth = (W - 2*padding - 2*groupPad - 2*gap) / 3
/// </remarks>
public sealed class DeckMetrics
{
    public double PagePadding { get; init; } = 14;
    public double GroupSpacing { get; init; } = 8;
    public double LampSize { get; init; } = 56;
    public double SlotFont { get; init; } = 9.5;
    public double TitleFont { get; init; } = 11;
    public double HeaderFont { get; init; } = 11;
    public double VuHeight { get; init; } = 186;
    public double BarHeight { get; init; } = 64;

    /// <summary>
    /// Album art size inside the media bar. The bar's content box is <c>BarHeight - 2 (progress row) -
    /// 2 (1dp stroke top/bottom)</c>; removing the 8dp content padding on both sides leaves 52dp of art
    /// at the 72dp (large) breakpoint, which makes the top / bottom (progress bar excluded) / left gaps
    /// all read as the same 8dp. Measured on a 640dp-wide device: gaps 20/20/20 px at 1dp = 2.5px.
    /// </summary>
    public double MediaArtSize => BarHeight - 20;

    public static DeckMetrics FromWidth(double width)
    {
        if (double.IsNaN(width) || width <= 0)
            width = 400;

        bool small = width < 360;
        bool large = width >= 600;

        double padding = small ? 10 : large ? 20 : 14;
        double gap = small ? 6 : large ? 12 : 8;

        // group panel: Border padding 8 per side, three equal tiles with two gaps
        double panelWidth = width - (padding * 2) - 16;
        double tileWidth = Math.Max(1, (panelWidth - (gap * 2)) / 3);
        double lamp = Math.Clamp(Math.Round(tileWidth * 0.55), 40, large ? 72 : 56);

        // VU face artwork is 1419x704 (2.0156:1) - deriving the height keeps the needle pivot exact.
        double vu = Math.Clamp(Math.Round(width / 2.0156), 120, large ? 260 : 186);

        return new DeckMetrics
        {
            PagePadding = padding,
            GroupSpacing = gap,
            LampSize = lamp,
            SlotFont = small ? 9 : large ? 11 : 9.5,
            TitleFont = small ? 10 : large ? 13 : 11,
            HeaderFont = small ? 10 : large ? 13 : 11,
            VuHeight = vu,
            BarHeight = small ? 60 : large ? 72 : 64
        };
    }
}
