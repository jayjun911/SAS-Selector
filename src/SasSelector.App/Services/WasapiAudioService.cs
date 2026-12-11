using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using SasSelector.App.Interop;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using NaudioDeviceState = NAudio.CoreAudioApi.DeviceState;

namespace SasSelector.App.Services;

public sealed class WasapiAudioService : IWindowsAudioController, IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _enumerator;
    private readonly object _gate = new();

    public WasapiAudioService()
    {
        _enumerator = new MMDeviceEnumerator();
        _enumerator.RegisterEndpointNotificationCallback(this);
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
            lock (_gate)
            {
                if (scope == AutoPowerAudioScope.AllPlaybackDevices)
                {
                    foreach (var dev in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, NaudioDeviceState.Active))
                    {
                        using (dev)
                        {
                            if (IsDevicePlayingAudio(dev, peakThreshold))
                                return true;
                        }
                    }
                    return false;
                }

                if (!_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    return false;

                using var defDev = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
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

    public bool TryGetPlaybackPeakLevels(out float left, out float right)
    {
        left = 0f;
        right = 0f;

        try
        {
            lock (_gate)
            {
                if (!_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    return false;

                using var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var peaks = device.AudioMeterInformation.PeakValues;
                if (peaks is null || peaks.Count == 0)
                    return false;

                left = Math.Clamp(peaks[0], 0f, 1f);
                right = Math.Clamp(peaks.Count > 1 ? peaks[1] : peaks[0], 0f, 1f);
                return true;
            }
        }
        catch
        {
            return false;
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
            _enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch
        {
        }
        _enumerator.Dispose();
    }
}
