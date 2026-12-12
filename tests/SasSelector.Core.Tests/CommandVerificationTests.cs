using System.Runtime.CompilerServices;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

/// <summary>Keeps the diagnostics log out of the user's %APPDATA% while the test assembly runs.</summary>
internal static class TestLogSetup
{
    [ModuleInitializer]
    internal static void DisableDiagnosticsLog() => DiagnosticsLog.Enabled = false;
}

/// <summary>
/// Regression tests for the "first click after a long idle is swallowed" bug (reproduced 2026-12-12):
/// the device acknowledges the command with 200 OK but does not apply it, so the app must confirm the
/// result against /api/state and retry once - without ever double-toggling power.
/// </summary>
public sealed class CommandVerificationTests
{
    private sealed class Harness : IAsyncDisposable
    {
        public MockSasServer Server { get; }
        public SasApiClient Api { get; }
        public DeviceSyncService Sync { get; }

        private readonly string _configPath;

        private Harness(MockSasServer server, SasApiClient api, DeviceSyncService sync, string configPath)
        {
            Server = server;
            Api = api;
            Sync = sync;
            _configPath = configPath;
        }

        public static async Task<Harness> CreateAsync()
        {
            var server = new MockSasServer();
            var api = new SasApiClient();
            var configPath = Path.Combine(Path.GetTempPath(), $"sas-verify-{Guid.NewGuid():N}.json");
            var cfg = new ConfigService(configPath);
            cfg.Update(c => c.DeviceHost = server.BaseUri);

            var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();

            return new Harness(server, api, sync, configPath);
        }

        public async ValueTask DisposeAsync()
        {
            Sync.Dispose();
            Api.Dispose();
            await Server.DisposeAsync();

            if (File.Exists(_configPath))
                File.Delete(_configPath);
        }
    }

    [Fact]
    public async Task SetAmpAsync_RetriesOnce_WhenTheDeviceSwallowsTheFirstCommand()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.IgnoreNextCommands = 1;

        Assert.True(await h.Sync.SetAmpAsync(2));

        Assert.Equal(2, h.Sync.CurrentState?.AmpIndex);
        Assert.Equal(2, h.Server.RecordedCommands.Count(c => c.Command == "amp"));
        Assert.Single(h.Server.IgnoredCommands);
    }

    [Fact]
    public async Task SetSourceAsync_RetriesOnce_WhenTheFirstCommandIsSwallowed()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.IgnoreNextCommands = 1;

        Assert.True(await h.Sync.SetSourceAsync(2));

        Assert.Equal(2, h.Sync.CurrentState?.SourceIndex);
        Assert.Equal(2, h.Server.RecordedCommands.Count(c => c.Command == "src"));
    }

    [Fact]
    public async Task SetAmpAsync_DoesNotRetry_WhenTheCommandIsAppliedTheFirstTime()
    {
        await using var h = await Harness.CreateAsync();

        Assert.True(await h.Sync.SetAmpAsync(0));

        Assert.Single(h.Server.RecordedCommands, c => c.Command == "amp");
        Assert.Empty(h.Server.IgnoredCommands);
    }

    [Fact]
    public async Task SetAmpAsync_ReportsFailure_WhenBothAttemptsAreSwallowed()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.IgnoreNextCommands = 2;

        Assert.False(await h.Sync.SetAmpAsync(0));

        // Two attempts, nothing applied (the mock starts on AMP 2).
        Assert.Equal(2, h.Server.RecordedCommands.Count(c => c.Command == "amp"));
        Assert.Equal(2, h.Server.IgnoredCommands.Count);
        Assert.Equal(1, h.Sync.CurrentState?.AmpIndex);
    }

    [Fact]
    public async Task SetPowerAsync_ReReadsBeforeRetrying_SoItNeverDoubleToggles()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.IgnoreNextCommands = 1;

        Assert.True(await h.Sync.SetPowerAsync(false));

        // Still exactly two toggles (one swallowed, one applied) and the unit really is OFF.
        Assert.False(h.Sync.CurrentState!.IsPoweredOn);
        Assert.Equal(2, h.Server.RecordedCommands.Count(c => c.Command == "power"));
        Assert.Single(h.Server.IgnoredCommands);
    }

    [Fact]
    public async Task ConcurrentSelections_AreSerialised_AndTheLastOneWins()
    {
        await using var h = await Harness.CreateAsync();

        // Two clicks in quick succession (now allowed to run concurrently by the command itself).
        var first = h.Sync.SetAmpAsync(0);
        var second = h.Sync.SetAmpAsync(2);

        Assert.True(await first);
        Assert.True(await second);

        Assert.Equal(2, h.Sync.CurrentState?.AmpIndex);
        // Exactly one command per click - no interleaved confirmation/retry churn.
        Assert.Equal(2, h.Server.RecordedCommands.Count(c => c.Command == "amp"));
        Assert.Empty(h.Server.IgnoredCommands);
    }

    [Fact]
    public async Task SetAmpAsync_RetriesOnce_WhenTheFirstSendFailsWith503()
    {
        await using var h = await Harness.CreateAsync();
        h.Server.FailNextCommands = 1;

        Assert.True(await h.Sync.SetAmpAsync(0));

        Assert.Equal(0, h.Sync.CurrentState?.AmpIndex);
        // Only the applied request reaches ApplyCommand; the 503 attempt is not recorded.
        Assert.Single(h.Server.RecordedCommands, c => c.Command == "amp");
    }

    [Fact]
    public async Task VerifiedCommand_ReturnsFalseInsteadOfThrowing_WhenTheDeviceIsUnreachable()
    {
        var server = new MockSasServer();
        var deadUri = server.BaseUri;
        await server.DisposeAsync();

        using var api = new SasApiClient();
        var configPath = Path.Combine(Path.GetTempPath(), $"sas-dead-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(configPath);
        cfg.Update(c =>
        {
            c.DeviceHost = deadUri;
            c.RequestTimeoutMs = 500;   // keep the test fast (two attempts + settle)
        });

        using var sync = new DeviceSyncService(api, cfg);

        try
        {
            // Send failures must never escape into the dispatcher (that used to terminate the app).
            Assert.False(await sync.SetAmpAsync(0));
        }
        finally
        {
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }
}
