namespace Lumora.Core.Application.Features.Agents.Contracts;

// A streamed reply ended with a run failure; ErrorCode is an AgentRunErrorCodes value the API passes to the client.
public sealed class AgentReplyFailedException(string errorCode)
    : InvalidOperationException("The chat provider could not complete the response.")
{
    public string ErrorCode { get; } = errorCode;
}
