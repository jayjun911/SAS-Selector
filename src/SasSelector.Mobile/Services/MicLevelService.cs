#if ANDROID
using Android.Media;
#endif
#if IOS || MACCATALYST
using AVFoundation;
using Foundation;
#endif

namespace SasSelector.Mobile.Services;

/// <summary>
/// Microphone level source for the rack VU meter. The deck samples the phone microphone and maps the
/// peak to the needle with the same <c>VuMeterScale</c> rules as the Windows rack.
/// </summary>
public interface IMicLevelService
{
    bool IsRunning { get; }

    /// <summary>Latest peak level (0..1, linear). 0 when the meter is not running.</summary>
    float Peak { get; }

    /// <summary>Requests the record permission and starts capturing. False when denied/unavailable.</summary>
    Task<bool> StartAsync();

    void Stop();
}

#if ANDROID
/// <summary>
/// Android microphone meter: AudioRecord (unprocessed source so AGC/AEC cannot distort the level).
/// Reads short buffers on a background thread and keeps the latest peak.
/// </summary>
public sealed class MicLevelService : IMicLevelService, IDisposable
{
    private const int SampleRate = 44100;

    private AudioRecord? _record;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile float _peak;

    public bool IsRunning => _loop is { IsCompleted: false };
    public float Peak => _peak;

    public async Task<bool> StartAsync()
    {
        if (IsRunning)
            return true;

        PermissionStatus status = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.Microphone>();

        if (status != PermissionStatus.Granted)
            return false;

        int minBuffer = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, Encoding.Pcm16bit);
        if (minBuffer <= 0)
            minBuffer = 4096;

        // Read in small chunks (6-23 ms): the old "one min-buffer read" meant a new level only every
        // 50-160 ms, which made the needle react in visible steps. AudioRecord buffers internally, so a
        // small read size costs nothing extra.
        int samples = Math.Clamp(minBuffer / 2, 256, 1024);

        // AudioSource.Mic first: on many phones 'Unprocessed' initializes but delivers silence.
        AudioRecord? record = TryCreate(AudioSource.Mic, samples) ?? TryCreate(AudioSource.Unprocessed, samples);
        if (record is null)
            return false;

        try
        {
            record.StartRecording();
        }
        catch
        {
            SafeRelease(record);
            return false;
        }

        _record = record;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(record, samples, _cts.Token));
        return true;
    }

    private static AudioRecord? TryCreate(AudioSource source, int samples)
    {
        try
        {
            var record = new AudioRecord(source, SampleRate, ChannelIn.Mono, Encoding.Pcm16bit, samples * 4);
            if (record.State != State.Initialized)
            {
                SafeRelease(record);
                return null;
            }

            return record;
        }
        catch
        {
            return null;
        }
    }

    private async Task LoopAsync(AudioRecord record, int samples, CancellationToken ct)
    {
        var buffer = new short[samples];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double lastMs = 0;
        float envelope = 0f;

        while (!ct.IsCancellationRequested)
        {
            int read;
            try
            {
                read = record.Read(buffer, 0, buffer.Length);
            }
            catch
            {
                // Do not kill the meter on a transient read error (device busy / route change).
                try
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                continue;
            }

            if (read <= 0)
            {
                await Task.Delay(30, ct).ConfigureAwait(false);
                continue;
            }

            int max = 0;
            for (int i = 0; i < read; i++)
            {
                int value = Math.Abs((int)buffer[i]);
                if (value > max)
                    max = value;
            }

            // Envelope at audio rate: fast attack, slow release. The view model then sees a smooth,
            // current level instead of a step every buffer with a long hold.
            double nowMs = clock.Elapsed.TotalMilliseconds;
            double dtMs = Math.Clamp(nowMs - lastMs, 1.0, 200.0);
            lastMs = nowMs;

            float level = Math.Min(1f, max / 32768f);
            double tau = Math.Max(1.0, level > envelope ? MicLevelTuning.AttackMs : MicLevelTuning.ReleaseMs);
            double factor = 1.0 - Math.Exp(-dtMs / tau);
            envelope += (float)((level - envelope) * factor);

            if (envelope < 1e-6f)
                envelope = 0f;

            _peak = envelope;
        }
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        var record = _record;
        _record = null;
        if (record is not null)
            SafeRelease(record, stop: true);

        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _peak = 0f;
    }

    private static void SafeRelease(AudioRecord record, bool stop = false)
    {
        try
        {
            if (stop)
                record.Stop();
        }
        catch
        {
        }

        try
        {
            record.Release();
        }
        catch
        {
        }

        try
        {
            record.Dispose();
        }
        catch
        {
        }
    }

    public void Dispose() => Stop();
}
#elif !IOS && !MACCATALYST
/// <summary>
/// Placeholder meter for platforms without a capture implementation yet.
/// The needle simply stays parked and the settings card reports it as unavailable.
/// </summary>
public sealed class MicLevelService : IMicLevelService
{
    public bool IsRunning => false;
    public float Peak => 0f;
    public Task<bool> StartAsync() => Task.FromResult(false);
    public void Stop()
    {
    }
}
#endif
