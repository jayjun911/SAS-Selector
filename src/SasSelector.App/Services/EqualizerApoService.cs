using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public sealed class EqualizerApoService : IEqualizerApoController
{
    public const string ManagedHeader = "# Managed by S.A.S Selector (Include mode)";
    private const string BackupFileName = "config.sas-backup.txt";
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Equalizer APO's Configuration Editor keeps its own in-memory copy of config.txt: it never refreshes
    /// automatically and its "Save" overwrites our change. Warn the user instead of failing silently.
    /// </summary>
    private const string EditorOpenWarning =
        "config.txt는 갱신되었지만 Equalizer APO Editor 창이 열려 있습니다. Editor는 자동 새로고침되지 않으며, Editor에서 저장하면 S.A.S 설정을 덮어씁니다. Editor를 닫았다 다시 열어 확인하세요.";

    public string? ResolveTargetConfigPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var custom = configuredPath.Trim();
            if (Directory.Exists(custom))
                return Path.Combine(custom, "config.txt");

            return custom;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var subKey = baseKey.OpenSubKey(@"SOFTWARE\EqualizerAPO");
                    var configDir = subKey?.GetValue("ConfigPath") as string;
                    if (!string.IsNullOrWhiteSpace(configDir))
                    {
                        var candidate = Path.Combine(configDir.Trim(), "config.txt");
                        if (File.Exists(candidate) || Directory.Exists(configDir.Trim()))
                            return candidate;
                    }
                }
                catch
                {
                }
            }
        }

        var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO", "config");
        if (Directory.Exists(defaultDir))
            return Path.Combine(defaultDir, "config.txt");

        return null;
    }

    public string? ReadCurrentConfigText(string? configuredPath)
    {
        var target = ResolveTargetConfigPath(configuredPath);
        if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
            return null;

        try
        {
            return File.ReadAllText(target, Encoding.UTF8);
        }
        catch
        {
            return null;
        }
    }

    public EqualizerApoResult ApplyProfileSetting(
        EqualizerApoMode mode,
        string? includeFilePath,
        string? configuredTargetPath)
    {
        if (mode == EqualizerApoMode.Unchanged)
            return new EqualizerApoResult(true);

        var target = ResolveTargetConfigPath(configuredTargetPath);
        if (string.IsNullOrWhiteSpace(target))
        {
            return new EqualizerApoResult(
                false,
                "Equalizer APO의 config.txt 경로를 찾을 수 없습니다. [설정 → 오디오 · 포트 별칭]에서 경로를 지정하세요.");
        }

        if (mode == EqualizerApoMode.IncludeFile)
        {
            if (string.IsNullOrWhiteSpace(includeFilePath) || !File.Exists(includeFilePath.Trim()))
            {
                return new EqualizerApoResult(
                    false,
                    $"선택한 Equalizer APO 설정 파일을 찾을 수 없습니다: {includeFilePath}");
            }
        }

        try
        {
            EnsureBackupOnce(target);

            var content = mode switch
            {
                EqualizerApoMode.Bypass => $"{ManagedHeader}\r\n# Equalizer APO bypassed by S.A.S Selector\r\n",
                EqualizerApoMode.IncludeFile => BuildIncludeContent(includeFilePath!),
                _ => string.Empty
            };

            File.WriteAllText(target, content, Utf8NoBom);

            // Another tool (usually Equalizer APO Editor) may overwrite the file immediately.
            var written = SafeReadAllText(target);
            if (written is null || !written.StartsWith(ManagedHeader, StringComparison.Ordinal))
            {
                return new EqualizerApoResult(
                    false,
                    $"config.txt에 기록했지만 다른 프로그램이 내용을 덮어썼습니다 ({target}). Equalizer APO Editor를 닫고 다시 적용하세요.");
            }

            return IsEqualizerApoEditorRunning()
                ? new EqualizerApoResult(true, WarningMessage: EditorOpenWarning)
                : new EqualizerApoResult(true);
        }
        catch (UnauthorizedAccessException)
        {
            return new EqualizerApoResult(
                false,
                $"Equalizer APO config.txt 쓰기 권한이 없습니다 ({target}). 폴더 쓰기 권한을 허용해 주세요.");
        }
        catch (Exception ex)
        {
            return new EqualizerApoResult(false, $"Equalizer APO 적용 실패: {ex.Message}");
        }
    }

    public EqualizerApoResult RestoreConfigText(string? previousContent, string? configuredTargetPath)
    {
        if (previousContent is null)
            return new EqualizerApoResult(true);

        var target = ResolveTargetConfigPath(configuredTargetPath);
        if (string.IsNullOrWhiteSpace(target))
            return new EqualizerApoResult(false, "Equalizer APO의 config.txt 경로를 찾을 수 없습니다.");

        try
        {
            File.WriteAllText(target, previousContent, Utf8NoBom);
            return new EqualizerApoResult(true);
        }
        catch (UnauthorizedAccessException)
        {
            return new EqualizerApoResult(false, "Equalizer APO config.txt 복원 권한이 없습니다.");
        }
        catch (Exception ex)
        {
            return new EqualizerApoResult(false, $"Equalizer APO 복원 실패: {ex.Message}");
        }
    }

    public EqualizerApoResult RestoreOriginalBackup(string? configuredTargetPath)
    {
        var target = ResolveTargetConfigPath(configuredTargetPath);
        if (string.IsNullOrWhiteSpace(target))
            return new EqualizerApoResult(false, "Equalizer APO의 config.txt 경로를 찾을 수 없습니다.");

        var dir = Path.GetDirectoryName(target);
        if (string.IsNullOrWhiteSpace(dir))
            return new EqualizerApoResult(false, "유효한 Equalizer APO 경로가 아닙니다.");

        var backupPath = Path.Combine(dir, BackupFileName);
        if (!File.Exists(backupPath))
            return new EqualizerApoResult(false, "저장된 원본 백업(config.sas-backup.txt)이 아직 없습니다.");

        try
        {
            var original = File.ReadAllText(backupPath, Encoding.UTF8);
            File.WriteAllText(target, original, Utf8NoBom);
            return new EqualizerApoResult(true);
        }
        catch (UnauthorizedAccessException)
        {
            return new EqualizerApoResult(false, "Equalizer APO config.txt 쓰기 권한이 없습니다.");
        }
        catch (Exception ex)
        {
            return new EqualizerApoResult(false, $"원본 백업 복원 실패: {ex.Message}");
        }
    }

    public static string BuildIncludeContent(string includeFilePath)
    {
        var fullPath = Path.GetFullPath(includeFilePath.Trim());
        return $"{ManagedHeader}\r\nInclude: {fullPath}\r\n";
    }

    private static string? SafeReadAllText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Detects the Equalizer APO Configuration Editor (Editor.exe) so we can warn about stale buffers.</summary>
    private static bool IsEqualizerApoEditorRunning()
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("Editor"))
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is not null && path.Contains("EqualizerAPO", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // Access denied (e.g. elevation mismatch) — assume it may be the APO editor.
                    return true;
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static void EnsureBackupOnce(string targetConfigPath)
    {
        var dir = Path.GetDirectoryName(targetConfigPath);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        Directory.CreateDirectory(dir);
        var backupPath = Path.Combine(dir, BackupFileName);
        if (File.Exists(backupPath) || !File.Exists(targetConfigPath))
            return;

        var existing = File.ReadAllText(targetConfigPath, Encoding.UTF8);
        if (existing.StartsWith(ManagedHeader, StringComparison.Ordinal))
            return;

        File.WriteAllText(backupPath, existing, Utf8NoBom);
    }
}
