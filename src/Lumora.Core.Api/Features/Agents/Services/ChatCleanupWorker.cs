using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Api.Features.Agents.Services;

/// <summary>
/// After a large chat deletion: announces the chat-cleanup queue, which finishes what the deletion left (provider
/// conversations, uploads pending cleanup). The sweep job announces it every few minutes too, which retries provider
/// conversations until the provider confirms (owner, 2026-11-25: messages, not polling).
/// </summary>
public sealed class ChatCleanupSignal(IBackgroundWorkSignal signal) : IChatCleanupSignal
{
    public void Notify() => _ = signal.AnnounceAsync(ServiceBusQueueNames.ChatCleanup, null, CancellationToken.None);
}
