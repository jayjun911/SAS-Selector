namespace SasSelector.Core.Models;

/// <summary>Mix parameters for one tuning distance. All gains are linear 0..1.</summary>
public readonly record struct RadioMix(
    double BroadcastGain,
    double NoiseGain,
    double LowpassHz,
    double SideGain,
    bool Locked);

/// <summary>
/// Maps tuning distance (MHz from the nearest station) to broadcast/noise mix,
/// imitating real FM reception. Pure functions so the curve is unit-testable.
/// Lock enters at &lt;=0.05 MHz and releases above 0.08 MHz (hysteresis, see
/// <see cref="RadioTuning"/>); the curve itself is continuous.
/// </summary>
public static class RadioMixCurve
{
    public const double LockEnterMHz = 0.05;
    public const double LockReleaseMHz = 0.08;
    public const double NoiseDominantMHz = 0.15;
    public const double NoiseOnlyMHz = 0.35;

    /// <summary>Noise ceiling so detuned hiss never blasts at full scale.</summary>
    public const double NoiseCeilingDbfs = -20.0;

    public static RadioMix ForDistance(double distanceMHz)
    {
        double d = Math.Abs(distanceMHz);
        if (double.IsNaN(d))
            d = NoiseOnlyMHz;

        double broadcast = d <= LockEnterMHz
            ? 1.0
            : SmoothStepDown(d, LockEnterMHz, NoiseOnlyMHz);
        double noise = d <= LockEnterMHz
            ? 0.0
            : SmoothStepUp(d, LockEnterMHz, NoiseDominantMHz);

        // Lowpass: unfiltered when locked, 4 kHz at 0.15, 1.5 kHz at 0.35.
        double lowpass = d <= LockEnterMHz
            ? 20000.0
            : d <= NoiseDominantMHz
                ? Lerp(20000.0, 4000.0, (d - LockEnterMHz) / (NoiseDominantMHz - LockEnterMHz))
                : Lerp(4000.0, 1500.0, Math.Min(1.0, (d - NoiseDominantMHz) / (NoiseOnlyMHz - NoiseDominantMHz)));

        // Stereo width collapses to mono by 0.15 MHz off-station.
        double side = d <= LockEnterMHz
            ? 1.0
            : 1.0 - Math.Min(1.0, (d - LockEnterMHz) / (NoiseDominantMHz - LockEnterMHz));

        return new RadioMix(broadcast, noise, lowpass, side, d <= LockEnterMHz);
    }

    private static double SmoothStepUp(double x, double edge0, double edge1)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double SmoothStepDown(double x, double edge0, double edge1) =>
        1.0 - SmoothStepUp(x, edge0, edge1);

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0.0, 1.0);
}
