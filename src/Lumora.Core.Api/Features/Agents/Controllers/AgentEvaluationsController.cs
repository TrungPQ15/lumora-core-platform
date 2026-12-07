using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Features.Agents.Evaluations;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

// Evaluation suites of an agent (Phase 8, P8-D6): the service also checks the caller's Update access to the agent.
[ApiController]
[Authorize(Policy = Permissions.Agent.Update)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.Agents)]
public sealed class AgentEvaluationsController(IAgentEvaluationService evaluations, TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.AgentEvaluationSuites)]
    public Task<ActionResult<IReadOnlyList<EvaluationSuiteResponse>>> Suites(Guid agentId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.ListSuitesAsync(tenantId, userId, agentId, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.AgentEvaluationSuites)]
    public Task<ActionResult<EvaluationSuiteResponse>> CreateSuite(Guid agentId, [FromBody] EvaluationSuiteRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.SaveSuiteAsync(tenantId, userId, agentId, null, request, cancellationToken), cancellationToken);

    [HttpPut(ApiRoutes.AgentEvaluationSuite)]
    public Task<ActionResult<EvaluationSuiteResponse>> UpdateSuite(Guid agentId, Guid suiteId, [FromBody] EvaluationSuiteRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.SaveSuiteAsync(tenantId, userId, agentId, suiteId, request, cancellationToken), cancellationToken);

    [HttpPut(ApiRoutes.AgentEvaluationSchedule)]
    [EndpointSummary("Set or clear the suite's run schedule (UTC cron and models)")]
    public Task<ActionResult<EvaluationSuiteResponse>> SaveSchedule(Guid agentId, Guid suiteId, [FromBody] EvaluationScheduleRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.SaveScheduleAsync(tenantId, userId, agentId, suiteId, request, cancellationToken), cancellationToken);

    [HttpDelete(ApiRoutes.AgentEvaluationSuite)]
    public Task<ActionResult<bool>> ArchiveSuite(Guid agentId, Guid suiteId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.ArchiveSuiteAsync(tenantId, userId, agentId, suiteId, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.AgentEvaluationCases)]
    public Task<ActionResult<EvaluationSuiteResponse>> AddCase(Guid agentId, Guid suiteId, [FromBody] EvaluationCaseRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.SaveCaseAsync(tenantId, userId, agentId, suiteId, null, request, cancellationToken), cancellationToken);

    [HttpPut(ApiRoutes.AgentEvaluationCase)]
    public Task<ActionResult<EvaluationSuiteResponse>> UpdateCase(Guid agentId, Guid suiteId, Guid caseId, [FromBody] EvaluationCaseRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.SaveCaseAsync(tenantId, userId, agentId, suiteId, caseId, request, cancellationToken), cancellationToken);

    [HttpDelete(ApiRoutes.AgentEvaluationCase)]
    public Task<ActionResult<EvaluationSuiteResponse>> DeleteCase(Guid agentId, Guid suiteId, Guid caseId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.DeleteCaseAsync(tenantId, userId, agentId, suiteId, caseId, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.AgentEvaluationPromote)]
    [EndpointSummary("Turn one of your chat runs with the agent into a case (emails, numbers and links removed)")]
    public Task<ActionResult<EvaluationSuiteResponse>> Promote(Guid agentId, Guid suiteId, Guid runId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.PromoteRunAsync(tenantId, userId, agentId, suiteId, runId, cancellationToken), cancellationToken);

    [HttpGet(ApiRoutes.AgentEvaluationRuns)]
    public Task<ActionResult<IReadOnlyList<EvaluationRunResponse>>> Runs(Guid agentId, Guid suiteId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.ListRunsAsync(tenantId, userId, agentId, suiteId, cancellationToken), cancellationToken);

    [HttpPost(ApiRoutes.AgentEvaluationRuns)]
    public Task<ActionResult<EvaluationRunResponse>> StartRun(Guid agentId, Guid suiteId, [FromBody] StartEvaluationRunRequest request,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.StartRunAsync(tenantId, userId, agentId, suiteId, request, cancellationToken), cancellationToken);

    [HttpGet(ApiRoutes.AgentEvaluationRun)]
    public Task<ActionResult<EvaluationRunResponse>> Run(Guid agentId, Guid runId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => evaluations.GetRunAsync(tenantId, userId, agentId, runId, cancellationToken), cancellationToken);
}
