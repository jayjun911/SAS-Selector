namespace SasSelector.Core.Models;

/// <summary>
/// Helpers for Windows audio endpoint display names stored in sound chain profiles / event rules.
/// </summary>
public static class AudioDeviceNameHelper
{
    /// <summary>Suffix the editors append when a saved device is not currently connected.</summary>
    public const string MissingSuffix = " (연결 안 됨)";

    /// <summary>
    /// Removes every trailing "(연결 안 됨)" marker so repeated editor round-trips never stack suffixes.
    /// </summary>
    public static string? StripMissingSuffix(string? name)
    {
        var result = name?.Trim();
        if (string.IsNullOrEmpty(result))
            return result;

        while (result.EndsWith(MissingSuffix, StringComparison.Ordinal))
            result = result[..^MissingSuffix.Length].TrimEnd();

        return result;
    }
}