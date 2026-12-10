using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class SasApiClientTests
{
    [Fact]
    public async Task GetState_MapsVerifiedFirmwareFields_IncludingInvertedVolumeBypass()
    {
        await using var server = new MockSasServer();
        using var client = new SasApiClient();
        client.Configure(server.BaseUri, 2000);

        var state = await client.GetStateAsync();

        Assert.True(state.IsPoweredOn);
        Assert.False(state.IsHardwareMenuLocked);
        Assert.Equal(OperatingMode.Select, state.Mode);
        Assert.Equal(0, state.SourceIndex);
        Assert.Equal(1, state.AmpIndex);
        Assert.Equal(0, state.SpeakerIndex);
        Assert.Equal(DisplayMode.Vu2, state.Display);
        Assert.True(state.IsVolumeOn); // vb=0 means Volume ON
        Assert.True(state.IsSpeakerGainHigh);
        Assert.Equal(33, state.Att2Raw);
        Assert.Equal("-16.5 dB", DeviceState.FormatAttenuationDb(state.Att2Raw));
    }

    [Fact]
    public async Task VerifiedCommands_SendExpectedFirmwareParameters()
    {
        await using var server = new MockSasServer();
        using var client = new SasApiClient();
        client.Configure(server.BaseUri, 2000);

        // Display NONE must send a=2 (not 1)
        await client.SetDisplayAsync(DisplayMode.None);
        Assert.Equal(DisplayMode.None, (await client.GetStateAsync()).Display);

        // Volume OFF sends volbyp a=1 -> vb=1 -> IsVolumeOn=false
        await client.SetVolumeOnAsync(false);
        Assert.False((await client.GetStateAsync()).IsVolumeOn);

        // Volume ON sends volbyp a=0 -> vb=0 -> IsVolumeOn=true
        await client.SetVolumeOnAsync(true);
        Assert.True((await client.GetStateAsync()).IsVolumeOn);

        // Source, Amp, Speaker, Subwoofer, Attenuation
        await client.SetSourceAsync(2);
        await client.SetAmpAsync(0);
        await client.SetSpeakerAsync(1);
        await client.SetSubwooferOnAsync(true);
        await client.SetAttenuationAsync(2, 40, commit: true);

        var s = await client.GetStateAsync();
        Assert.Equal(2, s.SourceIndex);
        Assert.Equal(0, s.AmpIndex);
        Assert.Equal(1, s.SpeakerIndex);
        Assert.True(s.IsSubwooferOn);
        Assert.True(s.IsSpeakerSlotDisabled(2));
        Assert.False(s.IsAmpSlotDisabled(2));
        Assert.Equal(40, s.Att2Raw);
        Assert.Contains(("disp", 2, 0, 0), server.RecordedCommands);
        Assert.Contains(("att", 2, 40, 1), server.RecordedCommands);
    }

    [Fact]
    public async Task SetPowerAsync_IsIdempotentDespiteToggleFirmware()
    {
        await using var server = new MockSasServer();
        using var client = new SasApiClient();
        var configPath = Path.Combine(Path.GetTempPath(), $"sas-test-{Guid.NewGuid():N}.json");
        var configService = new ConfigService(configPath);
        configService.Update(c => c.DeviceHost = server.BaseUri);

        using var sync = new DeviceSyncService(client, configService);

        // Already ON -> SetPowerAsync(true) should NOT send toggle command
        Assert.True(await sync.SetPowerAsync(true));
        Assert.DoesNotContain(server.RecordedCommands, c => c.Command == "power");

        // Turn OFF -> sends exactly one toggle
        Assert.True(await sync.SetPowerAsync(false));
        Assert.Single(server.RecordedCommands, c => c.Command == "power");
        Assert.False((await client.GetStateAsync()).IsPoweredOn);

        // Already OFF -> SetPowerAsync(false) should NOT toggle back on
        Assert.True(await sync.SetPowerAsync(false));
        Assert.Single(server.RecordedCommands, c => c.Command == "power");

        // Locked by hardware menu -> refuses power change
        server.SetState(s => s with { Menu = 1 });
        Assert.False(await sync.SetPowerAsync(true));
        Assert.Single(server.RecordedCommands, c => c.Command == "power");

        File.Delete(configPath);
    }
}
