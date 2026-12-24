using System.IO;
using NAudio.Wave;
using SasSelector.Core.Models;

namespace SasSelector.App.Services;

/// <summary>
/// ISampleProvider that mixes the broadcast PCM ring buffer with generated
/// detune noise. DSP per design doc section 3.4: broadcast gain, one-pole
/// lowpass, stereo side gain, band-limited noise with crackle, all smoothed
/// so dial moves never click. 48 kHz float stereo throughout.
/// </summary>
public sealed class RadioMixer : ISampleProvider
{
    public const int SampleRate = 48000;
    private const int Channels = 2;
    private const int RingFrames = SampleRate * 15; // 15 s jitter buffer

    private readonly float[] _ring = new float[RingFrames * Channels];
    private readonly object _gate = new();
    private int _writePos;
    private int _readPos;
    private int _availableFrames;

    private RadioMix _target = new(1, 0, 20000, 1, true);
    private double _broadcastGain = 1, _noiseGain, _sideGain = 1;
    private double _lpL, _lpR;
    private double _noiseLp, _noiseHp;
    private readonly Random _random = new();
    private int _crackleFrames;
    private float[] _scratch = new float[8192];
    private static readonly float[][] Loops = LoadClips("loop");
    private static readonly float[][] Bursts = LoadClips("burst");
    private int _loopClip, _loopPos, _burstClip = -1, _burstPos, _burstCooldown;

    private static float[][] LoadClips(string prefix)
    {
        var clips = new List<float[]>();
        string dir = Path.Combine(AppContext.BaseDirectory, "radio-noise");
        if (!Directory.Exists(dir)) return clips.ToArray();
        foreach (string file in Directory.GetFiles(dir, prefix + "*.wav").OrderBy(f => f))
        {
            byte[] bytes = File.ReadAllBytes(file);
            int data = 44;
            var samples = new float[(bytes.Length - data) / 2];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(bytes, data + i * 2) / 32768f;
            clips.Add(samples);
        }
        return clips.ToArray();
    }

    private double NextClipNoise()
    {
        if (Loops.Length == 0) return 0;
        float[] loop = Loops[_loopClip];
        double v = loop[_loopPos++] * 0.55;
        if (_loopPos >= loop.Length) { _loopPos = 0; _loopClip = _random.Next(Loops.Length); }
        if (_burstClip >= 0)
        {
            float[] burst = Bursts[_burstClip];
            v += burst[_burstPos++] * 0.8;
            if (_burstPos >= burst.Length) { _burstClip = -1; _burstCooldown = _random.Next(24000, 120000); }
        }
        else if (Bursts.Length > 0 && --_burstCooldown <= 0 && _random.NextDouble() < 0.0002)
        {
            _burstClip = _random.Next(Bursts.Length); _burstPos = 0;
        }
        return v;
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    public float Volume { get; set; } = 0.8f;

    /// <summary>True once broadcast PCM has arrived (buffering -> playing).</summary>
    public bool HasBroadcast { get { lock (_gate) return _availableFrames > SampleRate / 2; } }

    public void SetMix(RadioMix mix) => _target = mix;

    public void Write(ReadOnlySpan<byte> pcmF32Le)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(pcmF32Le);
        int frames = samples.Length / Channels;
        lock (_gate)
        {
            int first = Math.Min(frames, RingFrames - _writePos);
            samples[..(first * Channels)].CopyTo(_ring.AsSpan(_writePos * Channels));
            if (frames > first)
                samples[(first * Channels)..(frames * Channels)].CopyTo(_ring.AsSpan(0));
            _writePos = (_writePos + frames) % RingFrames;
            _availableFrames += frames;
            if (_availableFrames > RingFrames)
            {
                _readPos = (_readPos + (_availableFrames - RingFrames)) % RingFrames;
                _availableFrames = RingFrames;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _availableFrames = 0;
            _readPos = _writePos;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / Channels;
        double noiseCeiling = Math.Pow(10.0, RadioMixCurve.NoiseCeilingDbfs / 20.0);
        // One-pole lowpass coefficient from the target cutoff.
        double alpha = 1.0 - Math.Exp(-2.0 * Math.PI * _target.LowpassHz / SampleRate);
        const double smooth = 0.002; // per-sample gain smoothing (~10 ms)

        // Pull the whole block under one lock; per-sample locking starves
        // the audio thread against the ffmpeg writer and stutters.
        if (_scratch.Length < count)
            _scratch = new float[count];
        int got;
        lock (_gate)
        {
            got = Math.Min(frames, _availableFrames);
            int first = Math.Min(got, RingFrames - _readPos);
            _ring.AsSpan(_readPos * Channels, first * Channels).CopyTo(_scratch);
            if (got > first)
                _ring.AsSpan(0, (got - first) * Channels).CopyTo(_scratch.AsSpan(first * Channels));
            _readPos = (_readPos + got) % RingFrames;
            _availableFrames -= got;
        }

        for (int i = 0; i < frames; i++)
        {
            _broadcastGain += (_target.BroadcastGain - _broadcastGain) * smooth;
            _noiseGain += (_target.NoiseGain - _noiseGain) * smooth;
            _sideGain += (_target.SideGain - _sideGain) * smooth;

            float inL = i < got ? _scratch[i * Channels] : 0;
            float inR = i < got ? _scratch[i * Channels + 1] : 0;

            _lpL += alpha * (inL - _lpL);
            _lpR += alpha * (inR - _lpR);
            double mid = (_lpL + _lpR) * 0.5;
            double side = (_lpL - _lpR) * 0.5 * _sideGain;
            double bcL = (mid + side) * _broadcastGain;
            double bcR = (mid - side) * _broadcastGain;

            double noise = (NextNoise() * 0.6 + NextClipNoise()) * _noiseGain * noiseCeiling * 2.2;

            int idx = offset + i * Channels;
            buffer[idx] = (float)((bcL + noise) * Volume);
            buffer[idx + 1] = (float)((bcR + noise) * Volume);
        }
        return count;
    }

    private double NextNoise()
    {
        // White -> lowpass (6 kHz) -> highpass (300 Hz): FM hiss band.
        double white = _random.NextDouble() * 2.0 - 1.0;
        _noiseLp += 0.55 * (white - _noiseLp);
        _noiseHp += 0.04 * (_noiseLp - _noiseHp);
        double hiss = (_noiseLp - _noiseHp) * 2.2;

        if (_crackleFrames > 0)
        {
            _crackleFrames--;
            hiss += (_random.NextDouble() * 2.0 - 1.0) * 0.8;
        }
        else if (_random.NextDouble() < 0.00008)
        {
            _crackleFrames = _random.Next(96, 480); // 2-10 ms burst
        }
        return Math.Clamp(hiss, -1.0, 1.0);
    }
}
