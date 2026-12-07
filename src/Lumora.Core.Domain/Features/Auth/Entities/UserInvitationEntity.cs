namespace Lumora.Core.Domain.Entities;

public sealed class UserInvitationEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string? ProtectedToken { get; set; }
    public string PortalOrigin { get; set; } = string.Empty;
    public DateTime RequestedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? QueuedAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public TenantEntity Tenant { get; set; } = null!;
}
