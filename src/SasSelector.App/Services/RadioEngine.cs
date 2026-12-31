using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SasSelector.Core.Diagnostics;
using Sentry;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public enum RadioEngineState
{
    Stopped,
    Buffering,
    Playing,
    Reconnecting,
    DeviceWait,
    Error,
}

/// <summary>
/// FM radio playback engine: ffmpeg decodes the stream to f32le PCM on a pipe,
/// <see cref="RadioMixer"/> blends broadcast + detune noise, WasapiOut renders
/// to the current default device (shared mode, so Sound Chain / EQ APO apply
/// exactly like Spotify). Signed URLs are re-resolved before expiry and after
/// failures; ffmpeg runs in a kill-on-close Job Object so app crashes cannot
/// leak it.
/// </summary>
public sealed class RadioEngine : IDisposable
{
    private readonly IWindowsAudioController _audio;
    private readonly RadioStreamResolver _resolver = new();
    private readonly RadioMixer _mixer = new();
    private readonly object _gate = new();

    private WasapiOut? _output;
    private Process? _ffmpeg;
    private CancellationTokenSource? _runCts;
    private RadioStation? _station;
    private int _generation;
    private bool _disposed;
    private bool _prebufferOnly;
    private int _deviceChangeSeq;

    public RadioEngine(IWindowsAudioController audio)
    {
        _audio = audio;
        _audio.DefaultPlaybackDeviceChanged += OnDefaultDeviceChanged;
    }

    public RadioEngineState State { get; private set; } = RadioEngineState.Stopped;
    public RadioStation? Station => _station;
    public string? ErrorMessage { get; private set; }
    public string FormatText { get; private set; } = string.Empty;

    public event EventHandler? StateChanged;

    public float Volume
    {
        get => _mixer.Volume;
        set => _mixer.Volume = Math.Clamp(value, 0f, 1f);
    }

    public void SetMix(RadioMix mix) => _mixer.SetMix(mix);

    public bool IsPlaying => State is RadioEngineState.Buffering or RadioEngineState.Playing
        or RadioEngineState.Reconnecting or RadioEngineState.DeviceWait;

    /// <summary>
    /// Start decoding a station without opening the output, so pressing play
    /// (or landing on the station) is instant instead of HLS-buffering first.
    /// </summary>
    public void Prebuffer(RadioStation station)
    {
        lock (_gate)
        {
            if (_disposed || IsPlaying)
                return;
            if (ReferenceEquals(_station, station) && _ffmpeg is { HasExited: false })
                return;
            _prebufferOnly = true;
            StartLocked(station);
        }
    }

