using System.Text;
using System.Text.Json;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// Packs live in workspaces; the Application services check the caller's workspace role on every action
// (Viewer reads, Editor changes drafts, Owner publishes and archives).
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyPacksController(
    IOntologyPackQueryService queries,
    IOntologyPackCommandService commands,
    IOntologyPackPurgeService purge,
    TenantRequestScope scope,
    IOntologyLumoraDefaultService lumoraDefaults) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List the ontology packs the caller can see (their own, shared with them, or all for CAN_MANAGE_ONTOLOGY)")]
    public async Task<ActionResult<IReadOnlyList<OntologyPackResponse>>> List(CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<OntologyPackResponse>>(error);
        var result = await queries.ListAsync(tenantId, userId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<OntologyPackResponse>>(result.Error!);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.Ontology.Create)]
    [EndpointSummary("Create a pack with an empty draft version (the caller owns it)")]
    public async Task<ActionResult<OntologyPackResponse>> Create(
        [FromBody] CreateOntologyPackRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackResponse>(error);
        var result = await commands.CreateAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { packId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<OntologyPackResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackById)]
    public async Task<ActionResult<OntologyPackResponse>> Get(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackResponse>(error);
        var result = await queries.GetAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackById)]
    public async Task<ActionResult<OntologyPackResponse>> Update(
        Guid packId, [FromBody] UpdateOntologyPackRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackResponse>(error);
        var result = await commands.UpdateAsync(tenantId, userId, packId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackLumoraDefault)]
    [EndpointSummary("Compare a Lumora pack with its default: what was customized and whether Lumora has an update")]
    public async Task<ActionResult<LumoraDefaultStatusResponse>> LumoraDefault(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<LumoraDefaultStatusResponse>(error);
        var result = await lumoraDefaults.StatusAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<LumoraDefaultStatusResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackLumoraDefaultApply)]
    [EndpointSummary("Merge Lumora's new default into a draft, keeping the pack's own changes")]
    public async Task<ActionResult<LumoraDefaultApplyResponse>> ApplyLumoraDefault(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<LumoraDefaultApplyResponse>(error);
        var result = await lumoraDefaults.ApplyUpdateAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<LumoraDefaultApplyResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackLumoraDefaultRestore)]
    [EndpointSummary("Restore one item, or the whole pack, to Lumora's default in a draft")]
    public async Task<ActionResult<LumoraDefaultApplyResponse>> RestoreLumoraDefault(
        Guid packId, [FromBody] RestoreLumoraDefaultRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<LumoraDefaultApplyResponse>(error);
        var result = await lumoraDefaults.RestoreAsync(tenantId, userId, packId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<LumoraDefaultApplyResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackAgents)]
    [EndpointSummary("List the agents that read this pack (as their main pack or an extra pack)")]
    public async Task<ActionResult<IReadOnlyList<OntologyPackAgentResponse>>> Agents(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<OntologyPackAgentResponse>>(error);
        var result = await queries.ListAgentsAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<OntologyPackAgentResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackArchive)]
    public async Task<IActionResult> Archive(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await commands.ArchiveAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackPurge)]
    [EndpointSummary("Delete an archived pack's data (sources, objects, edits, proposals); definitions and the action log stay")]
    public async Task<ActionResult<OntologyPackPurgeResponse>> Purge(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackPurgeResponse>(error);
        var result = await purge.PurgeDataAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackPurgeResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackVersions)]
    [EndpointSummary("Start a draft version as a copy of the latest version")]
    public async Task<ActionResult<OntologyPackVersionResponse>> CreateDraft(Guid packId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await commands.CreateDraftAsync(tenantId, userId, packId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackVersion)]
    public async Task<ActionResult<OntologyPackVersionResponse>> GetVersion(
        Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await queries.GetVersionAsync(tenantId, userId, packId, versionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackVersion)]
    [EndpointSummary("Update a draft's operational spec and notes")]
    public async Task<ActionResult<OntologyPackVersionResponse>> UpdateDraft(
        Guid packId, Guid versionId, [FromBody] UpdateOntologyVersionRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await commands.UpdateDraftAsync(tenantId, userId, packId, versionId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackVersion)]
    [EndpointSummary("Discard a draft version")]
    public async Task<IActionResult> DiscardDraft(Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await commands.DiscardDraftAsync(tenantId, userId, packId, versionId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPut(ApiRoutes.OntologyPackDefinition)]
    [EndpointSummary("Create or replace a definition in a draft; a different API name in the body renames it")]
    public async Task<ActionResult<OntologyPackVersionResponse>> UpsertDefinition(
        Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName, [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await commands.UpsertDefinitionAsync(tenantId, userId, packId, versionId, kind, apiName, body, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.OntologyPackDefinition)]
    public async Task<ActionResult<OntologyPackVersionResponse>> DeleteDefinition(
        Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await commands.DeleteDefinitionAsync(tenantId, userId, packId, versionId, kind, apiName, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackVersionValidate)]
    [EndpointSummary("Validate a version, including references between definitions")]
    public async Task<ActionResult<OntologyValidationResponse>> Validate(
        Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyValidationResponse>(error);
        var result = await queries.ValidateAsync(tenantId, userId, packId, versionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyValidationResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackVersionPublish)]
    [EndpointSummary("Publish a draft; refused while validation errors remain")]
    public async Task<ActionResult<OntologyPackVersionResponse>> Publish(
        Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<OntologyPackVersionResponse>(error);
        var result = await commands.PublishAsync(tenantId, userId, packId, versionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<OntologyPackVersionResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackVersionExport)]
    [EndpointSummary("Download a version as a lumora.ontology/v1 file")]
    public async Task<IActionResult> Export(Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult(error);
        var result = await queries.ExportAsync(tenantId, userId, packId, versionId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        var pack = await queries.GetAsync(tenantId, userId, packId, cancellationToken);
        var number = pack.Value?.Versions.FirstOrDefault(version => version.Id == versionId)?.Number ?? 0;
        return File(Encoding.UTF8.GetBytes(result.Value!), "application/json", $"{pack.Value?.ApiName}.v{number}.ontology.json");
    }
}

[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class OntologyImportController(
    IOntologyPackQueryService queries,
    IOntologyPackCommandService commands,
    TenantRequestScope scope) : ControllerBase
{
    // Two files of at most 2 MiB each, plus JSON framing.
    private const long MaxImportRequestBytes = 5 * 1024 * 1024;

    [HttpPost(ApiRoutes.OntologyImport)]
    [RequestSizeLimit(MaxImportRequestBytes)]
    [EndpointSummary("Import an ontology file (and optional mapping file) as a new draft version")]
    public async Task<ActionResult<ImportOntologyResponse>> Import(
        [FromBody] ImportOntologyRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ImportOntologyResponse>(error);
        var result = await commands.ImportAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ImportOntologyResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologySelectablePacks)]
    [EndpointSummary("Packs with a published version that the caller may select for an agent")]
    public async Task<ActionResult<IReadOnlyList<SelectableOntologyPackResponse>>> Selectable(CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<SelectableOntologyPackResponse>>(error);
        var result = await queries.ListSelectableAsync(tenantId, userId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<SelectableOntologyPackResponse>>(result.Error!);
    }
}
