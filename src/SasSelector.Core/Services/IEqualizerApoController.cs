using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public sealed record EqualizerApoResult(bool Success, string? ErrorMessage = null, string? WarningMessage = null);

public interface IEqualizerApoController
{
    string? ResolveTargetConfigPath(string? configuredPath);
    string? ReadCurrentConfigText(string? configuredPath);
    EqualizerApoResult ApplyProfileSetting(EqualizerApoMode mode, string? includeFilePath, string? configuredTargetPath);
    EqualizerApoResult RestoreConfigText(string? previousContent, string? configuredTargetPath);
    EqualizerApoResult RestoreOriginalBackup(string? configuredTargetPath);
}
