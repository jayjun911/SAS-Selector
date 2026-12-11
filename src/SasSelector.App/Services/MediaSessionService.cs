using SasSelector.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace SasSelector.App.Services;

public interface IMediaSessionService
{
    /// <summary>Reads the current GSMTC session (title/artist/album/art/position/play state).</summary>
    Task<MediaPlaybackSnapshot> GetCurrentAsync();

    /// <summary>Toggles play/pause on the current session. False when unsupported or no session.</summary>
    Task<bool> TryTogglePlayPauseAsync();

    /// <summary>
    /// Cheap, non-blocking read of the PC media session state (GSMTC). Used by Auto Power every tick:
    /// exclusive-mode players (Roon ...) show no endpoint peak but do report <c>Playing</c> here.
    /// </summary>
    MediaSessionActivity GetActivity();

    Task<bool> TryPlayAsync();

    Task<bool> TryPauseAsync();

    Task<bool> TrySkipNextAsync();

    Task<bool> TrySkipPreviousAsync();

    /// <summary>Seeks the current session (progress bar click/drag).</summary>
    Task<bool> TrySeekAsync(TimeSpan position);
}

/// <summary>
/// PC media session bridge (Windows Global System Media Transport Controls). Works for Spotify, Tidal,
/// Apple Music, browsers (YouTube in Chrome/Edge) ... whichever app publishes SMTC data, which is what
/// the rack album view displays. Every call is best effort - a media query never breaks the rack.
/// </summary>
public sealed class MediaSessionService : IMediaSessionService
{
    private const ulong MaxThumbnailBytes = 4_000_000;
    private const uint ReadChunk = 65_536;

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private bool _managerRequestInFlight;
    private string? _artSignature;
    private byte[]? _artBytes;

    /// <summary>
    /// Reads the media session state synchronously from the cached manager (no async metadata call), so it
    /// is cheap enough for the 500 ms Auto Power tick. The manager is requested once in the background.
    /// </summary>
    public MediaSessionActivity GetActivity()
    {
        _ = GetManagerAsync();   // fire-and-forget; no-op once the manager is cached

        var manager = _manager;
        if (manager is null)
            return MediaSessionActivity.Empty;

        try
        {
            const GlobalSystemMediaTransportControlsSessionPlaybackStatus playing =
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            // Any session that is actually playing wins (Roon keeps playing while Spotify is paused ...).
            foreach (var session in manager.GetSessions())
            {
                var info = session.GetPlaybackInfo();
                if (info.PlaybackStatus != playing)
                    continue;

                var controls = info.Controls;
                return new MediaSessionActivity(
                    HasSession: true,
                    IsPlaying: true,
                    CanSkipNext: controls.IsNextEnabled,
                    CanSkipPrevious: controls.IsPreviousEnabled,
                    CanSeek: controls.IsPlaybackPositionEnabled,
                    SourceAppId: session.SourceAppUserModelId);
            }

            // Nothing playing: still report the current session (paused) for the status text.
            var current = manager.GetCurrentSession();
            if (current is null)
                return MediaSessionActivity.Empty;

            var pausedInfo = current.GetPlaybackInfo();
            return new MediaSessionActivity(
                HasSession: true,
                IsPlaying: false,
                CanSkipNext: pausedInfo.Controls.IsNextEnabled,
                CanSkipPrevious: pausedInfo.Controls.IsPreviousEnabled,
                CanSeek: pausedInfo.Controls.IsPlaybackPositionEnabled,
                SourceAppId: current.SourceAppUserModelId);
        }
        catch
        {
            return MediaSessionActivity.Empty;
        }
    }

