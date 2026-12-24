namespace SasSelector.Core.Models;

/// <summary>
/// Dial state: current frequency, nearest station, lock hysteresis and the
/// stream-candidate dwell that keeps fast dial sweeps from thrashing ffmpeg.
/// Pure logic; the engine polls <see cref="StreamCandidate"/> changes.
/// </summary>
public sealed class RadioTuning
{
    public const double MinMHz = 88.0;
    public const double MaxMHz = 108.0;
    public const int CandidateDwellMs = 250;

    private readonly IReadOnlyList<RadioStation> _stations;
    private RadioStation? _pendingCandidate;
    private long _pendingSinceMs;

    public RadioTuning(IReadOnlyList<RadioStation> stations, double initialMHz = 93.1)
    {
        _stations = stations;
        Frequency = Math.Clamp(initialMHz, MinMHz, MaxMHz);
        Nearest = FindNearest(Frequency);
        StreamCandidate = Nearest;
        Locked = Nearest is not null && DistanceTo(Nearest) <= RadioMixCurve.LockEnterMHz;
    }

    public double Frequency { get; private set; }
    public RadioStation? Nearest { get; private set; }
    public bool Locked { get; private set; }

    /// <summary>Station whose stream should be running (dwell-filtered).</summary>
    public RadioStation? StreamCandidate { get; private set; }

    public double DistanceToNearest => Nearest is null ? double.PositiveInfinity : DistanceTo(Nearest);

    public RadioMix Mix => RadioMixCurve.ForDistance(DistanceToNearest);

    /// <summary>Move the dial. <paramref name="nowMs"/> is a monotonic clock for dwell.</summary>
    public void TuneTo(double frequencyMHz, long nowMs)
    {
        Frequency = Math.Clamp(frequencyMHz, MinMHz, MaxMHz);
        Nearest = FindNearest(Frequency);

        double d = DistanceToNearest;
        Locked = Locked
            ? d <= RadioMixCurve.LockReleaseMHz
            : d <= RadioMixCurve.LockEnterMHz;

        UpdateCandidate(nowMs);
    }

    /// <summary>Snap exactly onto a station (preset/shortcut). Bypasses dwell.</summary>
    public void SnapTo(RadioStation station)
    {
        Frequency = Math.Clamp(station.Frequency, MinMHz, MaxMHz);
        Nearest = station;
        Locked = true;
        StreamCandidate = station;
        _pendingCandidate = null;
    }

    private void UpdateCandidate(long nowMs)
    {
        if (Nearest is null || ReferenceEquals(Nearest, StreamCandidate))
        {
            _pendingCandidate = null;
            return;
        }

        if (!ReferenceEquals(Nearest, _pendingCandidate))
        {
            _pendingCandidate = Nearest;
            _pendingSinceMs = nowMs;
            return;
        }

        if (nowMs - _pendingSinceMs >= CandidateDwellMs)
        {
            StreamCandidate = Nearest;
            _pendingCandidate = null;
        }
    }

    private double DistanceTo(RadioStation station) => Math.Abs(Frequency - station.Frequency);

    private RadioStation? FindNearest(double frequency)
    {
        RadioStation? best = null;
        double bestDistance = double.PositiveInfinity;
        foreach (var station in _stations)
        {
            double d = Math.Abs(frequency - station.Frequency);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = station;
            }
        }
        return best;
    }
}
