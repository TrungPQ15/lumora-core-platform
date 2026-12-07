using System.Text;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Jobs.Controllers;

/// <summary>Background jobs (platform-wide): schedules, run now, un-assign, time zone and history. CAN_MANAGE_JOBS.</summary>
[ApiController]
[Authorize(Policy = Permissions.Jobs.Manage)]
[Route(ApiRoutes.JobsAdmin)]
public sealed class JobScheduleController(IJobScheduleService schedules, IJobHistoryService history) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List assigned jobs with their schedule, state and next run")]
    public async Task<ActionResult<JobListResponse>> List(CancellationToken cancellationToken) =>
        Respond(await schedules.ListAsync(cancellationToken));

    [HttpGet("catalog")]
    [EndpointSummary("Every job declared in code, by feature, with whether it is assigned")]
    public async Task<ActionResult<IReadOnlyList<JobFeatureResponse>>> Catalog(CancellationToken cancellationToken) =>
        Respond(await schedules.CatalogAsync(cancellationToken));

    [HttpPost("preview")]
    [EndpointSummary("Check a cron and list its next runs in the jobs' time zone")]
    public async Task<ActionResult<JobSchedulePreviewResponse>> Preview(PreviewJobScheduleRequest request,
        CancellationToken cancellationToken) =>
        Respond(await schedules.PreviewAsync(request, cancellationToken));

    [HttpPost]
    [EndpointSummary("Assign a declared job with a schedule")]
    public async Task<ActionResult<JobResponse>> Assign(AssignJobRequest request, CancellationToken cancellationToken) =>
        Respond(await schedules.AssignAsync(request, cancellationToken));

    [HttpGet("settings")]
    [EndpointSummary("The time zone schedules are read in")]
    public async Task<ActionResult<JobSettingsResponse>> GetSettings(CancellationToken cancellationToken) =>
        Respond(await schedules.GetSettingsAsync(cancellationToken));

    [HttpPut("settings")]
    [EndpointSummary("Change the time zone schedules are read in")]
    public async Task<ActionResult<JobSettingsResponse>> UpdateSettings(UpdateJobSettingsRequest request,
        CancellationToken cancellationToken) =>
        Respond(await schedules.UpdateSettingsAsync(request, cancellationToken));

    [HttpGet("runs")]
    [EndpointSummary("Job runs, newest first")]
    public async Task<ActionResult<PagedResult<JobRunHistoryResponse>>> Runs([FromQuery] HistoryQuery query,
        CancellationToken cancellationToken) =>
        Respond(await history.ListRunsAsync(query.ToFilter(), query.Page, query.PageSize, cancellationToken));

    [HttpGet("changes")]
    [EndpointSummary("Schedule changes, newest first")]
    public async Task<ActionResult<PagedResult<JobChangeHistoryResponse>>> Changes([FromQuery] HistoryQuery query,
        CancellationToken cancellationToken) =>
        Respond(await history.ListChangesAsync(query.ToFilter(), query.Page, query.PageSize, cancellationToken));

    [HttpGet("history/counts")]
    [EndpointSummary("Count runs and schedule changes for the shared filters")]
    public async Task<ActionResult<JobHistoryCountsResponse>> Counts([FromQuery] HistoryQuery query,
        CancellationToken cancellationToken) =>
        Respond(await history.CountsAsync(query.ToFilter(), cancellationToken));

    [HttpGet("runs/export")]
    [EndpointSummary("Download the filtered runs as CSV (up to 10,000 rows)")]
    public async Task<IActionResult> ExportRuns([FromQuery] HistoryQuery query, CancellationToken cancellationToken) =>
        Csv(await history.ExportRunsAsync(query.ToFilter(), cancellationToken), "job-runs");

    [HttpGet("changes/export")]
    [EndpointSummary("Download the filtered schedule changes as CSV (up to 10,000 rows)")]
    public async Task<IActionResult> ExportChanges([FromQuery] HistoryQuery query, CancellationToken cancellationToken) =>
        Csv(await history.ExportChangesAsync(query.ToFilter(), cancellationToken), "job-schedule-changes");

    [HttpGet("{jobKey}")]
    [EndpointSummary("One assigned job with its recent runs")]
    public async Task<ActionResult<JobDetailResponse>> Get(string jobKey, CancellationToken cancellationToken) =>
        Respond(await schedules.GetAsync(jobKey, cancellationToken));

    [HttpPut("{jobKey}")]
    [EndpointSummary("Change a job's schedule, turn it on or off, or set its maximum duration")]
    public async Task<ActionResult<JobResponse>> Update(string jobKey, SaveJobScheduleRequest request,
        CancellationToken cancellationToken) =>
        Respond(await schedules.UpdateAsync(jobKey, request, cancellationToken));

    [HttpPost("{jobKey}/run")]
    [EndpointSummary("Run a job now")]
    public async Task<ActionResult<JobResponse>> RunNow(string jobKey, CancellationToken cancellationToken) =>
        Respond(await schedules.RunNowAsync(jobKey, cancellationToken));

    [HttpDelete("{jobKey}")]
    [EndpointSummary("Un-assign a job: it stops running and leaves the list")]
    public async Task<IActionResult> Unassign(string jobKey, CancellationToken cancellationToken)
    {
        var result = await schedules.UnassignAsync(jobKey, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    /// <summary>History filters from the query string.</summary>
    public sealed record HistoryQuery
    {
        public string? Search { get; init; }
        public string? FeatureKey { get; init; }
        public string? JobKey { get; init; }
        public JobRunResultFilter? Result { get; init; }
        public JobRunTrigger? Trigger { get; init; }
        public JobScheduleChangeKind? Kind { get; init; }
        public DateTime? From { get; init; }
        public DateTime? To { get; init; }
        /// <summary>Comma-separated job keys.</summary>
        public string? JobKeys { get; init; }
        public int Page { get; init; } = 1;
        public int PageSize { get; init; } = 25;

        public JobHistoryFilter ToFilter() => new(Search, FeatureKey, JobKey, Result, Trigger, Kind, ToUtc(From), ToUtc(To),
            JobKeys?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(100).ToList());

        private static DateTime? ToUtc(DateTime? value) => value is { } time
            ? time.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime()
            : null;
    }

    private IActionResult Csv(Result<string> result, string name)
    {
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        // A byte-order mark so spreadsheet apps read the UTF-8 names correctly.
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(result.Value!)).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"{name}-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
