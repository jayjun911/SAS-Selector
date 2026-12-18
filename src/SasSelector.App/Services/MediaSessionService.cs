using System.Threading;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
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
    private static readonly TimeSpan ActivityRefreshInterval = TimeSpan.FromMilliseconds(500);

    private readonly object _activityGate = new();
    private readonly System.Threading.Timer _activityTimer;
    private readonly IWindowsAudioController _audio;
    private volatile GlobalSystemMediaTransportControlsSessionManager? _manager;
    private int _managerRequestInFlight;
    private MediaSessionActivity _cachedActivity = MediaSessionActivity.Empty;
    private string? _artSignature;
    private byte[]? _artBytes;

    public MediaSessionService(IWindowsAudioController audio)
    {
        _audio = audio;

        // GSMTC is refreshed on a background timer and the UI only reads the cache: a slow media
        // session RPC can no longer stall the dispatcher thread (the 10 ms VU tick used to call
        // into WinRT synchronously on the UI thread six times per second).
        _activityTimer = new System.Threading.Timer(
            _ => RefreshActivity(),
            null,
            ActivityRefreshInterval,
            ActivityRefreshInterval);
    }

    /// <summary>
    /// Reads the last cached media session state. Never touches WinRT or COM, so it is cheap enough
    /// for the 60 ms UI tick.
    /// </summary>
    public MediaSessionActivity GetActivity()
    {
        lock (_activityGate)
        {
            return _cachedActivity;
        }
    }

    private void RefreshActivity()
    {
        var activity = ReadActivity();
        lock (_activityGate)
        {
            _cachedActivity = activity;
        }
    }

    private MediaSessionActivity ReadActivity()
    {
        var manager = _manager;
        if (manager is null)
        {
            _ = GetManagerAsync();   // background request; no-op once the manager is cached
            return MediaSessionActivity.Empty;
        }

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
                return WithLocalAudio(
                    new MediaSessionActivity(
                        HasSession: true,
                        IsPlaying: true,
                        CanSkipNext: controls.IsNextEnabled,
                        CanSkipPrevious: controls.IsPreviousEnabled,
                        CanSeek: controls.IsPlaybackPositionEnabled,
                        SourceAppId: session.SourceAppUserModelId),
                    session.SourceAppUserModelId);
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

    /// <summary>
    /// Attaches the player's local-output state (rendering to this PC's default endpoint right now?)
    /// to the cached activity. A shared-mode player in a track gap stays <c>Present</c> thanks to the
    /// audio service's grace window, which is what keeps the rack from flashing the exclusive badge.
    /// </summary>
    private MediaSessionActivity WithLocalAudio(MediaSessionActivity activity, string? sourceAppId)
    {
        if (!activity.IsPlaying)
            return activity;

        try
        {
            return activity with { LocalAudio = _audio.GetLocalAudioPresence(sourceAppId) };
        }
        catch
        {
            return activity;   // Unknown: keep the previous timing-only behaviour.
        }
    }

    /// <summary>Reads the current session on a worker thread (never on the UI dispatcher).</summary>
    public Task<MediaPlaybackSnapshot> GetCurrentAsync() => Task.Run(ReadCurrentAsync);

    private async Task<MediaPlaybackSnapshot> ReadCurrentAsync()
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

    public Task<bool> TryTogglePlayPauseAsync() => Task.Run(TryTogglePlayPauseCoreAsync);

    private async Task<bool> TryTogglePlayPauseCoreAsync()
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
    private Task<bool> TryRunAsync(
        Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> action) =>
        Task.Run(async () =>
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
        });

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetManagerAsync()
    {
        var manager = _manager;
        if (manager is not null)
            return manager;

        // Only one RequestAsync at a time.
        if (Interlocked.CompareExchange(ref _managerRequestInFlight, 1, 0) != 0)
            return _manager;

        try
        {
            // Task.Run keeps the WinRT request and its continuation on a thread-pool thread (no
            // SynchronizationContext), so it can never block or marshal back onto the UI thread.
            _manager = await Task.Run(async () =>
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).ConfigureAwait(false);
        }
        catch
        {
            _manager = null;
        }
        finally
        {
            Interlocked.Exchange(ref _managerRequestInFlight, 0);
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
