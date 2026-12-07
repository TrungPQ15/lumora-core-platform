namespace Lumora.Core.Domain.Constants;

// Column limits shared by persistence configuration and the code that bounds run trace data.
public static class AgentRunFieldLimits
{
    public const int PolicyVersion = 100;
    public const int ErrorCode = 100;
    public const int CorrelationId = 128;
    public const int StepName = 128;
    public const int ProviderCallId = 128;
    public const int InputSummary = 500;
    public const int Payload = 32_768;
    public const int MaxCitations = 50;
}
