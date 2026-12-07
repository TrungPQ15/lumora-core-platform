using Lumora.Core.Application.Features.System.Configurations;
using Lumora.Core.Application.Features.System.Contracts;
using Lumora.Core.Application.Features.System.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.System.Services;

public sealed class SystemStatusService(
    IOptionsMonitor<MaintenanceOptions> maintenanceOptions) : ISystemStatusService
{
    public SystemStatusResponse GetStatus()
    {
        var maintenance = maintenanceOptions.CurrentValue;
        return new SystemStatusResponse(
            new MaintenanceStatusResponse(
                maintenance.Enabled,
                maintenance.Message,
                maintenance.StartedAt,
                maintenance.EstimatedEndAt));
    }
}
