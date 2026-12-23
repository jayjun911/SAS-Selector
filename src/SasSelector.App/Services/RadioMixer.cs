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
    private const int RingFrames = SampleRate * 3; // 3 s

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

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    public float Volume { get; set; } = 0.8f;

    /// <summary>True once broadcast PCM has arrived (buffering -> playing).</summary>
    public bool HasBroadcast { get { lock (_gate) return _availableFrames > SampleRate / 4; } }

    public void SetMix(RadioMix mix) => _target = mix;

    public void Write(ReadOnlySpan<byte> pcmF32Le)
    {
        int frames = pcmF32Le.Length / (sizeof(float) * Channels);
        lock (_gate)
        {
            for (int i = 0; i < frames; i++)
            {
                float l = BitConverter.ToSingle(pcmF32Le.Slice(i * 8, 4));
                float r = BitConverter.ToSingle(pcmF32Le.Slice(i * 8 + 4, 4));
                _ring[_writePos * Channels] = l;
                _ring[_writePos * Channels + 1] = r;
                _writePos = (_writePos + 1) % RingFrames;
                if (_availableFrames < RingFrames)
                    _availableFrames++;
                else
                    _readPos = (_readPos + 1) % RingFrames; // drop oldest on overrun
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

        for (int i = 0; i < frames; i++)
        {
            _broadcastGain += (_target.BroadcastGain - _broadcastGain) * smooth;
            _noiseGain += (_target.NoiseGain - _noiseGain) * smooth;
            _sideGain += (_target.SideGain - _sideGain) * smooth;

            float inL = 0, inR = 0;
            lock (_gate)
            {
                if (_availableFrames > 0)
                {
                    inL = _ring[_readPos * Channels];
                    inR = _ring[_readPos * Channels + 1];
                    _readPos = (_readPos + 1) % RingFrames;
                    _availableFrames--;
                }
            }

            _lpL += alpha * (inL - _lpL);
            _lpR += alpha * (inR - _lpR);
            double mid = (_lpL + _lpR) * 0.5;
            double side = (_lpL - _lpR) * 0.5 * _sideGain;
            double bcL = (mid + side) * _broadcastGain;
            double bcR = (mid - side) * _broadcastGain;

            double noise = NextNoise() * _noiseGain * noiseCeiling;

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
