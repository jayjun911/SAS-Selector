using System.Net;
using SasSelector.Core.Network;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class MacDiscoveryServiceTests
{
    private sealed class FakeArpProbe : IArpProbe
    {
        public Dictionary<IPAddress, string> Cache { get; } = new();
        public Dictionary<IPAddress, string> SweepMap { get; } = new();
        public List<IPAddress> LocalIps { get; } = [IPAddress.Parse("192.0.2.10")];

        public Task<string?> ResolveMacAsync(IPAddress ipAddress, CancellationToken ct = default)
            => Task.FromResult(SweepMap.TryGetValue(ipAddress, out var mac) ? mac : null);

        public IReadOnlyDictionary<IPAddress, string> ReadArpCache() => Cache;

        public IReadOnlyList<IPAddress> GetLocalCandidateIpv4Addresses() => LocalIps;
    }

    [Theory]
    [InlineData("aa-bb-cc-dd-ee-ff", "AA:BB:CC:DD:EE:FF")]
    [InlineData("AA:BB:CC:DD:EE:FF", "AA:BB:CC:DD:EE:FF")]
    [InlineData("aabbccddeeff", "AA:BB:CC:DD:EE:FF")]
    [InlineData("invalid", "")]
    public void NormalizeMac_HandlesStandardFormats(string input, string expected)
    {
        Assert.Equal(expected, MacAddressHelper.Normalize(input));
    }

    [Fact]
    public async Task DiscoverByMac_FindsMockServerInArpCacheAndVerifiesApiState()
    {
        await using var server = new MockSasServer();
        var port = new Uri(server.BaseUri).Port;
        using var api = new SasApiClient();

        var fakeArp = new FakeArpProbe();
        fakeArp.Cache[IPAddress.Parse("127.0.0.1")] = "aa-bb-cc-dd-ee-ff";

        var discovery = new MacDiscoveryService(api, fakeArp);
        var result = await discovery.DiscoverByMacAsync("AA:BB:CC:DD:EE:FF", port: port);

        Assert.NotNull(result);
        Assert.Equal("127.0.0.1", result.IpAddress);
        Assert.Equal("AA:BB:CC:DD:EE:FF", result.MacAddress);
        Assert.True(result.State.IsPoweredOn);
    }

    [Fact]
    public async Task DiscoverByMac_SweepsSubnetAndDiscoversWhenNotInArpCache()
    {
        await using var server = new MockSasServer();
        var port = new Uri(server.BaseUri).Port;
        using var api = new SasApiClient();

        var fakeArp = new FakeArpProbe();
        fakeArp.SweepMap[IPAddress.Parse("127.0.0.1")] = "AA:BB:CC:DD:EE:FF";

        var discovery = new MacDiscoveryService(api, fakeArp);
        var result = await discovery.DiscoverByMacAsync("AA:BB:CC:DD:EE:FF", port: port, manualSubnetCidr: "127.0.0.0/24");

        Assert.NotNull(result);
        Assert.Equal("127.0.0.1", result.IpAddress);
        Assert.Equal("AA:BB:CC:DD:EE:FF", result.MacAddress);
    }

    [Fact]
    public async Task DiscoverFirstDevice_FindsDeviceWithoutKnowingMacOrIp()
    {
        await using var server = new MockSasServer();
        var port = new Uri(server.BaseUri).Port;
        using var api = new SasApiClient();

        var fakeArp = new FakeArpProbe();
        fakeArp.SweepMap[IPAddress.Parse("127.0.0.1")] = "AA:BB:CC:11:22:33";

        var discovery = new MacDiscoveryService(api, fakeArp);
        var result = await discovery.DiscoverFirstDeviceAsync(port: port, manualSubnetCidr: "127.0.0.0/24");

        Assert.NotNull(result);
        Assert.Equal("127.0.0.1", result.IpAddress);
        Assert.Equal("AA:BB:CC:11:22:33", result.MacAddress);
        Assert.True(result.State.IsPoweredOn);
    }

    [Fact]
    public void BuildSlash24Prefixes_PrioritizesManualCidrThenLocalAdapters()
    {
        using var api = new SasApiClient();
        var fakeArp = new FakeArpProbe();
        fakeArp.LocalIps.Add(IPAddress.Parse("192.168.10.22"));

        var discovery = new MacDiscoveryService(api, fakeArp);
        var prefixes = discovery.BuildSlash24Prefixes("192.0.2.0/24");

        Assert.Equal(["192.0.2", "192.168.10"], prefixes);
    }
}
