#if IOS || MACCATALYST
using AVFoundation;
using Foundation;

namespace SasSelector.Mobile.Services;

/// <summary>
/// iOS microphone meter: AVAudioEngine input tap with PlayAndRecord + MixWithOthers, so other
/// audio keeps playing. The first StartAsync call asks for the microphone permission; inside
/// LiveContainer the prompt belongs to LiveContainer, a direct sideload shows S.A.S Selector.
/// </summary>
public sealed class MicLevelService : IMicLevelService, IDisposable
{
    private const uint TapBufferSize = 1024;

    private readonly float[] _samples = new float[4096];
    private readonly short[] _samples16 = new short[4096];
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    private AVAudioEngine? _engine;
    private AVAudioSession? _session;
    private volatile float _peak;
    private float _envelope;
    private double _lastMs;
    private bool _running;

    public bool IsRunning => _running;
    public float Peak => _peak;

    public async Task<bool> StartAsync()
    {
        if (_running)
            return true;

        // NSMicrophoneUsageDescription is mandatory: accessing AVAudioEngine.InputNode without
        // it terminates the app. Request the TCC permission before creating the engine.
        PermissionStatus status = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.Microphone>();

        if (status != PermissionStatus.Granted)
            return false;

        AVAudioSession session = AVAudioSession.SharedInstance();
        NSError? categoryError = session.SetCategory(
            AVAudioSessionCategory.PlayAndRecord,
            AVAudioSessionCategoryOptions.MixWithOthers | AVAudioSessionCategoryOptions.DefaultToSpeaker);
        if (categoryError is not null)
            return false;

        if (!session.SetActive(true, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _))
        {
            session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
            return false;
        }

        var engine = new AVAudioEngine();
        try
        {
            var input = engine.InputNode;
            var format = input.GetBusOutputFormat((nuint)0);
            if (format is null || format.ChannelCount == 0)
            {
                engine.Dispose();
                session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
                return false;
            }

            input.InstallTapOnBus((nuint)0, TapBufferSize, format, OnAudio);
            engine.Prepare();
            if (!engine.StartAndReturnError(out _))
            {
                input.RemoveTapOnBus((nuint)0);
                engine.Dispose();
                session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
                return false;
            }
        }
        catch
        {
            try
            {
                engine.Dispose();
            }
            catch
            {
            }

            try
            {
                session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
            }
            catch
            {
            }

            return false;
        }

        _engine = engine;
        _session = session;
        _running = true;
        return true;
    }

    /// <summary>Audio render-thread callback: peak + fast-attack/slow-release envelope.</summary>
    private void OnAudio(AVAudioPcmBuffer buffer, AVAudioTime when)
    {
        if (!_running)
            return;

        int frames = (int)buffer.FrameLength;
        if (frames <= 0)
            return;

        int count = Math.Min(frames, _samples.Length);
        float level = 0f;

        IntPtr floatData = buffer.FloatChannelData;
        if (floatData != IntPtr.Zero)
        {
            IntPtr channel = System.Runtime.InteropServices.Marshal.ReadIntPtr(floatData);
            if (channel != IntPtr.Zero)
            {
                System.Runtime.InteropServices.Marshal.Copy(channel, _samples, 0, count);
                for (int i = 0; i < count; i++)
                {
                    float value = Math.Abs(_samples[i]);
                    if (value > level)
                        level = value;
                }

                if (level > 1f)
                    level = 1f;
            }
        }
        else
        {
            IntPtr shortData = buffer.Int16ChannelData;
            if (shortData != IntPtr.Zero)
            {
                IntPtr channel = System.Runtime.InteropServices.Marshal.ReadIntPtr(shortData);
                if (channel != IntPtr.Zero)
                {
                    System.Runtime.InteropServices.Marshal.Copy(channel, _samples16, 0, count);
                    int max = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int value = Math.Abs((int)_samples16[i]);
                        if (value > max)
                            max = value;
                    }

                    level = Math.Min(1f, max / 32768f);
                }
            }
        }

        if (level <= 0f)
            return;

        double nowMs = _clock.Elapsed.TotalMilliseconds;
        double dtMs = Math.Clamp(nowMs - _lastMs, 1.0, 200.0);
        _lastMs = nowMs;

        double tau = Math.Max(1.0, level > _envelope ? MicLevelTuning.AttackMs : MicLevelTuning.ReleaseMs);
        double factor = 1.0 - Math.Exp(-dtMs / tau);
        _envelope += (float)((level - _envelope) * factor);

        if (_envelope < 1e-6f)
            _envelope = 0f;

        _peak = _envelope;
    }

    public void Stop()
    {
        _running = false;
        _peak = 0f;
        _envelope = 0f;

        var engine = _engine;
        _engine = null;
        if (engine is not null)
        {
            try
            {
                engine.InputNode.RemoveTapOnBus((nuint)0);
            }
            catch
            {
            }

            try
            {
                engine.Stop();
            }
            catch
            {
            }

            try
            {
                engine.Dispose();
            }
            catch
            {
            }
        }

        var session = _session;
        _session = null;
        if (session is not null)
        {
            try
            {
                session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
            }
            catch
            {
            }
        }
    }

    public void Dispose() => Stop();
}
#endif
