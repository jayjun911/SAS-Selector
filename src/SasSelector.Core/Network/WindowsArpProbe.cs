using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace SasSelector.Core.Network;

public static class MacAddressHelper
{
    public static string Normalize(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
            return string.Empty;

        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12)
            return string.Empty;

        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public static bool AreEqual(string? a, string? b)
    {
        var na = Normalize(a);
        var nb = Normalize(b);
        return na.Length == 12 + 5 && string.Equals(na, nb, StringComparison.Ordinal);
    }
}

public interface IArpProbe
{
    Task<string?> ResolveMacAsync(IPAddress ipAddress, CancellationToken ct = default);
    IReadOnlyDictionary<IPAddress, string> ReadArpCache();
    IReadOnlyList<IPAddress> GetLocalCandidateIpv4Addresses();
}

public sealed class WindowsArpProbe : IArpProbe
{
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] pMacAddr, ref int phyAddrLen);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);

    public async Task<string?> ResolveMacAsync(IPAddress ipAddress, CancellationToken ct = default)
    {
        if (ipAddress.AddressFamily != AddressFamily.InterNetwork)
            return null;

        if (!OperatingSystem.IsWindows())
            return null;

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            uint destIp = BitConverter.ToUInt32(ipAddress.GetAddressBytes(), 0);
            byte[] mac = new byte[6];
            int len = mac.Length;
            int rc = SendARP(destIp, 0, mac, ref len);
            if (rc != 0 || len != 6)
                return null;

            return string.Join(':', mac.Select(b => b.ToString("X2")));
        }, ct).ConfigureAwait(false);
    }

    public IReadOnlyDictionary<IPAddress, string> ReadArpCache()
    {
        var result = new Dictionary<IPAddress, string>();
        if (!OperatingSystem.IsWindows())
            return result;

        int bytesNeeded = 0;
        GetIpNetTable(IntPtr.Zero, ref bytesNeeded, false);
        if (bytesNeeded <= 0)
            return result;

        IntPtr buffer = Marshal.AllocHGlobal(bytesNeeded);
        try
        {
            if (GetIpNetTable(buffer, ref bytesNeeded, false) != 0)
                return result;

            int entries = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = IntPtr.Add(buffer, 4);
            // MIB_IPNETROW size on Windows (x64/x86): 24 bytes
            const int rowSize = 24;

            for (int i = 0; i < entries; i++)
            {
                int addrLen = Marshal.ReadInt32(rowPtr, 4);
                if (addrLen == 6)
                {
                    byte[] macBytes = new byte[6];
                    Marshal.Copy(IntPtr.Add(rowPtr, 8), macBytes, 0, 6);
                    uint ipUint = (uint)Marshal.ReadInt32(rowPtr, 16);
                    int type = Marshal.ReadInt32(rowPtr, 20);
                    // 3 = Dynamic, 4 = Static
                    if (type is 3 or 4)
                    {
                        var ip = new IPAddress(BitConverter.GetBytes(ipUint));
                        var mac = string.Join(':', macBytes.Select(b => b.ToString("X2")));
                        result[ip] = mac;
                    }
                }
                rowPtr = IntPtr.Add(rowPtr, rowSize);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    public IReadOnlyList<IPAddress> GetLocalCandidateIpv4Addresses()
    {
        var ips = new List<(IPAddress Ip, int Priority)>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            var nameLower = (nic.Name + " " + nic.Description).ToLowerInvariant();
            bool looksVirtual = nameLower.Contains("virtual") ||
                                nameLower.Contains("vmware") ||
                                nameLower.Contains("hyper-v") ||
                                nameLower.Contains("vethernet") ||
                                nameLower.Contains("wsl");

            var props = nic.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.Any.Equals(g.Address));

            int priority = (!looksVirtual && hasGateway) ? 0 : (!looksVirtual ? 1 : 2);

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(ua.Address))
                {
                    ips.Add((ua.Address, priority));
                }
            }
        }

        return ips.OrderBy(x => x.Priority).Select(x => x.Ip).Distinct().ToList();
    }
}
