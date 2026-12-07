namespace Lumora.Core.Application.Common.Constants;

// Values of the Messaging:Transport setting.
public static class MessagingTransports
{
    // Azure Service Bus; the Functions worker consumes the queues. The default.
    public const string ServiceBus = "ServiceBus";

    // Development only: messages stay in the API process. Queues with a local handler
    // (knowledge ingestion) are processed there; others are logged and dropped.
    public const string Local = "Local";
}
