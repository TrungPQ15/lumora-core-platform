using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class TenantDomainEntity
{
    private string _hostName = string.Empty;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string HostName
    {
        get => _hostName;
        set => _hostName = NormalizeHostName(value);
    }
    public bool IsPrimary { get; set; }
    public bool IsActive { get; set; } = true;
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public TenantEntity Tenant { get; set; } = null!;

    public static string NormalizeHostName(string value)
    {
        var hostInput = value.Trim();
        var isUrl = hostInput.Contains("://", StringComparison.Ordinal);
        var candidate = isUrl ? hostInput : $"{Uri.UriSchemeHttp}://{hostInput}";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException("A valid host name is required.", nameof(value));
        }

        var normalizedHost = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (Uri.CheckHostName(normalizedHost) == UriHostNameType.Unknown)
        {
            throw new ArgumentException("A valid host name is required.", nameof(value));
        }

        return normalizedHost;
    }
}