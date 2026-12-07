using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Queries;

public sealed record GetAiModelDeploymentsQuery(
    AiModelType? Type = null,
    bool? EnabledOnly = null,
    bool? VisibleToAdminsOnly = null);
