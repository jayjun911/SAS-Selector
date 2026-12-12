using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using Android.Provider;
using Android.Service.Notification;
using SasSelector.Core.Models;

namespace SasSelector.Mobile;

/// <summary>
/// Notification listener that only exists so the app may call
/// <c>MediaSessionManager.getActiveSessions()</c> (Android requires notification access for that).
/// Nothing is posted, hidden or stored - no notification content is ever read.
/// </summary>
[Service(
    Exported = true,
    Permission = "android.permission.BIND_NOTIFICATION_LISTENER_SERVICE",
    Label = "S.A.S 미디어 세션")]
[IntentFilter(new[] { "android.service.notification.NotificationListenerService" })]
public sealed class SasNotificationListener : NotificationListenerService
{
    public static SasNotificationListener? Instance { get; private set; }

    public override void OnListenerConnected()
    {
        base.OnListenerConnected();
        Instance = this;
    }

    public override void OnListenerDisconnected()
    {
        base.OnListenerDisconnected();
        Instance = null;

        // Spotify re-binds its session constantly; without a rebind the controller list can go stale.
        if (Build.VERSION.SdkInt >= BuildVersionCodes.N)
        {
            try
            {
                RequestRebind(MediaSessionBridge.ListenerComponent);
            }
            catch
            {
            }
        }
    }
}

internal enum MediaCommand
{
    Play,
    Pause,
    Next,
    Previous,
    Seek
}

/// <summary>
/// Reads and drives the phone's active media session (Spotify, Apple Music, YouTube Music, TIDAL ...).
/// Only stable public APIs are used; the shuffle/repeat/like helpers Spotify keeps private are not
/// touched, so the phone bar hides those controls instead.
/// </summary>
internal static class MediaSessionBridge
{
    private const string KeyTitle = "android.media.metadata.TITLE";
    private const string KeyArtist = "android.media.metadata.ARTIST";
    private const string KeyAlbum = "android.media.metadata.ALBUM";
    private const string KeyDuration = "android.media.metadata.DURATION";
    private const string KeyAlbumArt = "android.media.metadata.ALBUM_ART";

    private static readonly string[] PreferredPackages =
    [
        "com.spotify.music",
        "com.apple.android.music",
        "com.google.android.apps.youtube.music",
        "com.aspiro.tidal",
        "com.qobuz.music",
        "com.amazon.mp3",
        "deezer.android.app",
        "com.sec.android.app.music"
    ];

    private static readonly Dictionary<string, string> LabelCache = new(StringComparer.Ordinal);
    private static string? _artKey;
    private static ArtBundle _artBundle = new(null, null, 0);

    public static ComponentName ListenerComponent =>
        new(Android.App.Application.Context, Java.Lang.Class.FromType(typeof(SasNotificationListener)));

