using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public enum AutoPowerStatus
{
    Disabled,
    OfflineOrLocked,
    SuspendedExcludedSource,
    ManualOffCooldown,
    WaitingPlaybackDebounce,
    ActivePlaying,
    IdleCountingDown,
    AutoOnDisabled,
    AutoOffDisabled
}

public enum AutoPowerCommand
{
    None,
    TurnOn,
    TurnOff
}

/// <summary>Where the "audio is playing" decision came from (for status messages / diagnosis).</summary>
public enum AutoPowerPlaybackSource
{
    None,
    PeakMeter,
    /// <summary>GSMTC playing while the endpoint is silent - exclusive mode / another device.</summary>
    MediaSession,
    /// <summary>GSMTC playing, the app renders locally but the meter is momentarily silent (track gap).</summary>
    MediaSessionLocal
}

public sealed record AutoPowerEvaluation(
    AutoPowerStatus Status,
    AutoPowerCommand Command,
    int RemainingSilenceSeconds,
    string StatusMessage);

public sealed class AutoPowerController
{
    private readonly Func<DateTime> _utcNow;

    private DateTime? _playbackDetectedSinceUtc;
    private DateTime? _silenceStartedUtc;
    private DateTime _manualOffCooldownUntilUtc = DateTime.MinValue;
    private bool _waitingForSilenceAfterManualOff;

