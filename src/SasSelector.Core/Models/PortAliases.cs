namespace SasSelector.Core.Models;

public enum PortKind
{
    Source,
    Amp,
    Speaker
}

public sealed class PortAliases
{
    public const int SlotCount = 3;

    public string[] Sources { get; set; } = ["", "", ""];
    public string[] Amps { get; set; } = ["", "", ""];
    public string[] Speakers { get; set; } = ["", "", ""];

    public string[] GetArray(PortKind kind) => kind switch
    {
        PortKind.Source => Sources,
        PortKind.Amp => Amps,
        PortKind.Speaker => Speakers,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public PortAliases Clone() => new()
    {
        Sources = EnsureLength(Sources),
        Amps = EnsureLength(Amps),
        Speakers = EnsureLength(Speakers)
    };

    public void Normalize()
    {
        Sources = EnsureLength(Sources);
        Amps = EnsureLength(Amps);
        Speakers = EnsureLength(Speakers);
    }

    private static string[] EnsureLength(string[]? input)
    {
        var result = new string[SlotCount];
        for (int i = 0; i < SlotCount; i++)
        {
            result[i] = input is not null && i < input.Length
                ? (input[i] ?? string.Empty).Trim()
                : string.Empty;
        }
        return result;
    }
}

public static class PortAliasHelper
{
    /// <summary>
    /// Short hardware slot tag used inside Main UI matrix tiles (e.g., IN 1, AMP 2, SPK A).
    /// </summary>
    public static string GetSlotCode(PortKind kind, int index, bool isSubwooferLocked = false)
    {
        return kind switch
        {
            PortKind.Source => $"IN {index + 1}",
            PortKind.Amp => index == 2 && isSubwooferLocked ? "AMP 3 (SUB)" : $"AMP {index + 1}",
            PortKind.Speaker => index switch
            {
                0 => "SPK A",
                1 => "SPK B",
                2 => isSubwooferLocked ? "SPK C (SUB)" : "SPK C",
                _ => $"SPK {(char)('A' + index)}"
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    /// <summary>
    /// Role-based label without redundant port codes (e.g., Source 1, Amp 2, Speaker A).
    /// </summary>
    public static string GetRoleName(PortKind kind, int index)
    {
        return kind switch
        {
            PortKind.Source => $"Source {index + 1}",
            PortKind.Amp => $"Amp {index + 1}",
            PortKind.Speaker => $"Speaker {(char)('A' + Math.Max(0, index))}",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    public static string? GetAlias(PortAliases? aliases, PortKind kind, int index)
    {
        if (aliases is null || index < 0)
            return null;

        var arr = aliases.GetArray(kind);
        if (index >= arr.Length)
            return null;

        var trimmed = arr[index]?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    /// <summary>
    /// Returns custom alias when set (ideal for Main UI card main text), falling back to slot code.
    /// </summary>
    public static string GetPrimaryLabel(PortAliases? aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var alias = GetAlias(aliases, kind, index);
        if (alias is null)
            return GetSlotCode(kind, index, isSubwooferLocked);

        return (kind == PortKind.Speaker || kind == PortKind.Amp) && isSubwooferLocked
            ? $"{alias} (SUB)"
            : alias;
    }

    /// <summary>
    /// Clean non-redundant display format: "Source 1 (LAiV DAC)", "Amp 2 (HA 300 MK3)", "Speaker A (B&amp;W 805 D4)".
    /// Falls back to "Source 1", "Amp 2", "Speaker A" when no alias is set.
    /// </summary>
    public static string FormatDisplay(PortAliases? aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var role = GetRoleName(kind, index);
        var alias = GetAlias(aliases, kind, index);
        var baseText = alias is null ? role : $"{role} ({alias})";
        return (kind == PortKind.Speaker || kind == PortKind.Amp) && isSubwooferLocked ? $"{baseText} [SUB]" : baseText;
    }

    /// <summary>
    /// Compact chip text for the Power summary card, e.g. "Source 1 · LAiV DAC".
    /// </summary>
    public static string FormatChip(PortAliases? aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var role = GetRoleName(kind, index);
        var alias = GetAlias(aliases, kind, index);
        var baseText = alias is null ? role : $"{role} · {alias}";
        return (kind == PortKind.Speaker || kind == PortKind.Amp) && isSubwooferLocked ? $"{baseText} [SUB]" : baseText;
    }
}