    public static bool HasAccess
    {
        get
        {
            try
            {
                var context = Android.App.Application.Context;

                // isNotificationListenerAccessGranted() landed in API 27 (8.1); older devices fall
                // back to the secure-settings list below.
                if (OperatingSystem.IsAndroidVersionAtLeast(27))
                {
                    var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
                    return manager?.IsNotificationListenerAccessGranted(ListenerComponent) == true;
                }

                string? flat = Settings.Secure.GetString(
                    context.ContentResolver, "enabled_notification_listeners");
                return flat is not null &&
                       flat.Contains(context.PackageName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Opens the system "notification access" screen for this app (falls back to the list).</summary>
    public static void OpenAccessSettings()
    {
        var context = Android.App.Application.Context;
        try
        {
            var intent = new Intent(Settings.ActionNotificationListenerSettings);

            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch
        {
            var fallback = new Intent(Settings.ActionNotificationListenerSettings);
            fallback.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(fallback);
        }
    }

    private static MediaController? FindController()
    {
        try
        {
            var context = Android.App.Application.Context;
            var manager = (MediaSessionManager?)context.GetSystemService(Context.MediaSessionService);
            var sessions = manager?.GetActiveSessions(ListenerComponent);
            if (sessions is null || sessions.Count == 0)
                return null;

            MediaController? best = null;
            int bestScore = int.MinValue;
            long bestUpdate = long.MinValue;
            bool preferredExists = false;

            foreach (var session in sessions)
            {
                if (Array.IndexOf(PreferredPackages, session.PackageName) >= 0)
                {
                    preferredExists = true;
                    break;
                }
            }

            foreach (var session in sessions)
            {
                var state = session.PlaybackState;
                var metadata = session.Metadata;

                bool playing = state?.State == PlaybackStateCode.Playing;
                bool hasTitle = !string.IsNullOrWhiteSpace(metadata?.GetString(KeyTitle));

                // Ignore random browser/assistant sessions when a known player is present.
                if (preferredExists && Array.IndexOf(PreferredPackages, session.PackageName) < 0)
                {
                    Release(session);
                    continue;
                }

                // Playing first, then a real title, then the app we expect - newest wins on ties.
                int score = (playing ? 4 : 0) + (hasTitle ? 3 : 0) + PackageWeight(session.PackageName);
                long updated = state?.LastPositionUpdateTime ?? 0;

                if (score > bestScore || (score == bestScore && updated > bestUpdate))
                {
                    bestScore = score;
                    bestUpdate = updated;
                    best = session;
                }
                else
                {
                    Release(session);
                }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    private static int PackageWeight(string? package)
    {
        if (string.IsNullOrEmpty(package))
            return 0;

        int index = Array.IndexOf(PreferredPackages, package);
        return index < 0 ? 1 : 10 - index;
    }

    private static void Release(MediaController? controller)
    {
        try
        {
            controller?.Dispose();
        }
        catch
        {
        }
    }

    /// <summary>Snapshot of the winning session (empty when nothing is playing or access is missing).</summary>
    public static PhoneMediaSnapshot Read()
    {
        if (!HasAccess)
            return PhoneMediaSnapshot.Empty;

        var controller = FindController();
        if (controller is null)
            return PhoneMediaSnapshot.Empty;

        try
        {
            var metadata = controller.Metadata;
            var state = controller.PlaybackState;

            string title = metadata?.GetString(KeyTitle) ?? string.Empty;
            string artist = metadata?.GetString(KeyArtist) ?? string.Empty;
            string album = metadata?.GetString(KeyAlbum) ?? string.Empty;
            long duration = metadata?.GetLong(KeyDuration) ?? 0;

            long position = state?.Position ?? 0;
            long now = SystemClock.ElapsedRealtime();
            long lastUpdate = state?.LastPositionUpdateTime ?? 0;
            if (state?.State == PlaybackStateCode.Playing && state.PlaybackSpeed > 0 &&
                lastUpdate > 0 && now >= lastUpdate && now - lastUpdate < 60_000)
            {
                // Extrapolate only from a sane anchor: LastPositionUpdateTime is SystemClock
                // elapsedRealtime (ms since boot). Some players report 0/stale values - then the raw
                // position is safer than a runaway interpolation (the bar used to sit at 100%).
                position += (long)((now - lastUpdate) * state.PlaybackSpeed);
            }

            position = duration > 0
                ? Math.Clamp(position, 0, duration)
                : Math.Max(0, position);

            bool playing = state?.State == PlaybackStateCode.Playing;
            var bundle = ArtFor(controller, $"{controller.PackageName}|{title}|{album}");

            return new PhoneMediaSnapshot(
                HasSession: true,
                SourceApp: LabelFor(controller.PackageName),
                PackageName: controller.PackageName ?? string.Empty,
                Title: title,
                Artist: artist,
                Album: album,
                ArtBytes: bundle.Art,
                PositionMs: position,
                DurationMs: duration,
                IsPlaying: playing,
                CanPlay: !playing,
                CanPause: playing,
                CanNext: true,
                CanPrevious: true,
                CanSeek: duration > 0,
                TintColor: bundle.Tint,
                BackdropBytes: bundle.Backdrop);
        }
        catch
        {
            return PhoneMediaSnapshot.Empty;
        }
        finally
        {
            Release(controller);
        }
    }

    public static bool Send(MediaCommand command, long argumentMs = 0)
    {
        if (!HasAccess)
            return false;

        var controller = FindController();
        var controls = controller?.GetTransportControls();
        if (controls is null)
        {
            Release(controller);
            return false;
        }

        try
        {
            switch (command)
            {
                case MediaCommand.Play:
                    controls.Play();
                    break;
                case MediaCommand.Pause:
                    controls.Pause();
                    break;
                case MediaCommand.Next:
                    controls.SkipToNext();
                    break;
                case MediaCommand.Previous:
                    controls.SkipToPrevious();
                    break;
                case MediaCommand.Seek:
                    controls.SeekTo(Math.Max(0, argumentMs));
                    break;
            }

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(controller);
        }
    }

    private static string LabelFor(string? package)
    {
        if (string.IsNullOrWhiteSpace(package))
            return string.Empty;

        lock (LabelCache)
        {
            if (LabelCache.TryGetValue(package, out string? cached))
                return cached;
        }

        string label = package;
        try
        {
            var manager = Android.App.Application.Context.PackageManager;
            var info = manager?.GetApplicationInfo(package, 0);
            var charSequence = info is null ? null : manager?.GetApplicationLabel(info);
            if (!string.IsNullOrWhiteSpace(charSequence?.ToString()))
                label = charSequence!.ToString()!;
        }
        catch
        {
        }

        lock (LabelCache)
        {
            LabelCache[package] = label;
        }

        return label;
    }

    /// <summary>Album art (scaled to 256 px), its dominant tint and a blurred backdrop for the panel,
    /// all cached per track so a 1 s poll stays cheap.</summary>
    private static ArtBundle ArtFor(MediaController controller, string key)
    {
        if (string.Equals(key, _artKey, StringComparison.Ordinal))
            return _artBundle;

        _artKey = key;
        _artBundle = new ArtBundle(null, null, 0);

        try
        {
            using var art = controller.Metadata?.GetBitmap(KeyAlbumArt);
            if (art is null)
                return _artBundle;

            int tint = 0;
            byte[]? backdrop = null;
            try
            {
                using var small = Bitmap.CreateScaledBitmap(art, 32, 32, true);
                var pixels = new int[32 * 32];
                small.GetPixels(pixels, 0, 32, 0, 0, 32, 32);
                tint = MediaPalette.TintFromPixels(pixels);
                backdrop = BlurToPng(small, 192);
            }
            catch
            {
                // Tint/backdrop are cosmetic - never let them break the track info.
            }

            using var scaled = Bitmap.CreateScaledBitmap(art, 256, 256, true);
            using var stream = new MemoryStream();
            scaled.Compress(Bitmap.CompressFormat.Png!, 100, stream);
            _artBundle = new ArtBundle(stream.ToArray(), backdrop, tint);
        }
        catch
        {
            _artBundle = new ArtBundle(null, null, 0);
        }

        return _artBundle;
    }

    /// <summary>
    /// Cheap "frosted glass": shrink to 24 px, box-blur three times, scale back up. Mirrors the desktop
    /// ALBUM view's Gaussian blur without needing a GPU effect on Android.
    /// </summary>
    private static byte[]? BlurToPng(Bitmap source, int outputSize)
    {
        const int Small = 24;

        using var small = Bitmap.CreateScaledBitmap(source, Small, Small, true);
        var pixels = new int[Small * Small];
        small.GetPixels(pixels, 0, Small, 0, 0, Small, Small);

        for (int pass = 0; pass < 3; pass++)
            pixels = BoxBlur(pixels, Small, Small, 1);

        // CreateBitmap(int[] colors, ...) avoids SetPixels (its binding is fragile on some API levels).
        using var blurred = Bitmap.CreateBitmap(pixels, Small, Small, Bitmap.Config.Argb8888!);
        if (blurred is null)
            return null;

        using var up = Bitmap.CreateScaledBitmap(blurred, outputSize, outputSize, true);
        using var stream = new MemoryStream();
        up.Compress(Bitmap.CompressFormat.Png!, 100, stream);
        return stream.ToArray();
    }

    private static int[] BoxBlur(int[] source, int width, int height, int radius)
    {
        var horizontal = new int[source.Length];
        var result = new int[source.Length];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int r = 0, g = 0, b = 0, n = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int p = source[y * width + Math.Clamp(x + k, 0, width - 1)];
                    r += (p >> 16) & 0xFF;
                    g += (p >> 8) & 0xFF;
                    b += p & 0xFF;
                    n++;
                }

                horizontal[y * width + x] = unchecked((int)0xFF000000) | ((r / n) << 16) | ((g / n) << 8) | (b / n);
            }
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int r = 0, g = 0, b = 0, n = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int p = horizontal[Math.Clamp(y + k, 0, height - 1) * width + x];
                    r += (p >> 16) & 0xFF;
                    g += (p >> 8) & 0xFF;
                    b += p & 0xFF;
                    n++;
                }

                result[y * width + x] = unchecked((int)0xFF000000) | ((r / n) << 16) | ((g / n) << 8) | (b / n);
            }
        }

        return result;
    }

    private sealed record ArtBundle(byte[]? Art, byte[]? Backdrop, int Tint);
}
