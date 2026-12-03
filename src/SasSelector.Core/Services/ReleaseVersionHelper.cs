namespace SasSelector.Core.Services;

public static class ReleaseVersionHelper
{
    public static bool TryParseTagVersion(string? tagName, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tagName))
            return false;

        var clean = tagName.Trim().TrimStart('v', 'V');
        var dashIdx = clean.IndexOf('-');
        if (dashIdx >= 0)
            clean = clean[..dashIdx];

        if (!Version.TryParse(clean, out var parsed))
            return false;

        version = new Version(parsed.Major, Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
        return true;
    }

    public static bool IsNewerVersion(Version current, string? latestTagName, out Version? latest)
    {
        if (!TryParseTagVersion(latestTagName, out latest) || latest is null)
            return false;

        var normalizedCurrent = new Version(current.Major, Math.Max(0, current.Minor), Math.Max(0, current.Build));
        return latest > normalizedCurrent;
    }
}
