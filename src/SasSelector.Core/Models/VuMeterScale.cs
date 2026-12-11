namespace SasSelector.Core.Models;

/// <summary>
/// Maps a linear WASAPI peak level to the McIntosh VU needle angle.
/// -50 dB .. 0 dB maps to -60° .. +60° (pivot at the meter bottom centre).
/// The sweep is calibrated to the skin artwork: on <c>vu-face.png</c> the printed scale ink spans
/// roughly -66°..+66° from the pivot, so ±45° left the parked needle visibly short of the "-50" mark.
/// </summary>
public static class VuMeterScale
{
    public const double MinDb = -50.0;
    public const double MaxDb = 0.0;
    public const double MinAngle = -60.0;
    public const double MaxAngle = 60.0;

    /// <summary>
    /// Level (linear peak) at or below which a channel is treated as "nothing playing". The needle then
    /// parks at the left stop instead of lingering on a smoothing tail.
    /// </summary>
    public const float SilencePeak = 0.0018f;   // ≈ -55 dBFS

    /// <summary>Allowed range of the user sensitivity trim (dB).</summary>
    public const double MinTrimDb = -36.0;
    public const double MaxTrimDb = 6.0;

    /// <summary>
    /// Linear WASAPI peak → needle angle.
    /// <paramref name="trimDb"/> is the user calibration: a negative value makes the needle deflect less,
    /// i.e. 0 dBFS is shown as <c>trimDb</c> dB on the meter (typical music then sits mid-scale instead
    /// of pinning to the right).
    /// </summary>
    public static double ToAngle(float peak, double trimDb = 0.0)
    {
        if (IsSilent(peak))
            return MinAngle;

        return ToAngleFromDb(DbFromPeak(peak) + Math.Clamp(trimDb, MinTrimDb, MaxTrimDb));
    }

    /// <summary>Linear peak → dBFS (<see cref="double.NegativeInfinity"/> for silence).</summary>
    public static double DbFromPeak(float peak) =>
        peak <= 0f ? double.NegativeInfinity : 20.0 * Math.Log10(peak);

    /// <summary>True when nothing is audible on this channel.</summary>
    public static bool IsSilent(float peak) => peak <= SilencePeak;

    /// <summary>dBFS (already trimmed) → needle angle, clamped to the meter sweep.</summary>
    public static double ToAngleFromDb(double db)
    {
        if (double.IsNaN(db) || double.IsInfinity(db))
            return MinAngle;

        db = Math.Clamp(db, MinDb, MaxDb);
        double t = (db - MinDb) / (MaxDb - MinDb);
        return MinAngle + t * (MaxAngle - MinAngle);
    }

    /// <summary>Max needle travel per 60 ms tick (deg) - a real movement cannot jump.</summary>
    public const double MaxStepDeg = 6.0;

    /// <summary>
    /// One meter tick of needle ballistics: fast attack, slow release, limited slew rate. Snaps exactly
    /// onto the target when within 0.4° so the needle really parks on the left stop instead of hovering
    /// next to it forever.
    /// </summary>
    public static double StepAngle(double current, double target)
    {
        double delta = target - current;
        double next = current + delta * (delta > 0 ? 0.5 : 0.12);

        if (Math.Abs(next - current) > MaxStepDeg)
            next = current + Math.Sign(delta) * MaxStepDeg;

        if (Math.Abs(target - next) < 0.4)
            next = target;

        return next;
    }
}

