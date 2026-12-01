using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public sealed record QrSyncPayload(
    string? Host,
    int Port,
    PortAliases? Aliases,
    List<SoundChainProfile> Profiles);

/// <summary>
/// Compact compressed codec ("SASQR1:...") shared between Desktop QR export
/// and Mobile QR / JSON preset import.
/// </summary>
public static class QrSyncCodec
{
    public const string Prefix = "SASQR1:";

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions FlexJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Encode(
        string? host,
        int port,
        PortAliases aliases,
        IEnumerable<SoundChainProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        ArgumentNullException.ThrowIfNull(profiles);

        var normalizedAliases = aliases.Clone();
        var cleanHost = string.IsNullOrWhiteSpace(host) ? null : host.Trim();
        int normalizedPort = port is >= 1 and <= 65535 ? port : 80;

        var wire = new CompactWireDto
        {
            V = 1,
            H = cleanHost,
            P = normalizedPort == 80 ? null : normalizedPort,
            S = normalizedAliases.Sources,
            A = normalizedAliases.Amps,
            K = normalizedAliases.Speakers,
            Pr = profiles
                .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p => new CompactProfileDto
                {
                    N = p.Name.Trim(),
                    S = p.SasSourceIndex,
                    A = p.SasAmpIndex,
                    K = p.SasSpeakerIndex,
                    W = p.SasSubwoofer
                })
                .ToList()
        };

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(wire, CompactJsonOptions);
        using var outMs = new MemoryStream();
        using (var gzip = new GZipStream(outMs, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(jsonBytes, 0, jsonBytes.Length);
        }

        return Prefix + Convert.ToBase64String(outMs.ToArray());
    }

    public static bool TryDecode(string? rawText, out QrSyncPayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(rawText))
            return false;

        var trimmed = rawText.Trim();
        if (trimmed.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return TryDecodeCompact(trimmed[Prefix.Length..], out payload);
        }

        return TryDecodeJson(trimmed, out payload);
    }

    private static bool TryDecodeCompact(string base64, out QrSyncPayload? payload)
    {
        payload = null;
        try
        {
            var compressed = Convert.FromBase64String(base64.Trim());
            using var inMs = new MemoryStream(compressed);
            using var gzip = new GZipStream(inMs, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            gzip.CopyTo(outMs);

            var dto = JsonSerializer.Deserialize<CompactWireDto>(outMs.ToArray(), FlexJsonOptions);
            if (dto is null)
                return false;

            var aliases = new PortAliases
            {
                Sources = dto.S ?? [],
                Amps = dto.A ?? [],
                Speakers = dto.K ?? []
            };
            aliases.Normalize();

            var profiles = (dto.Pr ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p.N))
                .Select(p => new SoundChainProfile
                {
                    Id = Guid.NewGuid(),
                    Name = p.N.Trim(),
                    SasSourceIndex = p.S,
                    SasAmpIndex = p.A,
                    SasSpeakerIndex = p.K,
                    SasSubwoofer = p.W
                })
                .ToList();

            int port = dto.P is >= 1 and <= 65535 ? dto.P.Value : 80;
            var host = string.IsNullOrWhiteSpace(dto.H) ? null : dto.H.Trim();

            payload = new QrSyncPayload(host, port, aliases, profiles);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDecodeJson(string json, out QrSyncPayload? payload)
    {
        payload = null;
        try
        {
            var dto = JsonSerializer.Deserialize<JsonFallbackDto>(json, FlexJsonOptions);
            if (dto is null)
                return false;

            var resolvedAliases = dto.Aliases ?? dto.PortAliases;
            var resolvedProfiles = (dto.Profiles ?? [])
                .Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name))
                .Select(p =>
                {
                    var clone = p.Clone();
                    if (clone.Id == Guid.Empty)
                        clone.Id = Guid.NewGuid();
                    return clone;
                })
                .ToList();

            if (resolvedAliases is null && resolvedProfiles.Count == 0 && string.IsNullOrWhiteSpace(dto.DeviceHost))
                return false;

            resolvedAliases?.Normalize();
            int port = dto.DevicePort is >= 1 and <= 65535 ? dto.DevicePort.Value : 80;
            var host = string.IsNullOrWhiteSpace(dto.DeviceHost) ? null : dto.DeviceHost.Trim();

            payload = new QrSyncPayload(host, port, resolvedAliases, resolvedProfiles);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class CompactWireDto
    {
        public int V { get; set; } = 1;
        public string? H { get; set; }
        public int? P { get; set; }
        public string[]? S { get; set; }
        public string[]? A { get; set; }
        public string[]? K { get; set; }
        public List<CompactProfileDto>? Pr { get; set; }
    }

    private sealed class CompactProfileDto
    {
        public string N { get; set; } = string.Empty;
        public int? S { get; set; }
        public int? A { get; set; }
        public int? K { get; set; }
        public bool? W { get; set; }
    }

    private sealed class JsonFallbackDto
    {
        public string? DeviceHost { get; set; }
        public int? DevicePort { get; set; }
        public PortAliases? Aliases { get; set; }
        public PortAliases? PortAliases { get; set; }
        public List<SoundChainProfile>? Profiles { get; set; }
    }
}
