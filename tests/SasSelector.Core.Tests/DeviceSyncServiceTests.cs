using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class DeviceSyncServiceTests
{
    [Fact]
    public async Task QueueAttenuationChange_SendsPreviewThenCommit_AndHoldsDuringDrag()
    {
        await using var server = new MockSasServer();
        using var api = new SasApiClient();
        var configPath = Path.Combine(Path.GetTempPath(), $"sas-sync-{Guid.NewGuid():N}.json");
        var cfg = new ConfigService(configPath);
        cfg.Update(c => c.DeviceHost = server.BaseUri);

        try
        {
            using var sync = new DeviceSyncService(api, cfg);
            await sync.RefreshNowAsync();

            // Simulate rapid drag updates (k=0 preview)
            sync.QueueAttenuationChange(2, 50, immediateCommit: false);
            Assert.True(sync.IsAttenuationDragging(2));
            Assert.Equal(50, sync.CurrentState?.Att2Raw);

            // While dragging, polling should NOT overwrite held slider value (33 on server vs 50 local)
            await sync.RefreshNowAsync();
            Assert.Equal(50, sync.CurrentState?.Att2Raw);

            // Immediate commit sends k=1 and clears drag hold
            sync.QueueAttenuationChange(2, 64, immediateCommit: true);
            await Task.Delay(350);

            Assert.Contains(("att", 2, 64, 1), server.RecordedCommands);
            Assert.False(sync.IsAttenuationDragging(2));
            Assert.Equal(64, (await api.GetStateAsync()).Att2Raw);
        }
        finally
        {
            if (File.Exists(configPath))
                File.Delete(configPath);
        }
    }
}
