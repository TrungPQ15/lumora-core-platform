namespace Lumora.Core.Domain.Enums;

public enum AgentRunStatus { Running, Completed, Failed, Cancelled, LimitReached }
public enum AgentRunStepKind { Reasoning, ToolCall }
public enum AgentRunStepStatus { Running, Succeeded, Failed, Cancelled }

public enum AgentEvaluationRunStatus { Queued, Running, Completed, Failed, Cancelled }