    public async Task<MediaPlaybackSnapshot> GetCurrentAsync()
    {
        try
        {
            var manager = await GetManagerAsync();
            if (manager is null)
                return MediaPlaybackSnapshot.Empty;

            var session = ResolveSession(manager);
            if (session is null)
                return MediaPlaybackSnapshot.Empty;

            var properties = await session.TryGetMediaPropertiesAsync();
            var timeline = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();

            var duration = timeline.EndTime - timeline.StartTime;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;

            var position = timeline.Position < TimeSpan.Zero ? TimeSpan.Zero : timeline.Position;
            var signature = $"{properties.Title}|{properties.Artist}|{properties.AlbumTitle}";
            var art = await ReadThumbnailAsync(properties.Thumbnail, signature);

            return new MediaPlaybackSnapshot(
                HasSession: true,
                Title: properties.Title ?? string.Empty,
                Artist: properties.Artist ?? string.Empty,
                Album: properties.AlbumTitle ?? string.Empty,
                IsPlaying: playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                CanTogglePlayPause: playback.Controls.IsPlayPauseToggleEnabled,
                Position: position,
                Duration: duration,
                SourceAppId: session.SourceAppUserModelId ?? string.Empty,
                AlbumArt: art,
                CanPlay: playback.Controls.IsPlayEnabled,
                CanPause: playback.Controls.IsPauseEnabled,
                CanSkipNext: playback.Controls.IsNextEnabled,
                CanSkipPrevious: playback.Controls.IsPreviousEnabled,
                CanSeek: playback.Controls.IsPlaybackPositionEnabled);
        }
        catch
        {
            return MediaPlaybackSnapshot.Empty;
        }
    }

    public async Task<bool> TryTogglePlayPauseAsync()
    {
        try
        {
            var manager = await GetManagerAsync();
            if (manager is null)
                return false;

            var session = ResolveSession(manager);
            return session is not null && await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> TryPlayAsync() => TryRunAsync(session => session.TryPlayAsync());

    public Task<bool> TryPauseAsync() => TryRunAsync(session => session.TryPauseAsync());

    public Task<bool> TrySkipNextAsync() => TryRunAsync(session => session.TrySkipNextAsync());

    public Task<bool> TrySkipPreviousAsync() => TryRunAsync(session => session.TrySkipPreviousAsync());

    public Task<bool> TrySeekAsync(TimeSpan position) =>
        TryRunAsync(session => session.TryChangePlaybackPositionAsync(position.Ticks));

    /// <summary>Runs a transport command on the current session (best effort, never throws).</summary>
    private async Task<bool> TryRunAsync(
        Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> action)
    {
        try
        {
            var manager = await GetManagerAsync();
            if (manager is null)
                return false;

            var session = ResolveSession(manager);
            return session is not null && await action(session);
        }
        catch
        {
            return false;
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync()
    {
        if (_manager is not null)
            return _manager;

        // Only one RequestAsync at a time (GetActivity() calls this fire-and-forget every 500 ms).
        if (_managerRequestInFlight)
            return null;

        _managerRequestInFlight = true;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch
        {
            _manager = null;
        }
        finally
        {
            _managerRequestInFlight = false;
        }

        return _manager;
    }

    /// <summary>
    /// Prefers the session Windows marks as current when it is playing, otherwise any playing session,
    /// otherwise the current one (so a paused player still shows its artwork).
    /// </summary>
    private static GlobalSystemMediaTransportControlsSession? ResolveSession(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        const GlobalSystemMediaTransportControlsSessionPlaybackStatus playing =
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        var current = manager.GetCurrentSession();
        if (current is not null && current.GetPlaybackInfo().PlaybackStatus == playing)
            return current;

        foreach (var session in manager.GetSessions())
        {
            if (session.GetPlaybackInfo().PlaybackStatus == playing)
                return session;
        }

        return current ?? manager.GetSessions().FirstOrDefault();
    }

    /// <summary>
    /// Reads the album art stream into a byte array. Cached per title/artist/album so the 1 s poll does
    /// not stream and decode the same artwork over and over.
    /// </summary>
    private async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? reference, string signature)
    {
        if (reference is null)
        {
            _artSignature = null;
            _artBytes = null;
            return null;
        }

        if (string.Equals(_artSignature, signature, StringComparison.Ordinal))
            return _artBytes;

        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0)
                return null;

            uint size = (uint)Math.Min(stream.Size, MaxThumbnailBytes);
            var buffer = new byte[size];
            uint offset = 0;

            using var reader = new DataReader(stream.GetInputStreamAt(0));
            while (offset < size)
            {
                uint loaded = await reader.LoadAsync(Math.Min(ReadChunk, size - offset));
                if (loaded == 0)
                    break;

                var chunk = new byte[loaded];
                reader.ReadBytes(chunk);
                chunk.CopyTo(buffer, (int)offset);
                offset += loaded;
            }

            var bytes = offset == 0 ? null : offset == size ? buffer : buffer[..(int)offset];
            _artSignature = signature;
            _artBytes = bytes;
            return bytes;
        }
        catch
        {
            return null;
        }
    }
}
