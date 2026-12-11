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
    /// Alias value that explicitly marks a port as unused, written into the settings boxes.
    /// A BLANK alias does NOT mean unused: an empty box keeps the port selectable under its
    /// default hardware name (IN 1 / AMP 1 / SPK A), because most users never fill the boxes in.
    /// </summary>
    public const string UnusedAliasName = "미사용";

    /// <summary>Tokens users can type to switch a port off (case-insensitive; tolerated inside brackets).</summary>
    private static readonly string[] UnusedAliasTokens =
    [
        "미사용", "사용안함", "사용 안 함", "사용하지 않음", "없음",
        "disable", "disabled", "unused", "none"
    ];

    /// <summary>
    /// Returns true only when the alias explicitly marks the port as unused ("미사용", "disable", ...).
    /// Blank / whitespace aliases are NOT unused: they fall back to the default hardware name so the
    /// port stays selectable.
    /// </summary>
    public static bool IsUnusedAlias(string? alias)
    {
        var token = NormalizeAliasToken(alias);
        if (token.Length == 0)
            return false;

        foreach (var unused in UnusedAliasTokens)
        {
            if (string.Equals(token, unused, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Trims the alias and strips wrapping brackets so "(미사용)" / "[ disable ]" are recognised too.
    /// </summary>
    private static string NormalizeAliasToken(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            return string.Empty;

        var text = alias.Trim();
        while (text.Length >= 2 &&
               ((text[0] == '(' && text[^1] == ')') ||
                (text[0] == '[' && text[^1] == ']') ||
                (text[0] == '{' && text[^1] == '}') ||
                (text[0] == '<' && text[^1] == '>')))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    /// <summary>
    /// A slot is selectable unless the alias explicitly says "미사용" (or disable/disabled/unused/none).
    /// Blank aliases keep the port usable and simply show the default slot code.
    /// </summary>
    public static bool IsSlotUsed(PortAliases? aliases, PortKind kind, int index)
    {
        if (index < 0 || index >= PortAliases.SlotCount)
            return false;

        return !IsUnusedAlias(GetAlias(aliases, kind, index));
    }

    /// <summary>
    /// Tooltip used by tiles / menus for slots the user explicitly switched off.
    /// </summary>
    public static string GetUnusedTooltip(PortKind kind, int index) =>
        $"{GetSlotCode(kind, index)} — 별칭이 '{UnusedAliasName}'(또는 disable)으로 지정되어 선택할 수 없습니다.";

    /// <summary>
    /// Short hardware slot tag used inside Main UI matrix tiles (e.g., IN 1, AMP 2, SPK A).
    /// </summary>
    public static string GetSlotCode(PortKind kind, int index, bool isSubwooferLocked = false)
    {
        return kind switch
        {
            PortKind.Source => $"IN {index + 1}",
            // Subwoofer mode only locks SPK C; AMP 3 remains a normal selectable channel.
            PortKind.Amp => $"AMP {index + 1}",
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

        return kind == PortKind.Speaker && isSubwooferLocked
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
        return kind == PortKind.Speaker && isSubwooferLocked ? $"{baseText} [SUB]" : baseText;
    }

    /// <summary>
    /// Compact chip text for the Power summary card, e.g. "Source 1 · LAiV DAC".
    /// </summary>
    public static string FormatChip(PortAliases? aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var role = GetRoleName(kind, index);
        var alias = GetAlias(aliases, kind, index);
        var baseText = alias is null ? role : $"{role} · {alias}";
        return kind == PortKind.Speaker && isSubwooferLocked ? $"{baseText} [SUB]" : baseText;
    }
}
