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
    /// Live ballistics tuning for the mobile VU needle (MORE drawer debug sliders). The desktop rack
    /// keeps using the fixed <see cref="StepAngle(double, double)"/> ballistics, so its behaviour does
    /// not change.
    /// </summary>
    public sealed class BallisticsTuning
    {
        /// <summary>Rise time constant (ms). Smaller = the needle reaches a new level faster.</summary>
        public double AttackMs { get; set; } = 45;

        /// <summary>Fall time constant (ms). Bigger = a mechanical VU-like decay.</summary>
        public double ReleaseMs { get; set; } = 200;

        /// <summary>Slew-rate limit in degrees per second (never teleports on a noise spike).</summary>
        public double MaxSlewDegPerSec { get; set; } = 1100;
    }

    /// <summary>Shared, mutable tuning used by <see cref="StepAngleTimed"/>.</summary>
    public static BallisticsTuning Tuning { get; } = new();

    /// <summary>
    /// Frame-rate independent needle step. <paramref name="dtMs"/> is the real elapsed time since the
    /// previous tick, so the needle behaves the same at 16 ms (60 fps) or 33 ms (30 fps). Unlike
    /// <see cref="StepAngle(double, double)"/> this is not clamped to 6 deg/tick: responsiveness is
    /// controlled by <see cref="Tuning"/>.
    /// </summary>
    public static double StepAngleTimed(double current, double target, double dtMs)
    {
        if (double.IsNaN(target) || double.IsInfinity(target))
            target = MinAngle;

        dtMs = Math.Clamp(double.IsNaN(dtMs) ? 16.0 : dtMs, 1.0, 250.0);

        double delta = target - current;
        double tau = Math.Max(1.0, delta >= 0 ? Tuning.AttackMs : Tuning.ReleaseMs);
        double factor = 1.0 - Math.Exp(-dtMs / tau);
        double next = current + (delta * factor);

        double maxStep = Math.Max(10.0, Tuning.MaxSlewDegPerSec) * dtMs / 1000.0;
        if (Math.Abs(next - current) > maxStep)
            next = current + (Math.Sign(delta) * maxStep);

        if (Math.Abs(target - next) < 0.4)
            next = target;

        return next;
    }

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