    public void Start(RadioStation station)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            bool wasPrebuffering = _prebufferOnly && ReferenceEquals(_station, station)
                                   && _ffmpeg is { HasExited: false };
            _prebufferOnly = false;
            if (wasPrebuffering)
            {
                SetState(_mixer.HasBroadcast ? RadioEngineState.Playing : RadioEngineState.Buffering);
            }
            else
            {
                StartLocked(station);
            }
        }
        EnsureOutput();
    }

    private void StartLocked(RadioStation station)
    {
        {
            _station = station;
            int generation = ++_generation;
            _runCts?.Cancel();
            _runCts = new CancellationTokenSource();
            SetState(RadioEngineState.Buffering);
            _ = Task.Run(() => RunAsync(station, generation, _runCts.Token));
        }
    }

    public void Stop()
    {
        WasapiOut? old;
        lock (_gate)
        {
            _generation++;
            _prebufferOnly = false;
            _station = null;
            _runCts?.Cancel();
            KillFfmpeg();
            old = _output;
            _output = null;
            _mixer.Clear();
            SetState(RadioEngineState.Stopped);
        }
        StopOutputAsync(old);
    }

    private async Task RunAsync(RadioStation station, int generation, CancellationToken ct)
    {
        int attempt = 0;
        while (!ct.IsCancellationRequested && generation == _generation)
        {
            try
            {
                var resolved = await _resolver.ResolveAsync(station, ct);
                if (!_prebufferOnly)
                    EnsureOutput();
                if (!_prebufferOnly && _output is null)
                {
                    SetState(RadioEngineState.DeviceWait);
                    await Task.Delay(2000, ct);
                    continue;
                }

                _mixer.Clear();
                SetState(attempt == 0 ? RadioEngineState.Buffering : RadioEngineState.Reconnecting);
                await PumpFfmpegAsync(resolved, ct);
                attempt++;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                attempt++;
                ErrorMessage = ex.Message;
                DiagnosticsLog.Write("radio", $"engine attempt {attempt} failed: {ex.Message}");
                if (attempt >= 5)
                {
                    SetState(RadioEngineState.Error);
                    return;
                }
                SetState(RadioEngineState.Reconnecting);
            }

            try
            {
                await Task.Delay(Math.Min(1000 * (1 << Math.Min(attempt, 4)), 15000), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PumpFfmpegAsync(ResolvedStream resolved, CancellationToken ct)
    {
        string? ffmpeg = FfmpegLocator.Find();
        if (ffmpeg is null)
            throw new InvalidOperationException("ffmpeg.exe not found (tools\\ffmpeg or PATH)");

        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[]
                 {
                     "-v", "error", "-nostdin",
                     "-i", resolved.Url,
                     "-vn", "-sn", "-dn",
                     "-f", "f32le", "-ar", RadioMixer.SampleRate.ToString(), "-ac", "2", "pipe:1",
                 })
            psi.ArgumentList.Add(arg);

        var process = Process.Start(psi)
                      ?? throw new InvalidOperationException("ffmpeg failed to start");
        lock (_gate)
            _ffmpeg = process;
        JobObject.Assign(process);

        // Drain stderr or ffmpeg blocks on a full pipe.
        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync(ct)) is not null)
                    DiagnosticsLog.Write("radio-ffmpeg", line);
            }
            catch
            {
                // Process ended; nothing to drain.
            }
        }, ct);

        // Pre-emptive restart shortly before a signed URL expires.
        using var expiryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (resolved.ExpiresAt is { } expiresAt)
        {
            var untilRefresh = expiresAt - DateTimeOffset.UtcNow - TimeSpan.FromSeconds(30);
            if (untilRefresh > TimeSpan.FromSeconds(5))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(untilRefresh, expiryCts.Token);
                        DiagnosticsLog.Write("radio", "signed URL near expiry, restarting stream");
                        KillFfmpeg();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }, expiryCts.Token);
            }
        }

        var buffer = new byte[8192];
        var stream = process.StandardOutput.BaseStream;
        bool announcedPlaying = false;
        while (!ct.IsCancellationRequested)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
                break;
            _mixer.Write(buffer.AsSpan(0, read));
            if (!announcedPlaying && _mixer.HasBroadcast)
            {
                announcedPlaying = true;
                ErrorMessage = null;
                SetState(RadioEngineState.Playing);
            }
        }

        expiryCts.Cancel();
        if (!ct.IsCancellationRequested && !process.HasExited)
            process.Kill(entireProcessTree: true);
        if (!ct.IsCancellationRequested)
            throw new InvalidOperationException("stream ended");
    }

    private void EnsureOutput()
    {
        if (_output is not null)
            return;
        WasapiOut? created = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            DiagnosticsLog.Write("radio", $"opening output on '{device.FriendlyName}' state={device.State}");
            created = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 200);
            created.Init(_mixer);
            created.Play();
            if (Interlocked.CompareExchange(ref _output, created, null) is not null)
                StopOutputAsync(created);
            DiagnosticsLog.Write("radio", $"output playing, broadcastBuffered={_mixer.HasBroadcast}");
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("radio", $"output init failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            created?.Dispose();
        }
    }

    private void OnDefaultDeviceChanged(object? sender, string deviceId)
    {
        // Never recreate on the notification thread or under _gate: WasapiOut
        // Stop/Dispose can hang when the old device disappears, which used to
        // freeze the whole app (UI included) until killed.
        int seq = Interlocked.Increment(ref _deviceChangeSeq);
        _ = Task.Run(() => RecreateOutput(seq));
    }

    private void RecreateOutput(int seq)
    {
        WasapiOut? old;
        lock (_gate)
        {
            if (_disposed || !IsPlaying || seq != _deviceChangeSeq)
                return;
            DiagnosticsLog.Write("radio", "default device changed, recreating output");
            old = _output;
            _output = null;
        }

        StopOutputAsync(old);

        lock (_gate)
        {
            if (_disposed || !IsPlaying || seq != _deviceChangeSeq)
                return;
        }
        EnsureOutput();
        if (_output is not null)
        {
            DiagnosticsLog.Write("radio", "output recreated on new device");
        }
        else
        {
            DiagnosticsLog.Write("radio", "output recreate failed, will retry on next attempt");
            SentrySdk.CaptureMessage("Radio output recreate failed after device change", SentryLevel.Warning);
        }
    }

    private static void StopOutputAsync(WasapiOut? old)
    {
        if (old is null)
            return;
        var stopTask = Task.Run(() =>
        {
            try { old.Stop(); } catch { /* already stopped */ }
            try { old.Dispose(); } catch { /* already gone */ }
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (!stopTask.Wait(TimeSpan.FromSeconds(3)))
        {
            DiagnosticsLog.Write("radio", $"old output stop timed out after {sw.ElapsedMilliseconds}ms (state={old.PlaybackState}), abandoning it");
            SentrySdk.CaptureMessage($"Radio old output stop timed out ({sw.ElapsedMilliseconds}ms, state={old.PlaybackState})", SentryLevel.Warning);
        }
        else
            DiagnosticsLog.Write("radio", $"old output stopped in {sw.ElapsedMilliseconds}ms");
    }

    private void KillFfmpeg()
    {
        try
        {
            if (_ffmpeg is { HasExited: false })
                _ffmpeg.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already gone.
        }
        _ffmpeg = null;
    }

    private void SetState(RadioEngineState state)
    {
        if (State == state)
            return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _audio.DefaultPlaybackDeviceChanged -= OnDefaultDeviceChanged;
        }
        Stop();
    }
}

public static class FfmpegLocator
{
    /// <summary>Search order: bundled ffmpeg folder, tools\ffmpeg (dev), PATH.</summary>
    public static string? Find()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"),
                     Path.Combine(baseDir, "ffmpeg.exe"),
                     Path.Combine(Directory.GetCurrentDirectory(), "tools", "ffmpeg", "ffmpeg.exe"),
                 })
        {
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;
            var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}

/// <summary>Kill-on-close job so ffmpeg cannot outlive the app, even on crash.</summary>
internal static class JobObject
{
    private static readonly IntPtr Job = Create();

    private static IntPtr Create()
    {
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = 0x2000, // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            },
        };
        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(job, 9, ptr, (uint)size); // JobObjectExtendedLimitInformation
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job;
    }

    public static void Assign(Process process)
    {
        if (Job != IntPtr.Zero)
            AssignProcessToJobObject(Job, process.Handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
