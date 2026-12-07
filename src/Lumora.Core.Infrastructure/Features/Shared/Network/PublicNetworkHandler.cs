using System.Net;
using System.Net.Sockets;
using Lumora.Core.Application.Features.Shared.Network;

namespace Lumora.Core.Infrastructure.Features.Shared.Network;

/// <summary>
/// The handler for HttpClients that call addresses people type (MCP plugins, ontology integrations). The host name is
/// resolved when connecting and refused when any of its addresses is not public, so a name that points at the private
/// network or the metadata service (DNS rebinding included) is never reached. No redirects, no cookies.
/// </summary>
public static class PublicNetworkHandler
{
    public const string RefusedMessage = "The address is not on the public internet.";

    /// <param name="allowPrivateNetworks">Development only: local test servers on this machine or network.</param>
    public static SocketsHttpHandler Create(bool allowPrivateNetworks) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken);
            if (addresses.Length == 0 || (!allowPrivateNetworks && !addresses.All(NetworkAddresses.IsPublic)))
                throw new HttpRequestException(RefusedMessage);

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
}
