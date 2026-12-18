using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class SoundChainEngineTests
{
    private sealed class FakeAudioController : IWindowsAudioController
    {
        public string? DefaultMmPlayback { get; set; } = "orig-pb";
        public string? DefaultMmRecording { get; set; } = "orig-rec";
        public string? DefaultCommPlayback { get; set; } = "orig-comm-pb";
        public string? DefaultCommRecording { get; set; } = "orig-comm-rec";

        public List<(string DeviceId, bool Mm, bool Comm)> SetCalls { get; } = [];

        public event EventHandler<string>? DefaultPlaybackDeviceChanged;
        public event EventHandler? EndpointsChanged { add { } remove { } }

        public IReadOnlyList<AudioEndpointInfo> GetPlaybackEndpoints() => [];
        public IReadOnlyList<AudioEndpointInfo> GetRecordingEndpoints() => [];

        public string? GetDefaultDeviceId(bool isRender, AudioEndpointRole role) => (isRender, role) switch
        {
            (true, AudioEndpointRole.Communications) => DefaultCommPlayback,
            (false, AudioEndpointRole.Communications) => DefaultCommRecording,
            (true, _) => DefaultMmPlayback,
            (false, _) => DefaultMmRecording
        };

        public bool SetDefaultDevice(string deviceId, bool setMultimediaAndConsole, bool setCommunications)
        {
            SetCalls.Add((deviceId, setMultimediaAndConsole, setCommunications));
            if (setMultimediaAndConsole)
            {
                if (deviceId.Contains("rec")) DefaultMmRecording = deviceId;
                else DefaultMmPlayback = deviceId;
            }
            if (setCommunications)
            {
                if (deviceId.Contains("rec")) DefaultCommRecording = deviceId;
                else DefaultCommPlayback = deviceId;
            }
            DefaultPlaybackDeviceChanged?.Invoke(this, deviceId);
            return true;
        }

        public bool IsAudioPlaying(AutoPowerAudioScope scope, float peakThreshold, IReadOnlySet<string> mappedPlaybackDeviceIds) => false;
        public bool TryGetPlaybackPeakLevels(out float left, out float right) { left = 0f; right = 0f; return false; }
        public LocalAudioPresence GetLocalAudioPresence(string? appUserModelId) => LocalAudioPresence.Unknown;
    }

    private static PortAliases UsedAliases() => new()
    {
        Sources = ["PC DAC", "LP", "Streamer"],
        Amps = ["Amp 1", "Amp 2", "Amp 3"],
        Speakers = ["Spk A", "Spk B", "Spk C"]
    };

    [Fact]
    public async Task ApplyProfileAsync_SwitchesWindowsAudioAndSasChainSafelyWithoutCascadeLoop()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Sw = 1, Spk = 0 }); // Powered ON with Sub ON

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-engine-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = UsedAliases();
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var audio = new FakeAudioController();
            using var engine = new SoundChainEngine(cfg, sync, audio);

            var profile = new SoundChainProfile
            {
                Name = "LAiV",
                PlaybackDeviceId = "pb-laiv",
                PlaybackDeviceName = "Speakers (LAiV DAC)",
                RecordingDeviceId = "rec-samson",
                CommunicationPlaybackDeviceId = "pb-laiv",
                CommunicationRecordingDeviceId = "rec-samson",
                SasSourceIndex = 0,
                SasAmpIndex = 1,
                SasSpeakerIndex = 2, // SPK C! Requires Sub OFF BEFORE SPK C!
                SasSubwoofer = false
            };

            // Add a cascade rule on Source 0 that would otherwise loop if anti-loop guard failed
            cfg.Update(c =>
            {
                c.Profiles.Add(profile);
                c.EventTriggers.Add(new EventTriggerRule
                {
                    Name = "LoopGuard",
                    TriggerKind = EventTriggerKind.SasHardwareSwitched,
                    SasPortKind = PortKind.Source,
                    SasPortIndex = 0,
                    Actions = [new EventActionItem { Kind = EventActionKind.SasAmp, IntValue = 2 }]
                });
            });

            Assert.True(await engine.ApplyProfileAsync(profile));

            Assert.Equal("pb-laiv", audio.DefaultMmPlayback);
            Assert.Equal("rec-samson", audio.DefaultMmRecording);
            Assert.Equal("pb-laiv", audio.DefaultCommPlayback);
            Assert.Equal("rec-samson", audio.DefaultCommRecording);

            var state = await api.GetStateAsync();
            Assert.True(state.IsPoweredOn);
            Assert.Equal(0, state.SourceIndex);
            Assert.Equal(1, state.AmpIndex);
            Assert.Equal(2, state.SpeakerIndex); // Succeeded because Sub was turned OFF first!
            Assert.False(state.IsSubwooferOn);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task AppLaunchAndExit_ExecutesMultipleActionsAndRestoresPreviousState()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 2, Amp = 0, Spk = 0, Sw = 0 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-app-rule-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        var profile = new SoundChainProfile
        {
            Name = "HiFi",
            PlaybackDeviceId = "pb-hifi",
            SasSourceIndex = 0,
            SasAmpIndex = 1,
            SasSpeakerIndex = 1
        };

        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = UsedAliases();
            c.Profiles.Add(profile);
            c.EventTriggers.Add(new EventTriggerRule
            {
                Name = "Spotify",
                TriggerKind = EventTriggerKind.AppLaunched,
                AppExecutable = "Spotify.exe",
                RestoreOnAppExit = true,
                Actions =
                [
                    new EventActionItem { Kind = EventActionKind.ApplyProfile, ProfileId = profile.Id },
                    new EventActionItem { Kind = EventActionKind.SasSubwoofer, IntValue = 1 }
                ]
            });
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var audio = new FakeAudioController();
            using var engine = new SoundChainEngine(cfg, sync, audio);

            await engine.HandleAppActivatedOrLaunchedAsync(EventTriggerKind.AppLaunched, @"C:\Apps\Spotify\Spotify.exe");

            var during = await api.GetStateAsync();
            Assert.Equal("pb-hifi", audio.DefaultMmPlayback);
            Assert.Equal(0, during.SourceIndex);
            Assert.Equal(1, during.AmpIndex);
            Assert.Equal(1, during.SpeakerIndex);
            Assert.True(during.IsSubwooferOn);

            await engine.HandleAppDeactivatedOrExitedAsync(EventTriggerKind.AppLaunched, "Spotify.exe");

            var restored = await api.GetStateAsync();
            Assert.Equal("orig-pb", audio.DefaultMmPlayback);
            Assert.Equal(2, restored.SourceIndex);
            Assert.Equal(0, restored.AmpIndex);
            Assert.Equal(0, restored.SpeakerIndex);
            Assert.False(restored.IsSubwooferOn);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task ApplyProfileAsync_WhenSubwooferOn_AppliesAmp3WhileSkippingSpeakerC()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 0, Amp = 0, Spk = 0, Sw = 1 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-sub-lock-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = UsedAliases();
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var audio = new FakeAudioController();
            using var engine = new SoundChainEngine(cfg, sync, audio);

            var legacyProfile = new SoundChainProfile
            {
                Name = "LegacyEdge",
                SasSourceIndex = 2,  // Source 3 stays allowed
                SasAmpIndex = 2,     // AMP 3 must still be applied when Sub ON
                SasSpeakerIndex = 2, // SPK C must be skipped when Sub ON
                SasSubwoofer = null
            };

            Assert.True(await engine.ApplyProfileAsync(legacyProfile));

            Assert.Contains(("src", 2, 0, 0), server.RecordedCommands);
            Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "power");
            Assert.Contains(("amp", 2, 0, 0), server.RecordedCommands);
            Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "spk" && c.A == 2);
            Assert.True(SoundChainEngine.MatchesExecutable("\"C:\\Games\\Xbox\\Call of Duty\\cod.exe\"", "cod.exe"));
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task ApplyProfileAsync_SkipsPortsWithoutRealAlias()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 0, Amp = 0, Spk = 0, Sw = 0 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-unused-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = new PortAliases
            {
                Sources = ["PC DAC", "미사용", ""],
                Amps = ["Amp 1", "미사용", "disable"],
                Speakers = ["Spk A", "미사용", "(미사용)"]
            };
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            using var engine = new SoundChainEngine(cfg, sync, new FakeAudioController());

            var profile = new SoundChainProfile
            {
                Name = "UnusedPorts",
                SasSourceIndex = 1,
                SasAmpIndex = 2,
                SasSpeakerIndex = 2
            };

            Assert.True(await engine.ApplyProfileAsync(profile));

            Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "src");
            Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "amp");
            Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "spk");
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task ApplyProfileAsync_AppliesBlankAliasPorts_WithDefaultHardwareNames()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 0, Amp = 0, Spk = 0, Sw = 0 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-blank-alias-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            // Empty alias boxes: the user never named the ports, they must stay fully usable.
            c.PortAliases = new PortAliases();
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            using var engine = new SoundChainEngine(cfg, sync, new FakeAudioController());

            var profile = new SoundChainProfile
            {
                Name = "BlankAliases",
                SasSourceIndex = 2,
                SasAmpIndex = 2,
                SasSpeakerIndex = 2
            };

            Assert.True(await engine.ApplyProfileAsync(profile));

            Assert.Contains(("src", 2, 0, 0), server.RecordedCommands);
            Assert.Contains(("amp", 2, 0, 0), server.RecordedCommands);
            Assert.Contains(server.RecordedCommands, c => c.Command == "spk" && c.A == 2);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }
    [Fact]
    public async Task ActiveProfile_ClearsAfterTwoConsecutiveChainMismatches()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 0, Amp = 0, Spk = 0, Sw = 0 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-drift-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = UsedAliases();
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            using var engine = new SoundChainEngine(cfg, sync, new FakeAudioController());

            var profile = new SoundChainProfile
            {
                Name = "Chain",
                SasSourceIndex = 0,
                SasAmpIndex = 1,
                SasSpeakerIndex = 1
            };
            cfg.Update(c => c.Profiles.Add(profile));

            Guid? notified = Guid.NewGuid();
            engine.ActiveProfileChanged += (_, id) => notified = id;

            Assert.True(await engine.ApplyProfileAsync(profile));
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            // Matching snapshots keep the profile active.
            await sync.RefreshNowAsync();
            await sync.RefreshNowAsync();
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            // Front panel / trigger rule / another client moves the chain away from the profile.
            server.SetState(s => s with { Amp = 2 });

            // One mismatching snapshot is not enough (an in-flight snapshot must not clear by accident).
            await sync.RefreshNowAsync();
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            // Second consecutive mismatch: nothing is selected any more, so no lamp stays lit.
            await sync.RefreshNowAsync();
            Assert.Null(engine.ActiveProfileId);
            Assert.Null(notified);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task ActiveProfile_ClearsWhenTheWindowsDefaultDeviceMovesAway()
    {
        await using var server = new MockSasServer();
        server.SetState(s => s with { P = 1, Src = 0, Amp = 0, Spk = 0, Sw = 0 });

        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-drift-dev-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c =>
        {
            c.DeviceHost = server.BaseUri;
            c.PortAliases = UsedAliases();
        });

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var audio = new FakeAudioController();
            using var engine = new SoundChainEngine(cfg, sync, audio);

            var profile = new SoundChainProfile { Name = "Devices", PlaybackDeviceId = "pb-profile" };
            cfg.Update(c => c.Profiles.Add(profile));

            Assert.True(await engine.ApplyProfileAsync(profile));
            Assert.Equal("pb-profile", audio.DefaultMmPlayback);
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            await sync.RefreshNowAsync();
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            // The user (or another app) switches the Windows default playback device.
            audio.DefaultMmPlayback = "pb-other";

            await sync.RefreshNowAsync();
            Assert.Equal(profile.Id, engine.ActiveProfileId);

            await sync.RefreshNowAsync();
            Assert.Null(engine.ActiveProfileId);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }


}
