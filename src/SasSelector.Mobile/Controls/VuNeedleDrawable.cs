using SasSelector.Core.Models;

namespace SasSelector.Mobile.Controls;

/// <summary>
/// Draws the VU needle on top of the vu_face artwork. Geometry is proportional to the view so it works
/// on any phone size: pivot at (0.524, 0.872), needle length 73% of the face height, sweep -60..+60
/// degrees (same numbers as the desktop rack and <see cref="VuMeterScale"/>).
/// </summary>
public sealed class VuNeedleDrawable : IDrawable
{
    private const float PivotX = 0.524f;
    private const float PivotY = 0.872f;
    private const float LengthY = 0.733f;

    private static readonly Color NeedleColor = Color.FromArgb("#0E1620");

    /// <summary>Needle angle in degrees (VuMeterScale.MinAngle .. MaxAngle).</summary>
    public double Angle { get; set; } = VuMeterScale.MinAngle;

    /// <summary>False = unlit meter (needle parked left, dimmed).</summary>
    public bool IsActive { get; set; } = true;

    public void Draw(ICanvas canvas, RectF rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        float pivotX = rect.X + (rect.Width * PivotX);
        float pivotY = rect.Y + (rect.Height * PivotY);
        float length = rect.Height * LengthY;

        double radians = Angle * Math.PI / 180.0;
        float endX = pivotX + (float)(length * Math.Sin(radians));
        float endY = pivotY - (float)(length * Math.Cos(radians));

        canvas.SaveState();
        canvas.Alpha = IsActive ? 1f : 0.7f;
        canvas.StrokeColor = NeedleColor;
        canvas.StrokeSize = Math.Max(1.2f, rect.Width * 0.0075f);
        canvas.StrokeLineCap = LineCap.Round;
        canvas.DrawLine(pivotX, pivotY, endX, endY);

        canvas.FillColor = NeedleColor;
        canvas.FillCircle(pivotX, pivotY, Math.Max(2.2f, rect.Width * 0.017f));
        canvas.RestoreState();
    }
}
