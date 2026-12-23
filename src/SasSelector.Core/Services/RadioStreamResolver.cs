using System.Net.Http;
using System.Text.Json;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>Result of resolving a station to a playable stream URL.</summary>
public sealed record ResolvedStream(string Url, DateTimeOffset? ExpiresAt);

/// <summary>
/// Issues fresh signed stream URLs for stations that need them (KBS/MBC/SBS,
/// verified 2026-12-23). Direct-URL stations pass through. Signed URLs expire
/// during playback too, so callers re-resolve before <see cref="ResolvedStream.ExpiresAt"/>
/// and after stream failures.
/// </summary>
public sealed class RadioStreamResolver
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<ResolvedStream> ResolveAsync(RadioStation station, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(station.Resolver))
            return new ResolvedStream(station.Url, null);

        var parts = station.Resolver.Split(':', 2);
        string kind = parts[0].Trim().ToLowerInvariant();
        string channel = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        string url = kind switch
        {
            "kbs" => await ResolveKbsAsync(channel, ct),
            "mbc" => await ResolveMbcAsync(channel, ct),
            "sbs" => await ResolveSbsAsync(channel, ct),
            _ => throw new InvalidOperationException($"Unknown radio resolver: {station.Resolver}"),
        };

        return new ResolvedStream(url, ParseExpiry(url));
    }

    private static async Task<string> ResolveKbsAsync(string channelCode, CancellationToken ct)
    {
        var json = await Http.GetStringAsync(
            $"https://cfpwwwapi.kbs.co.kr/api/v1/landing/live/channel_code/{channelCode}", ct);
        using var doc = JsonDocument.Parse(json);
        var item = doc.RootElement.GetProperty("channel_item")[0];
        return item.GetProperty("service_url").GetString()
               ?? throw new InvalidOperationException("KBS resolver returned no service_url");
    }

    private static async Task<string> ResolveMbcAsync(string channel, CancellationToken ct)
    {
        var text = await Http.GetStringAsync(
            $"https://sminiplay.imbc.com/aacplay.ashx?agent=webapp&channel={channel}", ct);
        return text.Trim();
    }

    private static async Task<string> ResolveSbsAsync(string channel, CancellationToken ct)
    {
        var text = await Http.GetStringAsync(
            $"https://apis.sbs.co.kr/play-api/1.0/livestream/{channel}/pc?protocol=hls&ssl=Y", ct);
        return text.Trim();
    }

    /// <summary>
    /// Best-effort expiry from signed URL query params: KBS CloudFront Policy
    /// (base64 JSON with DateLessThan epoch), generic Expires/expires epoch.
    /// Returns null when unknown; the engine then relies on failure re-resolve.
    /// </summary>
    public static DateTimeOffset? ParseExpiry(string url)
    {
        try
        {
            var query = new Uri(url).Query.TrimStart('?');
            foreach (var pair in query.Split('&'))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length != 2)
                    continue;
                string key = Uri.UnescapeDataString(kv[0]);
                string value = Uri.UnescapeDataString(kv[1]);

                if (key.Equals("Expires", StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(value, out long epoch))
                    return DateTimeOffset.FromUnixTimeSeconds(epoch);

                if (key.Equals("Policy", StringComparison.OrdinalIgnoreCase))
                {
                    string b64 = value.Replace('-', '+').Replace('_', '/').Replace('~', '=').TrimEnd('=');
                    b64 = b64.PadRight((b64.Length + 3) / 4 * 4, '=');
                    var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    using var doc = JsonDocument.Parse(json);
                    var epochEl = doc.RootElement
                        .GetProperty("Statement")[0]
                        .GetProperty("Condition")
                        .GetProperty("DateLessThan")
                        .GetProperty("AWS:EpochTime");
                    return DateTimeOffset.FromUnixTimeSeconds(epochEl.GetInt64());
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException or UriFormatException or KeyNotFoundException)
        {
            DiagnosticsLog.Write("radio", $"expiry parse failed: {ex.Message}");
        }
        return null;
    }
}
