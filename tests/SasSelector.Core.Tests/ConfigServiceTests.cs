using System.Threading;
using System.Threading.Tasks;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class ConfigServiceTests
{
    [Fact]
    public void SaveAndLoad_RoundTripsAliasesShortcutsProfilesAndEventTriggers()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sas-cfg-{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "config.json");

        try
        {
            var profileId = Guid.NewGuid();
            var svc = new ConfigService(path);
            Assert.False(svc.Current.IsDeviceConfigured);
            Assert.Equal(string.Empty, svc.Current.BuildBaseUri());

            svc.Update(c =>
            {
                c.HasCompletedInitialSetup = true;
                c.DeviceHost = "192.0.2.50";
                c.DeviceMac = "AA:BB:CC:DD:EE:FF";
                c.Theme = AppTheme.TubeAmber;
                c.AlwaysOnTop = true;
                c.PortAliases.Sources[0] = "LAiV DAC";
                c.PortAliases.Amps[1] = "HA 300 MK3";
                c.PortAliases.Speakers[0] = "B&W 805 D4";
                c.Notifications.Style = NotificationStyle.CustomTopLeft;
                c.Notifications.ShowDisplayInStatus = false;
                c.Notifications.ShowPlaybackInStatus = true;
                c.Notifications.ShowProfileInStatus = true;
                c.AutoPower.ExcludedSasSources = [false, true, false];

                c.Profiles.Add(new SoundChainProfile
                {
                    Id = profileId,
                    Name = "LAiV",
                    PlaybackDeviceId = "dev-laiv",
                    PlaybackDeviceName = "Speakers (LAiV Audio USB Digital Converter)",
                    SasSourceIndex = 0,
                    SasAmpIndex = 1,
                    SasSpeakerIndex = 0
                });

                c.Shortcuts.Add(new ShortcutBinding
                {
                    Action = ShortcutAction.ApplyProfile,
                    ProfileId = profileId,
                    Modifiers = KeyModifiers.Control | KeyModifiers.Win,
                    VirtualKey = 0x7A, // F11
                    Enabled = true
                });

                c.EventTriggers.Add(new EventTriggerRule
                {
                    Name = "Spotify",
                    TriggerKind = EventTriggerKind.AppLaunched,
                    AppExecutable = "Spotify.exe",
                    Actions = [new EventActionItem { Kind = EventActionKind.ApplyProfile, ProfileId = profileId }]
                });
            });

            var reloaded = new ConfigService(path).Current;
            Assert.Equal("192.0.2.50", reloaded.DeviceHost);
            Assert.Equal(AppTheme.TubeAmber, reloaded.Theme);
            Assert.True(reloaded.AlwaysOnTop);
            Assert.Equal("LAiV DAC", reloaded.PortAliases.Sources[0]);
            Assert.Equal("HA 300 MK3", reloaded.PortAliases.Amps[1]);
            Assert.Equal("B&W 805 D4", reloaded.PortAliases.Speakers[0]);

            var bound = Assert.Single(reloaded.Shortcuts);
            Assert.Equal(ShortcutAction.ApplyProfile, bound.Action);
            Assert.Equal(profileId, bound.ProfileId);
            Assert.Equal("Ctrl + Win + F11", bound.FormatKeyCombo());

            var rule = Assert.Single(reloaded.EventTriggers);
            Assert.Equal("Spotify.exe", rule.AppExecutable);
            Assert.Single(rule.Actions);
            Assert.Contains(1, reloaded.GetExcludedSasSourceIndices());
            Assert.DoesNotContain(0, reloaded.GetExcludedSasSourceIndices());
            Assert.False(reloaded.Notifications.ShowDisplayInStatus);
            Assert.True(reloaded.Notifications.ShowPlaybackInStatus);
            Assert.True(reloaded.Notifications.ShowProfileInStatus);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentUpdates_DoNotOverwriteEachOtherWithAStaleSnapshot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sas-cfg-{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "config.json");

        try
        {
            var svc = new ConfigService(path);

            // Update A mutates while holding the lock, then needs a moment before it is saved.
            // Update B starts while A is still inside its mutation: with the old implementation it
            // cloned the pre-A config (unlocked) and its save could win with AlbumView=false.
            var first = Task.Run(() => svc.Update(c =>
            {
                c.AlbumView = true;
                Thread.Sleep(100);
            }));

            await Task.Delay(30);

            var second = Task.Run(() => svc.Update(c =>
            {
                c.RequestTimeoutMs = 4321;
                Thread.Sleep(50);
            }));

            await Task.WhenAll(first, second);

            var final = svc.Current;
            Assert.True(final.AlbumView);
            Assert.Equal(4321, final.RequestTimeoutMs);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LegacyAutoPowerEnabled_MigratesToSplitFlagsAndSavesSplitFlags()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"sas-cfg-{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "config.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            var legacyJson =
                "{"
                + "\"configVersion\": 2,"
                + "\"hasCompletedInitialSetup\": true,"
                + "\"deviceHost\": \"192.0.2.50\","
                + "\"autoPower\": {"
                + "\"enabled\": true,"
                + "\"silenceTimeoutSeconds\": 3600,"
                + "\"playbackDebounceSeconds\": 3,"
                + "\"peakThreshold\": 0.0005,"
                + "\"manualOffCooldownSeconds\": 30,"
                + "\"audioScope\": \"MappedPcDevicesOnly\","
                + "\"keepAliveOnMediaSession\": true,"
                + "\"excludedSasSources\": [false, true, true]"
                + "}}";
            File.WriteAllText(path, legacyJson);

            var svc = new ConfigService(path);
            var cfg = svc.Current;

            // Pre-split single toggle controlled both halves -> both enabled, other values kept.
            Assert.True(cfg.AutoPower.AutoOnEnabled);
            Assert.True(cfg.AutoPower.AutoOffEnabled);
            Assert.True(cfg.AutoPower.IsEnabled);
            Assert.Equal(3600, cfg.AutoPower.SilenceTimeoutSeconds);
            Assert.Equal(3, cfg.AutoPower.PlaybackDebounceSeconds);

            // Re-saving writes the split flags and drops the legacy "enabled" key.
            svc.Update(c => c.AutoPower.AutoOnEnabled = false);
            var json = File.ReadAllText(path);
            using (var doc = System.Text.Json.JsonDocument.Parse(json))
            {
                var autoPower = doc.RootElement.GetProperty("autoPower");
                Assert.False(autoPower.TryGetProperty("enabled", out _));
                Assert.False(autoPower.GetProperty("autoOnEnabled").GetBoolean());
                Assert.True(autoPower.GetProperty("autoOffEnabled").GetBoolean());
                Assert.Equal(3600, autoPower.GetProperty("silenceTimeoutSeconds").GetInt32());
                Assert.Equal(3, autoPower.GetProperty("playbackDebounceSeconds").GetInt32());
            }

            var reloaded = new ConfigService(path).Current;
            Assert.False(reloaded.AutoPower.AutoOnEnabled);
            Assert.True(reloaded.AutoPower.AutoOffEnabled);
            Assert.Equal(3600, reloaded.AutoPower.SilenceTimeoutSeconds);
            Assert.Equal(3, reloaded.AutoPower.PlaybackDebounceSeconds);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
