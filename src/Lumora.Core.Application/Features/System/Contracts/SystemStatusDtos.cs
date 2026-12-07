namespace Lumora.Core.Application.Features.System.Contracts;

public sealed record SystemStatusResponse(
    MaintenanceStatusResponse Maintenance);

public sealed record MaintenanceStatusResponse(
    bool Enabled,
    string? Message,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EstimatedEndAt);
