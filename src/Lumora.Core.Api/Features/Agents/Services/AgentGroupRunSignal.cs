using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Api.Features.Agents.Services;

/// <summary>
/// "A group run is waiting": announces the agent-group-runs queue (owner, 2026-11-25: messages, not polling). Saving a
/// queued run announces it too; this covers callers that change a run without leaving it queued in the tracked context.
/// </summary>
public sealed class AgentGroupRunSignal(IBackgroundWorkSignal signal) : IAgentGroupRunSignal
{
    public void Notify() => _ = signal.AnnounceAsync(ServiceBusQueueNames.AgentGroupRuns, null, CancellationToken.None);
}
