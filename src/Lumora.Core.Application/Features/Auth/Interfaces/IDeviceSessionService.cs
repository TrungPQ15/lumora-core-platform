using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

public sealed record DeviceSessionCredentials(DeviceSessionEntity Session, string RefreshToken);

public interface IDeviceSessionService
{
    Task<DeviceSessionCredentials> CreateAsync(Guid userId, string? userAgent, CancellationToken cancellationToken);
    Task<DeviceSessionEntity?> FindByRefreshAsync(string token, CancellationToken cancellationToken);
    Task<DeviceSessionCredentials?> RotateAsync(DeviceSessionEntity session, string token, CancellationToken cancellationToken);
    Task<bool> IsActiveAsync(Guid id, Guid userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<DeviceSessionResponse>> ListAsync(Guid userId, Guid? currentId, CancellationToken cancellationToken);
    Task<Result<DeviceSessionEntity>> TrustAsync(Guid id, Guid userId, string refreshToken, CancellationToken cancellationToken);
    Task<bool> RevokeAsync(Guid userId, Guid? id, Guid? exceptId, CancellationToken cancellationToken);
    /// <summary>Days a trusted browser stays signed in without use.</summary>
    int TrustedIdleDays { get; }
}
