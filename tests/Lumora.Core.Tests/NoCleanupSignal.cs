using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Tests;

// Records wake-ups of the chat cleanup worker.
internal sealed class NoCleanupSignal : IChatCleanupSignal
{
    public int Notified { get; private set; }

    public void Notify() => Notified++;
}
