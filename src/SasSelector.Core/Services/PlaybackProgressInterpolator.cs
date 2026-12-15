using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Smoothes the album-view playhead. The GSMTC poll runs once per second and reports the player
/// position with some delivery latency, so a fresh snapshot can sit slightly <b>behind</b> the value
/// that was already interpolated on screen - which made the progress bar wobble backwards and jump
/// forward again. While playing, the playhead only moves forward; a real seek or a track change
/// re-anchors it.
/// </summary>
public sealed class PlaybackProgressInterpolator
{
    /// <summary>Regressions smaller than this are treated as poll jitter (ignored).</summary>
    public const long RewindToleranceMs = 1500;

    /// <summary>A bigger backward jump is a real seek and is honoured.</summary>
    public const long SeekThresholdMs = 5000;

    private long _anchorMs;
    private DateTime _anchorUtc = DateTime.UtcNow;
    private string _trackKey = string.Empty;
    private bool _playing;

    /// <summary>Playhead position in milliseconds for the given wall clock (never negative).</summary>
    public long PositionMs(DateTime nowUtc)
    {
        long position = _anchorMs;
        if (_playing)
            position += (long)Math.Max(0, (nowUtc - _anchorUtc).TotalMilliseconds);

        return Math.Max(0, position);
    }

    /// <summary>Playhead position at the current wall clock.</summary>
    public long PositionMs() => PositionMs(DateTime.UtcNow);

    /// <summary>
    /// Feeds a fresh poll snapshot. Keeps the current anchor when the poll is slightly behind the
    /// interpolated playhead, re-anchors on forward progress, track changes and real seeks.
    /// </summary>
    public void Sync(MediaPlaybackSnapshot snapshot, DateTime snapshotUtc)
    {
        long positionMs = Math.Max(0, (long)Math.Round(snapshot.Position.TotalMilliseconds));
        string key = TrackKey(snapshot);
        bool trackChanged = !string.Equals(key, _trackKey, StringComparison.Ordinal);
        long displayed = PositionMs(snapshotUtc);

        if (trackChanged ||
            !snapshot.HasSession ||
            !snapshot.IsPlaying ||
            positionMs > displayed ||
            displayed - positionMs > SeekThresholdMs)
        {
            _trackKey = key;
            _anchorMs = positionMs;
            _anchorUtc = snapshotUtc;
        }

        _playing = snapshot.HasSession && snapshot.IsPlaying;
    }

    /// <summary>Re-anchors after a user seek (drag preview commit) so the playhead continues from there.</summary>
    public void SetPosition(TimeSpan position, DateTime utc)
    {
        _anchorMs = Math.Max(0, (long)Math.Round(position.TotalMilliseconds));
        _anchorUtc = utc;
    }

    /// <summary>Clears the playhead (no session / unknown duration).</summary>
    public void Reset()
    {
        _anchorMs = 0;
        _anchorUtc = DateTime.UtcNow;
        _trackKey = string.Empty;
        _playing = false;
    }

    private static string TrackKey(MediaPlaybackSnapshot snapshot) =>
        $"{snapshot.Title}|{snapshot.Artist}|{snapshot.Album}|{snapshot.Duration.Ticks}";
}