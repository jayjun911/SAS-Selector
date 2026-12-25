namespace SasSelector.Core.Models;

/// <summary>
/// Pure panel logic ported from Lily Radio: arrow hold-seek and favorite
/// long-press assignment decisions. Kept in Core so every branch is
/// unit-testable without the WPF view.
/// </summary>
public static class RadioSeek
{
    /// <summary>
    /// Next/previous real-frequency station from <paramref name="currentMHz"/>.
    /// Stations within the lock-enter band (0.05 MHz) count as "the current
    /// station" and are skipped, so holding seek while locked moves to the
    /// neighbouring station instead of re-locking the same one. Internet-only
    /// stations (no dial position) never participate. Returns null at the
    /// band edge (no wrap-around).
    /// </summary>
    public static RadioStation? Next(IReadOnlyList<RadioStation> stations, double currentMHz, int direction)
    {
        if (direction == 0)
            return null;

        RadioStation? best = null;
        foreach (var station in stations)
        {
            if (!station.HasFrequency)
                continue;
            if (direction > 0)
            {
                if (station.Frequency <= currentMHz + RadioMixCurve.LockEnterMHz)
                    continue;
                if (best is null || station.Frequency < best.Frequency)
                    best = station;
            }
            else
            {
                if (station.Frequency >= currentMHz - RadioMixCurve.LockEnterMHz)
                    continue;
                if (best is null || station.Frequency > best.Frequency)
                    best = station;
            }
        }
        return best;
    }

    /// <summary>
    /// Station a favorite long-press would save: the nearest real-frequency
    /// station within <paramref name="maxDistanceMHz"/> (default one 0.1 MHz
    /// tuning step), or null when the dial sits between stations.
    /// </summary>
    public static RadioStation? AssignCandidate(
        IReadOnlyList<RadioStation> stations, double currentMHz, double maxDistanceMHz = 0.10)
    {
        RadioStation? best = null;
        double bestDistance = double.PositiveInfinity;
        foreach (var station in stations)
        {
            if (!station.HasFrequency)
                continue;
            double d = Math.Abs(station.Frequency - currentMHz);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = station;
            }
        }
        return bestDistance <= maxDistanceMHz + 1e-9 ? best : null;
    }
}

/// <summary>What a favorite long-press should do (update.txt cases a-d).</summary>
public enum FavoriteAssignKind
{
    /// <summary>a) No assignable station at the current frequency.</summary>
    NoStation,
    /// <summary>The station already sits in the target slot: nothing to do.</summary>
    AlreadyInSlot,
    /// <summary>b) The station is in another slot: ask to move it (old slot empties).</summary>
    Move,
    /// <summary>c) The target slot holds another station: ask to overwrite.</summary>
    Overwrite,
    /// <summary>b+c) Both: one combined confirmation moves and overwrites.</summary>
    MoveAndOverwrite,
    /// <summary>d) Empty slot, station present: save without confirmation.</summary>
    Save,
}

/// <param name="ExistingSlot">1-based slot already holding the station, 0 = none.</param>
/// <param name="OccupantId">Station id currently in the target slot, null = empty.</param>
public readonly record struct FavoriteAssignDecision(
    FavoriteAssignKind Kind, int ExistingSlot, string? OccupantId);

public static class FavoriteAssign
{
    public static FavoriteAssignDecision Decide(
        IReadOnlyList<string> presets, int slot, string? stationId)
    {
        if (string.IsNullOrWhiteSpace(stationId) || slot < 1 || slot > presets.Count)
            return new FavoriteAssignDecision(FavoriteAssignKind.NoStation, 0, null);

        string? occupant = presets[slot - 1];
        if (string.Equals(occupant, stationId, StringComparison.OrdinalIgnoreCase))
            return new FavoriteAssignDecision(FavoriteAssignKind.AlreadyInSlot, slot, occupant);

        int existingSlot = 0;
        for (int i = 0; i < presets.Count; i++)
        {
            if (i != slot - 1 && string.Equals(presets[i], stationId, StringComparison.OrdinalIgnoreCase))
            {
                existingSlot = i + 1;
                break;
            }
        }

        bool occupied = !string.IsNullOrWhiteSpace(occupant);
        var kind = (existingSlot > 0, occupied) switch
        {
            (true, true) => FavoriteAssignKind.MoveAndOverwrite,
            (true, false) => FavoriteAssignKind.Move,
            (false, true) => FavoriteAssignKind.Overwrite,
            _ => FavoriteAssignKind.Save,
        };
        return new FavoriteAssignDecision(kind, existingSlot, occupied ? occupant : null);
    }

    /// <summary>
    /// Applies a confirmed decision to a copy of the preset list: the station
    /// lands in <paramref name="slot"/> and its previous slot (move) empties.
    /// </summary>
    public static List<string> Apply(
        IReadOnlyList<string> presets, int slot, string stationId, FavoriteAssignDecision decision)
    {
        var list = presets.ToList();
        if (decision.ExistingSlot >= 1 && decision.ExistingSlot <= list.Count
            && decision.ExistingSlot != slot)
            list[decision.ExistingSlot - 1] = string.Empty;
        list[slot - 1] = stationId;
        return list;
    }
}
