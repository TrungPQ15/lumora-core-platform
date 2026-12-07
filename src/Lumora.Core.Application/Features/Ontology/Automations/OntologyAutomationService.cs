using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Automations;

// Runs an agent for an automation (Phase 16); implemented by the agent runtime so the ontology does not depend on it.
// The result is a short, safe summary for the automation run.
public interface IOntologyAgentRunner
{
    Task<Common.Result<string>> RunAsync(Guid tenantId, Guid principalUserId, Guid agentId,
        IReadOnlyDictionary<string, global::System.Text.Json.JsonElement> inputs, CancellationToken cancellationToken);

    // Sends an event into an open session the automation's principal started with the agent; null sessionId: the newest.
    Task<Common.Result<string>> SendEventAsync(Guid tenantId, Guid principalUserId, Guid agentId, Guid? sessionId, string text,
        CancellationToken cancellationToken);
}

public sealed record AutomationRunResponse(
    Guid Id, string Automation, string? DisplayName, OntologyAutomationTriggerKind TriggerKind, OntologyAutomationEffectKind EffectKind,
    OntologyAutomationRunStatus Status, string? ObjectType, string? ObjectKey, DateTime? ScheduledFor, int Attempts, int Depth,
    DateTime CreatedAt, DateTime? StartedAt, DateTime? CompletedAt, Guid? ResultLogId, int? ResponseStatus, string? ErrorCode, string? ErrorMessage);

public sealed record AutomationSummaryResponse(string ApiName, string DisplayName, string? Description, OntologyAutomationTriggerKind TriggerKind,
    string? Cron, DateTime? NextRunAt, OntologyAutomationEffectKind EffectKind, bool Enabled);

public sealed record AutomationRunsResponse(IReadOnlyList<AutomationSummaryResponse> Automations, IReadOnlyList<AutomationRunResponse> Runs,
    Guid? NextBefore, bool CanRun);

public interface IOntologyAutomationService
{
    // Worker: adds the runs schedules made due; returns how many.
    Task<int> ScheduleDueAsync(DateTime now, CancellationToken cancellationToken);

    // Worker: claims and runs one due run; false when none was due.
    Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken);

    // A pack's automations and their run log (workspace Viewer).
    Task<Result<AutomationRunsResponse>> ListAsync(Guid tenantId, Guid userId, Guid packId, Guid? before, CancellationToken cancellationToken);

    // Queues a scheduled automation now (workspace Owner), for trying it out.
    Task<Result<AutomationRunResponse>> RunNowAsync(Guid tenantId, Guid userId, Guid packId, string automation, CancellationToken cancellationToken);
}