    public AutoPowerController(Func<DateTime>? utcNow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public void NotifyManualPowerOff(AutoPowerConfig config)
    {
        var now = _utcNow();
        _manualOffCooldownUntilUtc = now.AddSeconds(Math.Max(0, config.ManualOffCooldownSeconds));
        _waitingForSilenceAfterManualOff = true;
        _playbackDetectedSinceUtc = null;
        _silenceStartedUtc = null;
    }

    public void ResetTimers()
    {
        _playbackDetectedSinceUtc = null;
        _silenceStartedUtc = null;
    }

    /// <summary>
    /// Combines the two "audio is playing" signals: the WASAPI peak meter (shared mode players) and the
    /// GSMTC media session (exclusive-mode players such as Roon, whose endpoint meter stays silent).
    /// </summary>
    public static bool IsAudioPlaying(
        bool peakMeterPlaying,
        MediaSessionActivity media,
        AutoPowerConfig config)
        => peakMeterPlaying || (config.KeepAliveOnMediaSession && media.IsPlaying);

    public AutoPowerEvaluation Evaluate(
        AutoPowerConfig config,
        DeviceState? deviceState,
        bool isOnline,
        bool isAudioPlaying,
        IReadOnlySet<int> excludedSasSources,
        PortAliases? aliases = null,
        AutoPowerPlaybackSource playbackSource = AutoPowerPlaybackSource.None,
        string? playbackSourceLabel = null)
    {
        if (!config.IsEnabled)
        {
            ResetTimers();
            return new AutoPowerEvaluation(AutoPowerStatus.Disabled, AutoPowerCommand.None, 0, "자동 전원 비활성");
        }

        if (!isOnline || deviceState is null || deviceState.IsHardwareMenuLocked)
        {
            ResetTimers();
            return new AutoPowerEvaluation(AutoPowerStatus.OfflineOrLocked, AutoPowerCommand.None, 0, "기기 오프라인 또는 본체 잠금");
        }

        // Core Protection: If current SAS source is marked as Excluded (e.g. external LP/CDP), never auto-switch power.
        if (excludedSasSources.Contains(deviceState.SourceIndex))
        {
            ResetTimers();
            var srcLabel = aliases is null
                ? PortAliasHelper.GetRoleName(PortKind.Source, deviceState.SourceIndex)
                : PortAliasHelper.FormatDisplay(aliases, PortKind.Source, deviceState.SourceIndex);
            return new AutoPowerEvaluation(
                AutoPowerStatus.SuspendedExcludedSource,
                AutoPowerCommand.None,
                0,
                $"자동 전원 제외 중: {srcLabel} 사용 중");
        }

        var now = _utcNow();

        if (!isAudioPlaying)
        {
            _waitingForSilenceAfterManualOff = false;
            _playbackDetectedSinceUtc = null;

            if (!deviceState.IsPoweredOn)
            {
                _silenceStartedUtc = null;
                return new AutoPowerEvaluation(AutoPowerStatus.IdleCountingDown, AutoPowerCommand.None, 0, "대기 중 (전원 꺼짐)");
            }

            if (!config.AutoOffEnabled)
            {
                _silenceStartedUtc = null;
                return new AutoPowerEvaluation(AutoPowerStatus.AutoOffDisabled, AutoPowerCommand.None, 0, "자동 OFF 비활성 (전원 ON 유지)");
            }

            _silenceStartedUtc ??= now;
            double silentSec = (now - _silenceStartedUtc.Value).TotalSeconds;
            int remaining = Math.Max(0, (int)Math.Ceiling(config.SilenceTimeoutSeconds - silentSec));

            if (silentSec >= config.SilenceTimeoutSeconds)
            {
                _silenceStartedUtc = null;
                return new AutoPowerEvaluation(AutoPowerStatus.IdleCountingDown, AutoPowerCommand.TurnOff, 0, "무음 시간 경과 → 전원 끄기 실행");
            }

            return new AutoPowerEvaluation(
                AutoPowerStatus.IdleCountingDown,
                AutoPowerCommand.None,
                remaining,
                $"무음 감지: {remaining}초 후 자동 전원 끄기");
        }

        // Audio IS playing
        _silenceStartedUtc = null;

        // Exclusive-mode players (Roon ...) are only visible through the GSMTC media session.
        // MediaSessionLocal = the same app renders to this PC but the meter is momentarily silent
        // (track gap) - power is kept, and the message must not claim "exclusive mode".
        bool fromSession = playbackSource is AutoPowerPlaybackSource.MediaSession or AutoPowerPlaybackSource.MediaSessionLocal;
        bool localTrackGap = playbackSource == AutoPowerPlaybackSource.MediaSessionLocal;
        string sessionSource = string.IsNullOrWhiteSpace(playbackSourceLabel) ? "PC" : playbackSourceLabel;

        if (deviceState.IsPoweredOn)
        {
            _playbackDetectedSinceUtc = null;
            _waitingForSilenceAfterManualOff = false;
            return new AutoPowerEvaluation(
                AutoPowerStatus.ActivePlaying,
                AutoPowerCommand.None,
                0,
                fromSession
                    ? (localTrackGap
                        ? $"{sessionSource} 미디어 재생 중 (구간 무음) → 전원 유지"
                        : $"{sessionSource} 미디어 재생 중 (독점 모드) → 전원 유지")
                    : "PC 사운드 재생 감지 중 (전원 ON 유지)");
        }

        // Device is OFF while audio is playing: with Auto ON disabled the power stays OFF.
        if (!config.AutoOnEnabled)
        {
            _playbackDetectedSinceUtc = null;
            return new AutoPowerEvaluation(AutoPowerStatus.AutoOnDisabled, AutoPowerCommand.None, 0, "자동 ON 비활성 (전원 OFF 유지)");
        }

        // Device is OFF while audio is playing: respect manual-off cooldown/silence latch
        if (_waitingForSilenceAfterManualOff || now < _manualOffCooldownUntilUtc)
        {
            _playbackDetectedSinceUtc = null;
            return new AutoPowerEvaluation(AutoPowerStatus.ManualOffCooldown, AutoPowerCommand.None, 0, "수동 전원 끄기 보호 대기 중");
        }

        _playbackDetectedSinceUtc ??= now;
        if ((now - _playbackDetectedSinceUtc.Value).TotalSeconds >= config.PlaybackDebounceSeconds)
        {
            _playbackDetectedSinceUtc = null;
            return new AutoPowerEvaluation(
                AutoPowerStatus.WaitingPlaybackDebounce,
                AutoPowerCommand.TurnOn,
                0,
                fromSession
                    ? $"{sessionSource} 미디어 재생 감지 → 자동 전원 켜기"
                    : "사운드 감지 → 자동 전원 켜기");
        }

        int debounceRemaining = Math.Max(
            0,
            (int)Math.Ceiling(config.PlaybackDebounceSeconds - (now - _playbackDetectedSinceUtc.Value).TotalSeconds));

        return new AutoPowerEvaluation(
            AutoPowerStatus.WaitingPlaybackDebounce,
            AutoPowerCommand.None,
            0,
            fromSession
                ? $"{sessionSource} 미디어 재생 확인 중... ({debounceRemaining}초 후 전원 켜기)"
                : $"사운드 재생 확인 중... ({debounceRemaining}초 후 전원 켜기)");
    }
}
