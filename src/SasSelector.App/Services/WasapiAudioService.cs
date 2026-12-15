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

    /// <summary>Loudest per-channel peaks of the active audio sessions (measured before Equalizer APO).</summary>
    private static (float Left, float Right) ReadLoudestSessionPeaks(MMDevice device)
    {
        float left = 0f, right = 0f;

        try
        {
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
            }
        }
        catch
        {
            // Session metering is a bonus: the endpoint peaks stay valid on their own.
        }

        return (left, right);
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
                        var (sessionLeft, sessionRight) = ReadLoudestSessionPeaks(device);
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
