using Lumora.Identity.Platform.Abstractions.Interfaces;

namespace Lumora.Core.Application.Interfaces;

public interface ICurrentUser : ICurrentUserContext
{
    Guid? UserId { get; }
    Guid? TenantId { get; }
    bool IsAuthenticated { get; }
    string? Email { get; }
    IReadOnlyCollection<string> Permissions { get; }
}
