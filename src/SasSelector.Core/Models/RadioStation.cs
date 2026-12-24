namespace SasSelector.Core.Models;

/// <summary>
/// One FM station in stations.json. <see cref="Frequency"/> is the real FM dial
/// position; playback comes from <see cref="Url"/> directly or from a named
/// <see cref="Resolver"/> (e.g. "kbs:24") that issues a fresh signed URL.
/// </summary>
public sealed class RadioStation
{
    /// <summary>Stable id referenced by presets. Defaults to the frequency text.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Real FM frequency in MHz (87.5-108.0).</summary>
    public double Frequency { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Direct stream URL. May be empty when <see cref="Resolver"/> is set.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Resolver id such as "kbs:24", "mbc:mfm", "sbs:powerfm". Empty for direct URLs.</summary>
    public string Resolver { get; set; } = string.Empty;

    public string Region { get; set; } = "ëŒ€í•œë¯¼êµ­";

    /// <summary>Station logo path or URL for Album View. Optional.</summary>
    public string Logo { get; set; } = string.Empty;

    public string EffectiveId =>
        string.IsNullOrWhiteSpace(Id) ? Frequency.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : Id.Trim();
}

/// <summary>Root of stations.json.</summary>
public sealed class RadioStationsFile
{
    public int Version { get; set; } = 1;
    public List<RadioStation> Stations { get; set; } = [];
}

/// <summary>
/// Built-in Seoul defaults (verified 2026-12-23 spike: KBS/MBC/SBS need signed-URL
/// resolvers, CBS/TBS/EBS are direct HLS). Used to seed stations.json on first run
/// and as the fallback when the user file is corrupt.
/// </summary>
public static class RadioStationDefaults
{
    public static IReadOnlyList<RadioStation> Create() =>
    [
        new() { Frequency = 89.1, Name = "KBS Cool FM", Resolver = "kbs:25" },
        new() { Frequency = 91.9, Name = "MBC FM4U", Resolver = "mbc:mfm" },
        new() { Frequency = 93.1, Name = "KBS Classic FM", Resolver = "kbs:24" },
        new() { Frequency = 93.9, Name = "CBS ìŒì•…FM", Url = "https://m-aac.cbs.co.kr/cbs939/_definst_/cbs939.stream/playlist.m3u8" },
        new() { Frequency = 95.1, Name = "TBS FM", Url = "https://cdnfm.tbs.seoul.kr/tbs/_definst_/tbs_fm_web_360.smil/chunklist.m3u8" },
        new() { Frequency = 95.9, Name = "MBC í‘œì¤€FM", Resolver = "mbc:sfm" },
        new() { Frequency = 98.1, Name = "CBS í‘œì¤€FM", Url = "https://m-aac.cbs.co.kr/mweb_cbs981/_definst_/cbs981.stream/playlist.m3u8" },
        new() { Frequency = 103.5, Name = "SBS Love FM", Resolver = "sbs:lovepc/lovefm" },
        new() { Frequency = 104.5, Name = "EBS FM", Url = "https://ebsonair.ebs.co.kr/fmradiobandiaod/bandiappaac/playlist.m3u8" },
        new() { Frequency = 97.3, Name = "KBS 1Radio", Resolver = "kbs:21" },
        new() { Frequency = 104.9, Name = "KBS 3Radio", Resolver = "kbs:23" },
        new() { Frequency = 106.1, Name = "KBS 2Radio", Resolver = "kbs:22" },
        new() { Frequency = 94.5, Name = "YTN Radio", Url = "https://radiolive.ytn.co.kr/radio/_definst_/20211118_fmlive/playlist.m3u8" },
        new() { Frequency = 100.5, Name = "TBN Gyeongin", Url = "http://radio2.tbn.or.kr:1935/gyeongin/myStream/playlist.m3u8" },
        new() { Frequency = 106.9, Name = "FEBC Seoul", Url = "http://mlive2.febc.net:1935/live/seoulfm/playlist.m3u8" },
        new() { Frequency = 107.7, Name = "SBS Power FM", Resolver = "sbs:powerpc/powerfm" },
    ];
}


