using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;

using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public sealed record ReleaseUpdateInfo(
    Version LatestVersion,
    string TagName,
    string? ReleaseNotes,
    string HtmlUrl,
    string? InstallerDownloadUrl,
    string? InstallerFileName);

public sealed record UpdateCheckResult(
    bool Success,
    bool HasUpdate,
    Version CurrentVersion,
    ReleaseUpdateInfo? UpdateInfo,
    string? ErrorMessage = null);

public interface IUpdateService
{
    Version CurrentVersion { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default);
    Task<(bool Success, string? ErrorMessage)> DownloadAndRunInstallerAsync(
        ReleaseUpdateInfo update,
        CancellationToken ct = default);
}

public sealed class GitHubUpdateService : IUpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/jayjun911/SAS-Selector/releases/latest";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient ApiHttp = CreateHttpClient(TimeSpan.FromSeconds(10));
    private static readonly HttpClient DownloadHttp = CreateHttpClient(TimeSpan.FromMinutes(10));

    public Version CurrentVersion
    {
        get
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return ver is null ? new Version(1, 0, 0) : new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
        }
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SAS-Selector-Desktop", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var current = CurrentVersion;
        try
        {
            using var resp = await ApiHttp.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    current,
                    null,
                    $"GitHub 업데이트 확인 실패 (HTTP {(int)resp.StatusCode})");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var release = JsonSerializer.Deserialize<GitHubReleaseDto>(json, JsonOptions);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                return new UpdateCheckResult(false, false, current, null, "릴리즈 버전 정보를 읽지 못했습니다.");
            }

            if (!TryParseTagVersion(release.TagName, out var latest) || latest is null)
            {
                return new UpdateCheckResult(false, false, current, null, $"잘못된 태그 형식입니다: {release.TagName}");
            }

            var setupAsset = release.Assets?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.Name) &&
                a.Name.StartsWith("SAS-Selector-Setup-", StringComparison.OrdinalIgnoreCase) &&
                a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

            var info = new ReleaseUpdateInfo(
                latest,
                release.TagName.Trim(),
                release.Body,
                release.HtmlUrl ?? "https://github.com/jayjun911/SAS-Selector/releases/latest",
                setupAsset?.BrowserDownloadUrl,
                setupAsset?.Name);

            bool hasUpdate = latest > current;
            return new UpdateCheckResult(true, hasUpdate, current, info);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, null, $"업데이트 확인 실패: {ex.Message}");
        }
    }

    public async Task<(bool Success, string? ErrorMessage)> DownloadAndRunInstallerAsync(
        ReleaseUpdateInfo update,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerDownloadUrl) ||
            !IsTrustedGitHubUrl(update.InstallerDownloadUrl))
        {
            return (false, "유효한 GitHub 설치 파일 URL을 찾지 못했습니다.");
        }

        try
        {
            var fileName = Path.GetFileName(update.InstallerFileName ?? $"SAS-Selector-Setup-{update.LatestVersion}.exe");
            var finalPath = Path.Combine(Path.GetTempPath(), fileName);
            var tempPartPath = finalPath + ".part";

            using (var resp = await DownloadHttp.GetAsync(update.InstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(tempPartPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await netStream.CopyToAsync(fileStream, ct).ConfigureAwait(false);
            }

            File.Move(tempPartPath, finalPath, overwrite: true);

            Process.Start(new ProcessStartInfo
            {
                FileName = finalPath,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS /AUTOLAUNCH=1",
                UseShellExecute = true
            });

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"설치 파일 다운로드 또는 실행 실패: {ex.Message}");
        }
    }

    public static bool TryParseTagVersion(string? tagName, out Version? version)
        => ReleaseVersionHelper.TryParseTagVersion(tagName, out version);

    private static bool IsTrustedGitHubUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")] public string? TagName { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("browser_download_url")] public string? BrowserDownloadUrl { get; set; }
    }
}
