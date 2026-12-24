namespace SasSelector.Core.Models;

/// <summary>A UPnP/DLNA MediaRenderer found on the LAN (Eversolo, AV receiver, TV ...).</summary>
/// <param name="ControlUrl">Absolute AVTransport:1 control URL.</param>
/// <param name="LocalAddress">Local IPv4 interface that received the SSDP reply (used for the relay URL).</param>
/// <param name="Address">Device IPv4 address (for display).</param>
public sealed record DlnaRenderer(string FriendlyName, string Udn, string ControlUrl, string LocalAddress, string Address = "")
{
    public string DisplayName => string.IsNullOrWhiteSpace(FriendlyName) ? Udn : FriendlyName;
    public override string ToString() => DisplayName;
}