using System.Threading.Channels;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

public sealed record LocalQueueMessage(string QueueName, BinaryData Body, int Attempt = 1);

// In-process queue for the local message transport. Messages are lost when the process stops,
// which is acceptable for development only.
public sealed class LocalMessageQueue(IEnumerable<string> handledQueues)
{
    public const int Capacity = 1_000;

    private readonly HashSet<string> handledQueues = handledQueues.ToHashSet(StringComparer.Ordinal);

    private readonly Channel<LocalQueueMessage> channel = Channel.CreateBounded<LocalQueueMessage>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public bool Handles(string queueName) => handledQueues.Contains(queueName);

    public ValueTask EnqueueAsync(LocalQueueMessage message, CancellationToken cancellationToken) =>
        channel.Writer.WriteAsync(message, cancellationToken);

    public IAsyncEnumerable<LocalQueueMessage> ReadAllAsync(CancellationToken cancellationToken) =>
        channel.Reader.ReadAllAsync(cancellationToken);
}

// Handles one queue's messages in the local transport. Resolved per message from a new scope.
public interface ILocalQueueMessageHandler
{
    string QueueName { get; }

    Task HandleAsync(BinaryData body, CancellationToken cancellationToken);
}
