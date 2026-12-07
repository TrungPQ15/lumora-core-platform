using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// Evaluation suites (Phase 8, P8-D6): cases that measure an agent's answers across models and instruction versions.
public class AgentEvaluationSuiteEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ArchivedAt { get; set; }
    // Scheduled runs (Phase 9, P9-D5): a UTC cron, the models, and the person the runs work for (who set the schedule).
    public string? ScheduleCron { get; set; }
    public List<Guid> ScheduleModelIds { get; set; } = [];
    public Guid? ScheduleUserId { get; set; }
    public DateTime? LastScheduledFor { get; set; }
    // A rubric score at or above this passes (Phase 17; AIP Evals' metric objectives). 0.1 to 1.
    public decimal PassScore { get; set; } = 0.7m;
    public List<AgentEvaluationCaseEntity> Cases { get; set; } = [];
}

// A question and how to grade its answer: functions the agent must call, phrases the answer must contain, and an
// optional rubric a grader model scores. SourceRunId when the case was promoted from a real run (personal data removed).
public class AgentEvaluationCaseEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid SuiteId { get; set; }
    public string Question { get; set; } = string.Empty;
    public List<string> ExpectedFunctions { get; set; } = [];
    public List<string> ExpectedPhrases { get; set; } = [];
    public string? Rubric { get; set; }
    // Values for the agent's inputs when this case runs (Phase 16): a JSON object, input name -> value.
    public JsonDocument? Inputs { get; set; }
    public Guid? SourceRunId { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

// One run of a suite: every case against every chosen model, with the agent's instructions at that time.
public class AgentEvaluationRunEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid SuiteId { get; set; }
    public Guid AgentId { get; set; }
    public List<Guid> ModelDeploymentIds { get; set; } = [];
    // The cases this run answers (Phase 17: run one case while iterating); empty runs every case of the suite.
    public List<Guid> CaseIds { get; set; } = [];
    public string PolicyVersion { get; set; } = string.Empty;
    public AgentEvaluationRunStatus Status { get; set; } = AgentEvaluationRunStatus.Queued;
    public Guid RequestedByUserId { get; set; }
    public int CaseCount { get; set; }
    public int PassedCount { get; set; }
    public decimal? AverageScore { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public List<AgentEvaluationResultEntity> Results { get; set; } = [];
}

// The graded answer of one case on one model. Checks holds each check's outcome ({ kind, expected, passed, detail }).
public class AgentEvaluationResultEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid RunId { get; set; }
    public Guid CaseId { get; set; }
    public Guid ModelDeploymentId { get; set; }
    public bool Passed { get; set; }
    public decimal Score { get; set; }
    public string Answer { get; set; } = string.Empty;
    public List<string> FunctionsCalled { get; set; } = [];
    public JsonDocument Checks { get; set; } = JsonDocument.Parse("[]");
    public string? GraderReason { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public int DurationMs { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
