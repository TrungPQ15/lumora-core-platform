using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Audit.Contracts;

public sealed record AuditLogEntry(
    Guid TenantId,
    Guid? UserId,
    string Action,
    string EntityType,
    Guid? EntityId,
    AuditOutcome Outcome,
    string? IpAddress,
    string? UserAgent,
    string? CorrelationId,
    JsonDocument? Metadata);