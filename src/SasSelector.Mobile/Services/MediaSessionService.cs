using SasSelector.Core.Models;

namespace SasSelector.Mobile.Services;

/// <summary>
/// Phone media control (Android <c>MediaSession</c>). No account, API key or developer registration is
/// needed - the user only grants "notification access" once so the app may enumerate media sessions.
/// iOS reports <see cref="IsSupported"/> = false for now.
/// </summary>
public interface IMediaSessionService
{
    bool IsSupported { get; }
    bool HasAccess { get; }

    Task OpenAccessSettingsAsync();
    Task<PhoneMediaSnapshot> ReadAsync();
    Task PlayAsync();
    Task PauseAsync();
    Task NextAsync();
    Task PreviousAsync();
    Task SeekAsync(long positionMs);
}

public sealed class MediaSessionService : IMediaSessionService
{
#if ANDROID
    public bool IsSupported => true;

    public bool HasAccess => MediaSessionBridge.HasAccess;

    public Task OpenAccessSettingsAsync()
    {
        MediaSessionBridge.OpenAccessSettings();
        return Task.CompletedTask;
    }

    // Session enumeration + bitmap decoding must never run on the UI thread.
    public Task<PhoneMediaSnapshot> ReadAsync() => Task.Run(MediaSessionBridge.Read);

    public Task PlayAsync() => Task.Run(() => MediaSessionBridge.Send(MediaCommand.Play));

    public Task PauseAsync() => Task.Run(() => MediaSessionBridge.Send(MediaCommand.Pause));

    public Task NextAsync() => Task.Run(() => MediaSessionBridge.Send(MediaCommand.Next));

    public Task PreviousAsync() => Task.Run(() => MediaSessionBridge.Send(MediaCommand.Previous));

    public Task SeekAsync(long positionMs) =>
        Task.Run(() => MediaSessionBridge.Send(MediaCommand.Seek, positionMs));
#else
    public bool IsSupported => false;

    public bool HasAccess => false;

    public Task OpenAccessSettingsAsync() => Task.CompletedTask;

    public Task<PhoneMediaSnapshot> ReadAsync() => Task.FromResult(PhoneMediaSnapshot.Empty);

    public Task PlayAsync() => Task.CompletedTask;

    public Task PauseAsync() => Task.CompletedTask;

    public Task NextAsync() => Task.CompletedTask;

    public Task PreviousAsync() => Task.CompletedTask;

    public Task SeekAsync(long positionMs) => Task.CompletedTask;
#endif
}
