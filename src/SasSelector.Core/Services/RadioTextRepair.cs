using System.Text;

namespace SasSelector.Core.Services;

/// <summary>
/// Repairs Korean text that was once decoded as Windows-1252 (e.g. "ëŒ€í•œë¯¼êµ­" -> "대한민국").
/// Old builds seeded a few mojibake region/name values into stations.json; this heals them on load.
/// </summary>
public static class RadioTextRepair
{
    private static readonly Dictionary<char, byte> Cp1252 = BuildTable();

    public static string Fix(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return value ?? string.Empty;
        if (!value.Any(ch => ch > 0x7F))
            return value;

        var bytes = new List<byte>(value.Length);
        foreach (var ch in value)
        {
            if (ch <= 0xFF)
            {
                bytes.Add((byte)ch);
                continue;
            }
            if (Cp1252.TryGetValue(ch, out var mapped))
            {
                bytes.Add(mapped);
                continue;
            }
            return value;   // not representable as single-byte cp1252 - leave untouched
        }

        try
        {
            var repaired = Encoding.UTF8.GetString(bytes.ToArray());
            return repaired.Contains('\uFFFD') ? value : repaired;
        }
        catch
        {
            return value;
        }
    }

    private static Dictionary<char, byte> BuildTable()
    {
        var map = new Dictionary<char, byte>();
        (int Byte, char Char)[] pairs =
        [
            (0x80, '\u20AC'), (0x82, '\u201A'), (0x83, '\u0192'), (0x84, '\u201E'), (0x85, '\u2026'),
            (0x86, '\u2020'), (0x87, '\u2021'), (0x88, '\u02C6'), (0x89, '\u2030'), (0x8A, '\u0160'),
            (0x8B, '\u2039'), (0x8C, '\u0152'), (0x8E, '\u017D'), (0x91, '\u2018'), (0x92, '\u2019'),
            (0x93, '\u201C'), (0x94, '\u201D'), (0x95, '\u2022'), (0x96, '\u2013'), (0x97, '\u2014'),
            (0x98, '\u02DC'), (0x99, '\u2122'), (0x9A, '\u0161'), (0x9B, '\u203A'), (0x9C, '\u0153'),
            (0x9E, '\u017E'), (0x9F, '\u0178'),
        ];
        foreach (var (b, c) in pairs)
            map[c] = (byte)b;
        return map;
    }
}