using System.Net;
using Microsoft.Extensions.Configuration;

namespace Lumora.Core.Api.Middlewares;

/// <summary>
/// When the web app serves the API under its own host (its <c>/api</c> proxy, 2026-12-07), every request reaches the
/// API from the web app's outbound addresses, so per-IP rate limits would be shared by all users. For a request from
/// one of the addresses in <c>ForwardedHeaders:TrustedProxies</c>, the caller is the last address left in
/// <c>X-Forwarded-For</c>: the one the web host's front end recorded. Anything a client wrote itself sits further
/// left and is ignored. Without the setting nothing changes.
/// </summary>
public sealed class TrustedProxyClientAddressMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string TrustedProxiesKey = "ForwardedHeaders:TrustedProxies";

    private readonly HashSet<IPAddress> _trusted = Read(configuration);

    public Task InvokeAsync(HttpContext context)
    {
        if (_trusted.Count > 0 && context.Connection.RemoteIpAddress is { } remote && _trusted.Contains(Normalize(remote)) &&
            ClientAddress(context.Request.Headers["X-Forwarded-For"].ToString()) is { } client)
        {
            context.Connection.RemoteIpAddress = client;
        }

        return next(context);
    }

    /// <summary>The right-most address in an <c>X-Forwarded-For</c> value; App Service may add a port.</summary>
    public static IPAddress? ClientAddress(string forwardedFor)
    {
        var last = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        if (last is null) return null;
        if (IPAddress.TryParse(last, out var address)) return Normalize(address);
        return IPEndPoint.TryParse(last, out var endpoint) ? Normalize(endpoint.Address) : null;
    }

    private static HashSet<IPAddress> Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(TrustedProxiesKey);
        // An array in JSON, or one comma-separated app setting (ForwardedHeaders__TrustedProxies).
        var values = section.GetChildren().Select(child => child.Value)
            .Concat((section.Value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => IPAddress.TryParse(value!.Trim(), out var address) ? Normalize(address) : null)
            .OfType<IPAddress>()
            .ToHashSet();
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
