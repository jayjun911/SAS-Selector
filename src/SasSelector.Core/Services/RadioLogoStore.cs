using System.Globalization;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Station logo files: user-chosen logos live in %APPDATA%\SAS-Selector\radio-logos and the bundled
/// radio-logos folder is the fallback. Resolution order:
/// 1. explicit <see cref="RadioStation.Logo"/> (relative to radio-logos, subfolders allowed)
/// 2. implicit key = frequency ("89.1.png") for FM stations, id ("i101.png") for internet-only stations
/// 3. same key inside a per-country subfolder first ("jp/i101.png") then the flat folder
/// </summary>
public static class RadioLogoStore
{
    public static string UserLogoDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SAS-Selector", "radio-logos");

    public static string BundledLogoDir => Path.Combine(AppContext.BaseDirectory, "radio-logos");

    /// <summary>Resolves the logo file for a station, or null when it has none.</summary>
    public static string? Resolve(RadioStation? station)
    {
        if (station is null)
            return null;

        var country = station.Region?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(station.Logo))
        {
            var explicitPath = Find(SafeRelative(station.Logo));
            if (explicitPath is not null)
                return explicitPath;
        }

        var key = station.HasFrequency
            ? station.Frequency.ToString("0.0", CultureInfo.InvariantCulture)
            : station.EffectiveId;
        if (string.IsNullOrWhiteSpace(key))
            return null;
        var fileName = key + ".png";
        if (country.Length > 0)
        {
            var scoped = Find($"{country}/{fileName}");
            if (scoped is not null)
                return scoped;
        }
        return Find(fileName);
    }

    private static string? Find(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative))
            return null;
        foreach (var root in new[] { UserLogoDir, BundledLogoDir })
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static string? SafeRelative(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var v = value.Trim().Replace('\\', '/').TrimStart('/');
        if (v.Length == 0 || v.Contains(':'))
            return null;
        if (v.Split('/').Any(part => part is ".." or "." or ""))
            return null;
        return v;
    }

    /// <summary>Copies a picked image into the user logo folder and stores its file name on the station.</summary>
    public static void Import(string sourcePath, RadioStation station, string country)
    {
        if (!File.Exists(sourcePath) || station is null)
            return;
        Directory.CreateDirectory(UserLogoDir);
        var ext = Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".png";
        var key = string.IsNullOrWhiteSpace(station.Id) ? station.EffectiveId : station.Id;
        var fileName = $"{Safe(country)}_{Safe(key)}{ext.ToLowerInvariant()}";
        File.Copy(sourcePath, Path.Combine(UserLogoDir, fileName), overwrite: true);
        station.Logo = fileName;
    }

    private static string Safe(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "x";
        var chars = value.Trim().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
        return new string(chars);
    }
}