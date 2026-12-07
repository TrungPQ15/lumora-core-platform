using System.Net;
using System.Net.Sockets;

namespace Lumora.Core.Application.Features.Shared.Network;

/// <summary>
/// Whether an address is on the public internet. Server-side calls to addresses people type (plugins, integrations)
/// must never reach the machine itself, the private network or the cloud metadata service (SSRF).
/// </summary>
public static class NetworkAddresses
{
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.None) || address.Equals(IPAddress.IPv6None))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !(address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal ||
                address.IsIPv6Multicast || address.IsIPv4MappedToIPv6);

        var b = address.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 ||
            (b[0] == 100 && b[1] is >= 64 and <= 127) ||     // carrier-grade NAT
            (b[0] == 169 && b[1] == 254) ||                   // link-local, cloud metadata
            (b[0] == 172 && b[1] is >= 16 and <= 31) ||
            (b[0] == 192 && b[1] == 168) ||
            (b[0] == 192 && b[1] == 0 && b[2] == 0) ||       // IETF protocol assignments
            (b[0] == 198 && b[1] is 18 or 19) ||              // benchmarking
            b[0] >= 224);                                     // multicast, reserved, broadcast
    }
}