/// <summary>
/// Runs pack automations (P8-D5) in the API's worker. Each run works for the person who published the version (the
/// delegated principal, P8-D3): before it runs, their tenant membership, permissions and Editor role on the workspace are
/// read again, and the automation must still be enabled in the latest published version. Webhook failures are retried
/// with backoff; a refused action or a lost principal ends the run.
/// </summary>
public sealed class OntologyAutomationService(
    IOntologyAutomationRepository runs,
    IOntologyPackRepository packs,
    IOntologyIntegrationRepository integrations,
    IOntologyActionService actions,
    IOntologyActionNotifier notifier,
    IOntologyObjectService objects,
    IOntologyAccessService workspaceAccess,
    IDelegatedPrincipalService principals,
    IOntologySecretProtector secrets,
    IOntologyOutboundSender outbound,
    ILogger<OntologyAutomationService> logger,
    TimeProvider? clock = null,
    IOntologyAgentRunner? agentRunner = null) : IOntologyAutomationService
{
    public const int MaxAttempts = 5;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public static class Codes
    {
        public const string AccessRevoked = "AccessRevoked";
        public const string AutomationRemoved = "AutomationRemoved";
        public const string ActionFailed = "ActionFailed";
        public const string ObjectNotFound = "ObjectNotFound";
        public const string WebhookMissing = "WebhookMissing";
        public const string WebhookRefused = "WebhookRefused";
        public const string WebhookFailed = "WebhookFailed";
        public const string Unexpected = "Unexpected";
    }

    public async Task<int> ScheduleDueAsync(DateTime now, CancellationToken cancellationToken)
    {
        var added = 0;
        foreach (var (pack, version) in await runs.ListAutomatedVersionsAsync(cancellationToken))
        {
            if (version.PublishedByUserId is not { } principal || version.PublishedAt is not { } publishedAt) continue;
            var model = OntologyModelCodec.FromVersion(pack, version);
            foreach (var automation in model.AutomationList.Where(item => item.Enabled && item.Trigger?.Kind == OntologyAutomationTriggerKind.Schedule))
            {
                var schedule = CronSchedule.TryParse(automation.Trigger.Cron, out _);
                if (schedule is null) continue;
                var last = await runs.LastScheduledForAsync(pack.Id, automation.ApiName, cancellationToken) ?? publishedAt;
                // Missed times are not replayed one by one: only the latest due time runs.
                DateTime? due = null;
                for (var next = schedule.Next(last); next is { } time && time <= now; next = schedule.Next(time)) due = time;
                if (due is null) continue;
                var run = new OntologyAutomationRunEntity
                {
                    TenantId = pack.TenantId,
                    PackId = pack.Id,
                    VersionId = version.Id,
                    AutomationApiName = automation.ApiName,
                    TriggerKind = OntologyAutomationTriggerKind.Schedule,
                    EffectKind = automation.Effect.Kind,
                    PrincipalUserId = principal,
                    ScheduledFor = due,
                    NextAttemptAt = now,
                    CreatedAt = now
                };
                if (await runs.TryAddScheduledAsync(run, cancellationToken)) added++;
            }
        }
        return added;
    }

    public async Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var run = await runs.ClaimNextAsync(owner, now, Lease, cancellationToken);
        if (run is null) return false;
        try
        {
            await RunAsync(run, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Automation run failed. RunId={RunId}, ErrorType={ErrorType}", run.Id, exception.GetType().Name);
            Retry(run, Codes.Unexpected, "Something went wrong; the run will be retried.");
        }
        run.LeaseOwner = null;
        run.LeaseExpiresAt = null;
        await runs.SaveChangesAsync(CancellationToken.None);
        if (run.Status == OntologyAutomationRunStatus.Failed) await NotifyFailureAsync(run);
        return true;
    }

    // A run that ends Failed tells the workspace Owners once (P9-D3); a notification problem never fails the run.
    private async Task NotifyFailureAsync(OntologyAutomationRunEntity run)
    {
        try
        {
            if (await packs.GetAsync(run.TenantId, run.PackId, CancellationToken.None) is not { } pack) return;
            await notifier.AutomationNotifyAsync(pack, [OntologyRole.Owner], $"Automation failed: {run.AutomationApiName}",
                $"{run.AutomationApiName} failed in {pack.DisplayName}: {run.ErrorMessage ?? run.ErrorCode}. See the pack's Automations tab.",
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Automation failure notice failed. RunId={RunId}, ErrorType={ErrorType}", run.Id, exception.GetType().Name);
        }
    }

    private async Task RunAsync(OntologyAutomationRunEntity run, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(run.TenantId, run.PackId, cancellationToken);
        var latest = pack is null || pack.ArchivedAt is not null ? null : await packs.GetLatestPublishedAsync(run.TenantId, run.PackId, cancellationToken);
        var model = latest is null ? null : OntologyModelCodec.FromVersion(pack!, latest);
        var automation = model?.AutomationList.FirstOrDefault(item => item.ApiName == run.AutomationApiName && item.Enabled);
        if (automation is null)
        {
            Finish(run, OntologyAutomationRunStatus.Skipped, Codes.AutomationRemoved, "The automation is no longer enabled in the latest published version.");
            return;
        }
        // The delegated principal is checked again before every run.
        if (!await principals.CanContinueAsync(run.TenantId, run.PrincipalUserId, [], cancellationToken) ||
            await workspaceAccess.AuthorizeAsync(pack!, run.PrincipalUserId, OntologyAccessRequirement.Edit,
                cancellationToken) is not null)
        {
            Finish(run, OntologyAutomationRunStatus.Skipped, Codes.AccessRevoked,
                "The person who published this automation no longer has Editor access to the ontology.");
            return;
        }
        var scope = new OntologyObjectScope(run.TenantId, pack!.Id, latest!.Id, model!);
        ObjectRowResponse? subject = null;
        if (run.ObjectType is not null && run.ObjectKey is not null)
        {
            subject = await ReadObjectAsync(scope, run, model!, cancellationToken);
            if (subject is null && automation.Effect.Kind == OntologyAutomationEffectKind.RunAction)
            {
                Finish(run, OntologyAutomationRunStatus.Failed, Codes.ObjectNotFound, $"{run.ObjectType} '{run.ObjectKey}' is gone or not visible.");
                return;
            }
        }
        switch (automation.Effect.Kind)
        {
            case OntologyAutomationEffectKind.RunAction:
                await RunActionAsync(run, automation, subject, cancellationToken);
                break;
            case OntologyAutomationEffectKind.Notify:
                var message = (automation.Effect.Message ?? "").Replace("{object}", subject?.Title ?? subject?.PrimaryKey ?? automation.DisplayName,
                    StringComparison.Ordinal);
                var notified = await notifier.AutomationNotifyAsync(pack, automation.Effect.NotifyRoles ?? [], automation.DisplayName, message, cancellationToken);
                Finish(run, OntologyAutomationRunStatus.Succeeded, null, $"{notified} people notified.");
                break;
            case OntologyAutomationEffectKind.Webhook:
                await CallWebhookAsync(run, pack, automation, subject, cancellationToken);
                break;
            case OntologyAutomationEffectKind.RunAgent:
                await RunAgentAsync(run, automation, subject, cancellationToken);
                break;
            case OntologyAutomationEffectKind.SendSessionEvent:
                await SendSessionEventAsync(run, automation, subject, cancellationToken);
                break;
        }
    }

    // Phase 16: starts a session of the agent for the automation's principal, with inputs taken from the trigger.
    private async Task RunAgentAsync(OntologyAutomationRunEntity run, AutomationDefinition automation, ObjectRowResponse? subject,
        CancellationToken cancellationToken)
    {
        if (agentRunner is null || !Guid.TryParse(automation.Effect.Agent, out var agentId))
        {
            Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, "Agents cannot run from automations here.");
            return;
        }
        var inputs = ResolveParameters(automation.Effect.Parameters, subject)
            .Where(item => item.Value is not null)
            .ToDictionary(item => item.Key, item => JsonSerializer.SerializeToElement(item.Value), StringComparer.Ordinal);
        var result = await agentRunner.RunAsync(run.TenantId, run.PrincipalUserId, agentId, inputs, cancellationToken);
        if (result.IsSuccess) Finish(run, OntologyAutomationRunStatus.Succeeded, null, result.Value);
        else Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, result.Error!.Message);
    }

    // Phase 16: the event reaches an open session the automation started; the agent continues from it.
    private async Task SendSessionEventAsync(OntologyAutomationRunEntity run, AutomationDefinition automation, ObjectRowResponse? subject,
        CancellationToken cancellationToken)
    {
        if (agentRunner is null || !Guid.TryParse(automation.Effect.Agent, out var agentId))
        {
            Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, "Agents cannot receive events from automations here.");
            return;
        }
        Guid? sessionId = null;
        if (!string.IsNullOrWhiteSpace(automation.Effect.Session))
        {
            var resolved = ResolveParameters(new Dictionary<string, string> { ["session"] = automation.Effect.Session }, subject)["session"];
            if (resolved is null || !Guid.TryParse(resolved.ToString(), out var parsed))
            {
                Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, "The automation did not name a valid session.");
                return;
            }
            sessionId = parsed;
        }
        var text = (automation.Effect.Message ?? "").Replace("{object}", subject?.Title ?? subject?.PrimaryKey ?? automation.DisplayName,
            StringComparison.Ordinal);
        var result = await agentRunner.SendEventAsync(run.TenantId, run.PrincipalUserId, agentId, sessionId, text, cancellationToken);
        if (result.IsSuccess) Finish(run, OntologyAutomationRunStatus.Succeeded, null, result.Value);
        else Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, result.Error!.Message);
    }

    private JsonObject ResolveParameters(IReadOnlyDictionary<string, string>? values, ObjectRowResponse? subject)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var parameters = new JsonObject();
        foreach (var (name, raw) in values ?? new Dictionary<string, string>())
            parameters[name] = raw switch
            {
                "$object" => subject?.PrimaryKey,
                "$today" => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "$now" => now.ToString("O", CultureInfo.InvariantCulture),
                _ when raw.StartsWith("$object.", StringComparison.Ordinal) =>
                    subject is not null && subject.Properties.TryGetProperty(raw["$object.".Length..], out var value) ? JsonNode.Parse(value.GetRawText()) : null,
                _ => raw
            };
        return parameters;
    }

    // The triggering object as the principal sees it (their object security policies apply).
    private async Task<ObjectRowResponse?> ReadObjectAsync(OntologyObjectScope scope, OntologyAutomationRunEntity run, OntologyModel model,
        CancellationToken cancellationToken)
    {
        var type = model.ObjectTypes.FirstOrDefault(item => item.ApiName == run.ObjectType);
        if (type is null) return null;
        var found = await objects.QueryInScopeAsync(scope, run.PrincipalUserId, new ObjectQueryRequest(type.ApiName,
            [new ObjectFilterRequest(type.PrimaryKeyProperty, OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement(run.ObjectKey))],
            Limit: 1), 1, cancellationToken);
        return found.IsSuccess ? found.Value!.Objects.FirstOrDefault() : null;
    }

    private async Task RunActionAsync(OntologyAutomationRunEntity run, AutomationDefinition automation, ObjectRowResponse? subject,
        CancellationToken cancellationToken)
    {
        var parameters = ResolveParameters(automation.Effect.Parameters, subject);
        var result = await actions.ApplyForAutomationAsync(run.TenantId, run.PrincipalUserId, run.PackId, automation.ApiName,
            automation.Effect.ActionType!, new ApplyActionRequest(JsonSerializer.SerializeToElement(parameters)), run.Depth, cancellationToken);
        if (result.IsSuccess)
        {
            run.ResultLogId = result.Value!.LogEntryId;
            Finish(run, OntologyAutomationRunStatus.Succeeded, null, result.Value.Summary);
        }
        else if (result.Error == OntologyActionErrors.Conflict) Retry(run, Codes.ActionFailed, result.Error.Message);
        else Finish(run, OntologyAutomationRunStatus.Failed, Codes.ActionFailed, result.Error!.Message);
    }

    private async Task CallWebhookAsync(OntologyAutomationRunEntity run, OntologyPackEntity pack, AutomationDefinition automation,
        ObjectRowResponse? subject, CancellationToken cancellationToken)
    {
        var webhook = await integrations.GetWebhookByNameAsync(run.TenantId, automation.Effect.Webhook ?? "", cancellationToken);
        if (webhook is null || webhook.DisabledAt is not null)
        {
            Finish(run, OntologyAutomationRunStatus.Failed, Codes.WebhookMissing, $"No enabled webhook named '{automation.Effect.Webhook}' is registered.");
            return;
        }
        // The allow-list is checked on every call: removing a host stops its webhooks at once.
        if (await OntologyOutboundPolicy.CheckAsync(integrations, run.TenantId, webhook.Url, cancellationToken) is { } refused)
        {
            Finish(run, OntologyAutomationRunStatus.Failed, Codes.WebhookRefused, refused.Message);
            return;
        }
        var secret = secrets.Unprotect(webhook.ProtectedSecret);
        if (secret is null)
        {
            Finish(run, OntologyAutomationRunStatus.Failed, Codes.WebhookRefused, "The webhook's signing secret cannot be read; create the webhook again.");
            return;
        }
        var body = JsonSerializer.Serialize(new
        {
            id = run.Id,
            automation = automation.ApiName,
            pack = new { id = pack.Id, apiName = pack.ApiName },
            trigger = run.TriggerKind.ToString(),
            scheduledFor = run.ScheduledFor,
            actionLogId = run.TriggerLogId,
            @object = subject is null ? null : new { type = run.ObjectType, key = subject.PrimaryKey, title = subject.Title, properties = subject.Properties },
            sentAt = _clock.GetUtcNow().UtcDateTime
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var headers = new Dictionary<string, string>
        {
            ["X-Lumora-Delivery"] = run.Id.ToString(),
            ["X-Lumora-Timestamp"] = timestamp,
            ["X-Lumora-Signature"] = Sign(secret, timestamp, body)
        };
        var response = await outbound.SendAsync(new OutboundRequest(HttpMethod.Post, new Uri(webhook.Url), headers, body, 4096), cancellationToken);
        run.ResponseStatus = response.StatusCode;
        if (response.StatusCode is >= 200 and < 300) Finish(run, OntologyAutomationRunStatus.Succeeded, null, $"Delivered ({response.StatusCode}).");
        else Retry(run, Codes.WebhookFailed, response.StatusCode is { } status ? $"The webhook answered {status}." : $"The webhook could not be reached ({response.ErrorCode}).");
    }

    // "t={timestamp},v1={hex HMAC-SHA256 of '{timestamp}.{body}'}", as receivers verify it.
    public static string Sign(string secret, string timestamp, string body) =>
        $"t={timestamp},v1={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}")))}";

    private void Finish(OntologyAutomationRunEntity run, OntologyAutomationRunStatus status, string? code, string? message)
    {
        run.Status = status;
        run.ErrorCode = code;
        run.ErrorMessage = message is null ? null : message.Length <= 1000 ? message : message[..999] + "…";
        run.CompletedAt = _clock.GetUtcNow().UtcDateTime;
    }

    // Exponential backoff (1, 2, 4, 8 minutes), then Failed.
    private void Retry(OntologyAutomationRunEntity run, string code, string message)
    {
        if (run.Attempts >= MaxAttempts)
        {
            Finish(run, OntologyAutomationRunStatus.Failed, code, message);
            return;
        }
        run.Status = OntologyAutomationRunStatus.Queued;
        run.ErrorCode = code;
        run.ErrorMessage = message;
        run.NextAttemptAt = _clock.GetUtcNow().UtcDateTime.AddMinutes(Math.Pow(2, run.Attempts - 1));
    }

    public async Task<Result<AutomationRunsResponse>> ListAsync(Guid tenantId, Guid userId, Guid packId, Guid? before,
        CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null || await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
            return Result<AutomationRunsResponse>.Failure(OntologyErrors.PackNotFound);
        var latest = await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        var model = latest is null ? null : OntologyModelCodec.FromVersion(pack, latest);
        var now = _clock.GetUtcNow().UtcDateTime;
        var summaries = new List<AutomationSummaryResponse>();
        foreach (var item in model?.AutomationList ?? [])
        {
            DateTime? next = null;
            if (item.Enabled && item.Trigger?.Kind == OntologyAutomationTriggerKind.Schedule && CronSchedule.TryParse(item.Trigger.Cron, out _) is { } schedule)
                next = schedule.Next(now);
            summaries.Add(new(item.ApiName, item.DisplayName, item.Description, item.Trigger?.Kind ?? default, item.Trigger?.Cron, next,
                item.Effect?.Kind ?? default, item.Enabled));
        }
        const int pageSize = 50;
        var page = await runs.ListAsync(tenantId, packId, before, pageSize + 1, cancellationToken);
        var names = (model?.AutomationList ?? []).ToDictionary(item => item.ApiName, item => item.DisplayName, StringComparer.Ordinal);
        var canRun = pack.ArchivedAt is null &&
            await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Manage, cancellationToken) is null;
        return Result<AutomationRunsResponse>.Success(new(summaries,
            page.Take(pageSize).Select(run => Map(run, names.GetValueOrDefault(run.AutomationApiName))).ToArray(),
            page.Count > pageSize ? page[pageSize - 1].Id : null, canRun));
    }

    public async Task<Result<AutomationRunResponse>> RunNowAsync(Guid tenantId, Guid userId, Guid packId, string automation,
        CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null || await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.View, cancellationToken) is not null)
            return Result<AutomationRunResponse>.Failure(OntologyErrors.PackNotFound);
        if (pack.ArchivedAt is not null) return Result<AutomationRunResponse>.Failure(OntologyErrors.PackArchived);
        if (await workspaceAccess.AuthorizeAsync(pack, userId, OntologyAccessRequirement.Manage, cancellationToken) is { } denied)
            return Result<AutomationRunResponse>.Failure(denied);
        var latest = await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        var definition = latest is null ? null : OntologyModelCodec.FromVersion(pack, latest).AutomationList.FirstOrDefault(item => item.ApiName == automation);
        if (definition is null) return Result<AutomationRunResponse>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_AUTOMATION_NOT_FOUND", $"'{automation}' is not an automation of the published version.", ("automation", automation)));
        if (definition.Trigger.Kind != OntologyAutomationTriggerKind.Schedule)
            return Result<AutomationRunResponse>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_AUTOMATION_NOT_SCHEDULED", "Only scheduled automations can be run now; the others start from their object or action."));
        var now = _clock.GetUtcNow().UtcDateTime;
        // A manual run works for the Owner who asked, re-checked like any other run.
        var run = new OntologyAutomationRunEntity
        {
            TenantId = tenantId,
            PackId = packId,
            VersionId = latest!.Id,
            AutomationApiName = automation,
            TriggerKind = OntologyAutomationTriggerKind.Schedule,
            EffectKind = definition.Effect.Kind,
            PrincipalUserId = userId,
            NextAttemptAt = now,
            CreatedAt = now
        };
        runs.Add(run);
        await runs.SaveChangesAsync(cancellationToken);
        return Result<AutomationRunResponse>.Success(Map(run, definition.DisplayName));
    }

    private static AutomationRunResponse Map(OntologyAutomationRunEntity run, string? displayName) => new(run.Id, run.AutomationApiName, displayName,
        run.TriggerKind, run.EffectKind, run.Status, run.ObjectType, run.ObjectKey, run.ScheduledFor, run.Attempts, run.Depth, run.CreatedAt,
        run.StartedAt, run.CompletedAt, run.ResultLogId, run.ResponseStatus, run.ErrorCode, run.ErrorMessage);
}
