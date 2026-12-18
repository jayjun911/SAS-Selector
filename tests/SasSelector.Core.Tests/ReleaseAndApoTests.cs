using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class ReleaseAndApoTests
{
    private sealed class StubAudioController : IWindowsAudioController
    {
        public event EventHandler<string>? DefaultPlaybackDeviceChanged { add { } remove { } }
        public event EventHandler? EndpointsChanged { add { } remove { } }

        public IReadOnlyList<AudioEndpointInfo> GetPlaybackEndpoints() => [];
        public IReadOnlyList<AudioEndpointInfo> GetRecordingEndpoints() => [];
        public string? GetDefaultDeviceId(bool isRender, AudioEndpointRole role) => null;
        public bool SetDefaultDevice(string deviceId, bool setMultimediaAndConsole, bool setCommunications) => true;
        public bool IsAudioPlaying(AutoPowerAudioScope scope, float peakThreshold, IReadOnlySet<string> mappedPlaybackDeviceIds) => false;
        public bool TryGetPlaybackPeakLevels(out float left, out float right) { left = 0f; right = 0f; return false; }
        public LocalAudioPresence GetLocalAudioPresence(string? appUserModelId) => LocalAudioPresence.Unknown;
    }

    private sealed class FakeApoController : IEqualizerApoController
    {
        public string CurrentText { get; set; } = "Preamp: -4 dB\r\nInclude: baseline.txt\r\n";
        public bool NextApplyShouldFail { get; set; }
        public string? NextApplyWarning { get; set; }
        public List<(EqualizerApoMode Mode, string? IncludePath, string? ConfigPath)> ApplyCalls { get; } = [];
        public List<(string? PreviousText, string? ConfigPath)> RestoreCalls { get; } = [];

        public string? ResolveTargetConfigPath(string? configuredPath) => configuredPath;
        public string? ReadCurrentConfigText(string? configuredPath) => CurrentText;

        public EqualizerApoResult ApplyProfileSetting(EqualizerApoMode mode, string? includeFilePath, string? configuredTargetPath)
        {
            ApplyCalls.Add((mode, includeFilePath, configuredTargetPath));
            if (NextApplyShouldFail)
                return new EqualizerApoResult(false, "Equalizer APO write denied");

            CurrentText = mode == EqualizerApoMode.Bypass
                ? "Bypass"
                : $"Include: {includeFilePath}";
            return new EqualizerApoResult(true, WarningMessage: NextApplyWarning);
        }

        public EqualizerApoResult RestoreConfigText(string? previousContent, string? configuredTargetPath)
        {
            RestoreCalls.Add((previousContent, configuredTargetPath));
            if (previousContent is not null)
                CurrentText = previousContent;
            return new EqualizerApoResult(true);
        }

        public EqualizerApoResult RestoreOriginalBackup(string? configuredTargetPath) => new(true);
    }

    [Theory]
    [InlineData("v1.0.1", "1.0.0", true, "1.0.1")]
    [InlineData("V1.2.3-beta.1", "1.2.0", true, "1.2.3")]
    [InlineData("1.0.0", "1.0.0", false, "1.0.0")]
    [InlineData("v0.9.9", "1.0.0", false, "0.9.9")]
    [InlineData("v2.0", "1.9.5", true, "2.0.0")]
    public void ReleaseVersionHelper_ParsesAndComparesSemVerTags(
        string tag,
        string currentStr,
        bool expectedNewer,
        string expectedParsedStr)
    {
        var current = Version.Parse(currentStr);
        bool isNewer = ReleaseVersionHelper.IsNewerVersion(current, tag, out var parsed);

        Assert.Equal(expectedNewer, isNewer);
        Assert.NotNull(parsed);
        Assert.Equal(expectedParsedStr, parsed!.ToString(3));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("release-latest")]
    [InlineData("v-invalid")]
    public void ReleaseVersionHelper_RejectsInvalidTags(string? badTag)
    {
        Assert.False(ReleaseVersionHelper.TryParseTagVersion(badTag, out var parsed));
        Assert.Null(parsed);
    }

    [Fact]
    public void ProfileAndAppConfig_PreserveEqualizerApoAndUpdateFieldsAcrossCloneAndNormalize()
    {
        var cfg = new AppConfig
        {
            CheckUpdatesOnStartup = false,
            EqualizerApoConfigPath = @"  C:\Program Files\EqualizerAPO\config\config.txt  "
        };
        cfg.Normalize();

        Assert.Equal(@"C:\Program Files\EqualizerAPO\config\config.txt", cfg.EqualizerApoConfigPath);
        Assert.False(cfg.CheckUpdatesOnStartup);

        var clonedCfg = cfg.Clone();
        Assert.Equal(cfg.EqualizerApoConfigPath, clonedCfg.EqualizerApoConfigPath);
        Assert.False(clonedCfg.CheckUpdatesOnStartup);

        var profile = new SoundChainProfile
        {
            Name = "HD800S PEQ",
            EqualizerApoMode = EqualizerApoMode.IncludeFile,
            EqualizerApoIncludePath = @"C:\EQ\HD800S.txt"
        };

        var clonedProfile = profile.Clone();
        Assert.Equal(EqualizerApoMode.IncludeFile, clonedProfile.EqualizerApoMode);
        Assert.Equal(@"C:\EQ\HD800S.txt", clonedProfile.EqualizerApoIncludePath);
        Assert.Equal("APO: HD800S.txt", clonedProfile.FormatApoSummary());

        var bypass = new SoundChainProfile { EqualizerApoMode = EqualizerApoMode.Bypass };
        Assert.Equal("APO Bypass (끄기)", bypass.FormatApoSummary());
    }

    [Fact]
    public async Task SoundChainEngine_AppliesIncludeModeAndRestoresPreviousApoTextOnAppExit()
    {
        await using var server = new MockSasServer();
        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-apo-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);

        try
        {
            var profile = new SoundChainProfile
            {
                Name = "Gaming APO",
                EqualizerApoMode = EqualizerApoMode.IncludeFile,
                EqualizerApoIncludePath = @"C:\EQ\FPS_Target.txt"
            };

            cfg.Update(c =>
            {
                c.DeviceHost = server.BaseUri;
                c.EqualizerApoConfigPath = @"D:\CustomAPO\config.txt";
                c.Profiles.Add(profile);
                c.EventTriggers.Add(new EventTriggerRule
                {
                    Enabled = true,
                    TriggerKind = EventTriggerKind.AppLaunched,
                    AppExecutable = "valorant.exe",
                    RestoreOnAppExit = true,
                    Actions = [new EventActionItem { Kind = EventActionKind.ApplyProfile, ProfileId = profile.Id }]
                });
            });

            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var apo = new FakeApoController { CurrentText = "Original Config\r\n" };
            using var engine = new SoundChainEngine(cfg, sync, new StubAudioController(), apo);

            await engine.HandleAppActivatedOrLaunchedAsync(EventTriggerKind.AppLaunched, @"C:\Riot Games\VALORANT\valorant.exe");

            Assert.Single(apo.ApplyCalls);
            Assert.Equal(EqualizerApoMode.IncludeFile, apo.ApplyCalls[0].Mode);
            Assert.Equal(@"C:\EQ\FPS_Target.txt", apo.ApplyCalls[0].IncludePath);
            Assert.Equal(@"D:\CustomAPO\config.txt", apo.ApplyCalls[0].ConfigPath);
            Assert.Equal(@"Include: C:\EQ\FPS_Target.txt", apo.CurrentText);

            await engine.HandleAppDeactivatedOrExitedAsync(EventTriggerKind.AppLaunched, "valorant.exe");

            Assert.Single(apo.RestoreCalls);
            Assert.Equal("Original Config\r\n", apo.CurrentText);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task SoundChainEngine_EmitsErrorNotificationWhenEqualizerApoWriteFails()
    {
        await using var server = new MockSasServer();
        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-apo-err-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c => c.DeviceHost = server.BaseUri);

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var apo = new FakeApoController { NextApplyShouldFail = true };
            using var engine = new SoundChainEngine(cfg, sync, new StubAudioController(), apo);

            var errors = new List<(string Title, string Body, bool IsError)>();
            engine.ExecutionNotification += (_, evt) =>
            {
                if (evt.IsError)
                    errors.Add(evt);
            };

            var profile = new SoundChainProfile
            {
                Name = "Bypass",
                EqualizerApoMode = EqualizerApoMode.Bypass
            };

            await engine.ApplyProfileAsync(profile);

            Assert.Single(errors);
            Assert.Contains("Equalizer APO", errors[0].Title);
            Assert.Contains("write denied", errors[0].Body);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public async Task SoundChainEngine_EmitsWarningNotificationWhenApoEditorIsOpen()
    {
        await using var server = new MockSasServer();
        using var api = new SasApiClient();
        var cfgPath = Path.Combine(Path.GetTempPath(), $"sas-apo-warn-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(cfgPath);
        cfg.Update(c => c.DeviceHost = server.BaseUri);

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();
            var apo = new FakeApoController { NextApplyWarning = "Editor 창이 열려 있습니다." };
            using var engine = new SoundChainEngine(cfg, sync, new StubAudioController(), apo);

            var notifications = new List<(string Title, string Body, bool IsError)>();
            engine.ExecutionNotification += (_, evt) => notifications.Add(evt);

            await engine.ApplyProfileAsync(new SoundChainProfile
            {
                Name = "EditorOpen",
                EqualizerApoMode = EqualizerApoMode.Bypass
            });

            var warning = Assert.Single(notifications, n => n.Title.Contains("Equalizer APO"));
            Assert.False(warning.IsError);
            Assert.Contains("Editor", warning.Body);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }
}
