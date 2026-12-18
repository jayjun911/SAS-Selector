using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SasSelector.App.Interop;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using NaudioDeviceState = NAudio.CoreAudioApi.DeviceState;

namespace SasSelector.App.Services;

public sealed class WasapiAudioService : IWindowsAudioController, IMMNotificationClient, IDisposable
{
    private static readonly TimeSpan PeakPollInterval = TimeSpan.FromMilliseconds(20);
    private const long PeakStaleMs = 1000;
    private const long SessionPeakPollMs = 200;

    // Local-output presence ("did this player render audio to the default endpoint recently?").
    // The map is filled on the background peak timer and only read (brief lock, no COM) by the media
    // timer / UI, so the 60 ms rack tick never touches COM.
    private const long PresencePollMs = 1000;
    private const long PresenceStaleMs = 4000;
    private const long PresenceGraceMs = 10_000;
    private const long PresenceRetentionMs = 10 * 60 * 1000;
    private const float PresenceAudibleFloor = 0.0001f;   // ~ -80 dBFS

    private readonly MMDeviceEnumerator _enumerator;

    // Background-only COM objects + peak cache. The UI thread must never touch a COM object that
    // another thread owns (and must never block on a lock held while a COM call is in flight): the
    // VU meter tick used to lock _gate every 10 ms while the Auto Power thread enumerated audio
    // sessions inside the same lock. Now the UI only reads these cached floats.
    private readonly object _bgGate = new();
    private readonly System.Threading.Timer _peakTimer;
    private MMDeviceEnumerator? _backgroundEnumerator;
    private float _peakLeft;
    private float _peakRight;
    private bool _peakValid;
    private long _peakStampMs;
    private long _sessionPollMs;
    private float _sessionPeakLeft;
    private float _sessionPeakRight;

    private readonly object _presenceGate = new();
    private Dictionary<string, long> _sessionAudibleMs = new(StringComparer.OrdinalIgnoreCase);
    private bool _presenceValid;
    private long _presenceStampMs;
    private long _presencePollMs;

    public WasapiAudioService()
    {
        _enumerator = new MMDeviceEnumerator();
        _enumerator.RegisterEndpointNotificationCallback(this);
        _peakTimer = new System.Threading.Timer(_ => PollPeaks(), null, PeakPollInterval, PeakPollInterval);
    }

    public event EventHandler<string>? DefaultPlaybackDeviceChanged;
    public event EventHandler? EndpointsChanged;

    public IReadOnlyList<AudioEndpointInfo> GetPlaybackEndpoints() => EnumerateEndpoints(DataFlow.Render);
    public IReadOnlyList<AudioEndpointInfo> GetRecordingEndpoints() => EnumerateEndpoints(DataFlow.Capture);

    public string? GetDefaultDeviceId(bool isRender, AudioEndpointRole role)
    {
        try
        {
            var flow = isRender ? DataFlow.Render : DataFlow.Capture;
            var naudioRole = (Role)(int)role;
            if (!_enumerator.HasDefaultAudioEndpoint(flow, naudioRole))
                return null;

            using var dev = _enumerator.GetDefaultAudioEndpoint(flow, naudioRole);
            return dev.ID;
        }
        catch
        {
            return null;
        }
    }

    public bool SetDefaultDevice(string deviceId, bool setMultimediaAndConsole, bool setCommunications)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        bool ok = true;
        if (setMultimediaAndConsole)
        {
            ok &= PolicyConfigCom.TrySetDefaultEndpoint(deviceId, AudioEndpointRole.Multimedia);
            ok &= PolicyConfigCom.TrySetDefaultEndpoint(deviceId, AudioEndpointRole.Console);
        }

        if (setCommunications)
        {
            ok &= PolicyConfigCom.TrySetDefaultEndpoint(deviceId, AudioEndpointRole.Communications);
        }

