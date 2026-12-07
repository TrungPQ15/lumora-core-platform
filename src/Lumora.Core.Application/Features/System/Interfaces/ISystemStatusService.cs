using Lumora.Core.Application.Features.System.Contracts;

namespace Lumora.Core.Application.Features.System.Interfaces;

public interface ISystemStatusService
{
    SystemStatusResponse GetStatus();
}