        return ok;
    }

    public bool IsAudioPlaying(
        AutoPowerAudioScope scope,
        float peakThreshold,
        IReadOnlySet<string> mappedPlaybackDeviceIds)
    {
        try
        {
            lock (_bgGate)
            {
                var enumerator = _backgroundEnumerator ??= new MMDeviceEnumerator();

                if (scope == AutoPowerAudioScope.AllPlaybackDevices)
                {
                    foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, NaudioDeviceState.Active))
                    {
                        using (dev)
                        {
                            if (IsDevicePlayingAudio(dev, peakThreshold))
                                return true;
                        }
                    }
                    return false;
                }

                if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    return false;

                using var defDev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (scope == AutoPowerAudioScope.MappedPcDevicesOnly &&
                    mappedPlaybackDeviceIds.Count > 0 &&
                    !mappedPlaybackDeviceIds.Contains(defDev.ID))
                {
                    return false;
                }

                return IsDevicePlayingAudio(defDev, peakThreshold);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the last sampled peak level (0..1) of the default playback device. Runs non-blocking on
    /// the UI thread: the samples are collected on a background timer (see <see cref="PollPeaks"/>)
    /// and combine the endpoint meter with the active sessions' meters (pre Equalizer APO).
    /// </summary>
    public bool TryGetPlaybackPeakLevels(out float left, out float right)
    {
        left = _peakLeft;
        right = _peakRight;

        if (Environment.TickCount64 - Interlocked.Read(ref _peakStampMs) > PeakStaleMs)
            return false;

        return _peakValid;
    }

    /// <summary>
    /// Loudest per-channel peaks of the active audio sessions (measured before Equalizer APO) plus, when
    /// <paramref name="refreshPresence"/> is set, the per-process "last audible" timestamps behind
    /// <see cref="GetLocalAudioPresence"/>.
    /// </summary>
    private (float Left, float Right) ReadSessionMeters(MMDevice device, bool refreshPresence)
    {
        float left = 0f, right = 0f;
        Dictionary<string, long>? audible = refreshPresence
            ? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            : null;
        bool enumerationOk = true;

        try
        {
            long now = Environment.TickCount64;
            var sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
                if (session.State != AudioSessionState.AudioSessionStateActive)
                    continue;

                var peaks = session.AudioMeterInformation.PeakValues;
                if (peaks is not { Count: > 0 })
                    continue;

                float l = Math.Clamp(peaks[0], 0f, 1f);
                float r = Math.Clamp(peaks.Count > 1 ? peaks[1] : peaks[0], 0f, 1f);
                if (l > left) left = l;
                if (r > right) right = r;

                // A session that is currently rendering (even near-silent music) marks its app as
                // local; digital silence between tracks keeps the previous timestamp inside the
                // grace window, which is exactly what avoids the false "exclusive" flash.
                if (audible is not null &&
                    Math.Max(l, r) > PresenceAudibleFloor &&
                    TryGetSessionProcessName(session, out var processName))
                {
                    audible[processName] = now;
                }
            }
        }
        catch
        {
            // Session metering is a bonus: the endpoint peaks stay valid on their own.
            enumerationOk = false;
        }

        if (audible is not null)
            PublishPresence(audible, enumerationOk);

        return (left, right);
    }

    /// <summary>Process name owning the session (NAudio exposes the PID; Process resolves the name).</summary>
    private static bool TryGetSessionProcessName(AudioSessionControl session, out string processName)
    {
        processName = string.Empty;
        try
        {
            uint pid = session.GetProcessID;
            if (pid == 0)
                return false;

            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            processName = process.ProcessName;
            return !string.IsNullOrWhiteSpace(processName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Merges the audible processes seen now with the recent history and publishes a read-only snapshot.</summary>
    private void PublishPresence(Dictionary<string, long> audibleNow, bool valid)
    {
        long now = Environment.TickCount64;

        lock (_presenceGate)
        {
            var merged = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, lastMs) in _sessionAudibleMs)
            {
                if (now - lastMs <= PresenceRetentionMs)
                    merged[name] = lastMs;
            }

            foreach (var (name, lastMs) in audibleNow)
                merged[name] = lastMs;

            _sessionAudibleMs = merged;
            _presenceValid = valid;
            _presenceStampMs = now;
        }
    }

    private void MarkPresenceInvalid()
    {
        lock (_presenceGate)
        {
            _presenceValid = false;
        }
    }

    private void ResetPresence()
    {
        lock (_presenceGate)
        {
            _sessionAudibleMs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            _presenceValid = false;
        }
    }

    /// <inheritdoc />
    public LocalAudioPresence GetLocalAudioPresence(string? appUserModelId)
    {
        if (!MediaSourceLabel.TryGetProcessName(appUserModelId, out _))
            return LocalAudioPresence.Unknown;

        long now = Environment.TickCount64;
        lock (_presenceGate)
        {
            if (!_presenceValid || now - _presenceStampMs > PresenceStaleMs)
                return LocalAudioPresence.Unknown;

            long lastMs = long.MinValue;
            foreach (var (name, stamp) in _sessionAudibleMs)
            {
                if (stamp > lastMs && MediaSourceLabel.MatchesProcessName(appUserModelId, name))
                    lastMs = stamp;
            }

            return lastMs != long.MinValue && now - lastMs <= PresenceGraceMs
                ? LocalAudioPresence.Present
                : LocalAudioPresence.Absent;
        }
    }

    private void PollPeaks()
    {
        try
        {
            lock (_bgGate)
            {
                var enumerator = _backgroundEnumerator ??= new MMDeviceEnumerator();
                bool valid = false;
                float left = 0f, right = 0f;

                if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    var peaks = device.AudioMeterInformation.PeakValues;
                    if (peaks is not null && peaks.Count > 0)
                    {
                        left = Math.Clamp(peaks[0], 0f, 1f);
                        right = Math.Clamp(peaks.Count > 1 ? peaks[1] : peaks[0], 0f, 1f);
                        valid = true;
                    }

                    // Session meters sit before the endpoint's process chain (Equalizer APO). A room
                    // correction profile that trims the level for high-efficiency speakers (the user's
                    // Lowther chain uses -8 dB) would otherwise keep the needle parked even though music
                    // is playing, so the VU follows the louder of the endpoint and the active sessions.
                    if (Environment.TickCount64 - Interlocked.Read(ref _sessionPollMs) >= SessionPeakPollMs)
                    {
                        Interlocked.Exchange(ref _sessionPollMs, Environment.TickCount64);

                        // Attribute current session peaks to their processes once per second (see
                        // GetLocalAudioPresence); the cheap 200 ms peak read skips the PID lookup.
                        bool refreshPresence =
                            Environment.TickCount64 - Interlocked.Read(ref _presencePollMs) >= PresencePollMs;
                        if (refreshPresence)
                            Interlocked.Exchange(ref _presencePollMs, Environment.TickCount64);

                        var (sessionLeft, sessionRight) = ReadSessionMeters(device, refreshPresence);
                        _sessionPeakLeft = sessionLeft;
                        _sessionPeakRight = sessionRight;
                    }

                    if (_sessionPeakLeft > left)
                        left = _sessionPeakLeft;
                    if (_sessionPeakRight > right)
                        right = _sessionPeakRight;

                    if (left > 0f || right > 0f)
                        valid = true;
                }
                else if (Environment.TickCount64 - Interlocked.Read(ref _presencePollMs) >= PresencePollMs)
                {
                    // No default endpoint -> the presence probe cannot answer (Unknown, not Absent).
                    Interlocked.Exchange(ref _presencePollMs, Environment.TickCount64);
                    MarkPresenceInvalid();
                }

                _peakLeft = left;
                _peakRight = right;
                _peakValid = valid;
                Interlocked.Exchange(ref _peakStampMs, Environment.TickCount64);
            }
        }
        catch
        {
            _peakValid = false;
            Interlocked.Exchange(ref _peakStampMs, Environment.TickCount64);
            MarkPresenceInvalid();
        }
    }

    private static bool IsDevicePlayingAudio(MMDevice device, float peakThreshold)
    {
        try
        {
            float peak = device.AudioMeterInformation.MasterPeakValue;
            if (peak <= peakThreshold)
                return false;

            var sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                if (sessions[i].State == AudioSessionState.AudioSessionStateActive)
                    return true;
            }
            return peak > peakThreshold;
        }
        catch
        {
            return false;
        }
    }

    private IReadOnlyList<AudioEndpointInfo> EnumerateEndpoints(DataFlow flow)
    {
        var list = new List<AudioEndpointInfo>();
        try
        {
            var defMm = GetDefaultDeviceId(flow == DataFlow.Render, AudioEndpointRole.Multimedia);
            var defComm = GetDefaultDeviceId(flow == DataFlow.Render, AudioEndpointRole.Communications);

            foreach (var dev in _enumerator.EnumerateAudioEndPoints(flow, NaudioDeviceState.Active))
            {
                using (dev)
                {
                    list.Add(new AudioEndpointInfo(
                        dev.ID,
                        dev.FriendlyName,
                        flow == DataFlow.Render,
                        string.Equals(dev.ID, defMm, StringComparison.OrdinalIgnoreCase),
                        string.Equals(dev.ID, defComm, StringComparison.OrdinalIgnoreCase)));
                }
            }
        }
        catch
        {
        }

        return list.OrderBy(e => e.FriendlyName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia && !string.IsNullOrWhiteSpace(defaultDeviceId))
        {
            // The session snapshot belonged to the previous endpoint; re-learn it instead of claiming
            // stale local playback (or a stale exclusive mode) for the grace window.
            ResetPresence();
            DefaultPlaybackDeviceChanged?.Invoke(this, defaultDeviceId);
        }
    }

    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) => EndpointsChanged?.Invoke(this, EventArgs.Empty);
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) => EndpointsChanged?.Invoke(this, EventArgs.Empty);
    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, NaudioDeviceState newState) => EndpointsChanged?.Invoke(this, EventArgs.Empty);
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try
        {
            _peakTimer.Dispose();
        }
        catch
        {
        }

        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch
        {
        }
        _enumerator.Dispose();

        lock (_bgGate)
        {
            _backgroundEnumerator?.Dispose();
            _backgroundEnumerator = null;
        }
    }
}
