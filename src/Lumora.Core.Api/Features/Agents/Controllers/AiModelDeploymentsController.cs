using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Ai)]
public sealed class AiModelDeploymentsController(
    IAiModelDeploymentQueryService queryService,
    IAiModelDeploymentCommandService commandService) : ControllerBase
{
    [HttpDelete(ApiRoutes.AiModelDeploymentById)]
    [Authorize(Policy = Permissions.AiModel.Delete)]
    [EndpointSummary("Delete an unused, disabled model catalog registration")]
    [EndpointDescription("Does not delete provider resources. Assigned models and retained chat/usage history block deletion.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await commandService.DeleteAsync(id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AiModelDeployments)]
    [Authorize(Policy = Permissions.AiModel.View)]
    [EndpointSummary("List registered model deployments")]
    [EndpointDescription("Returns Lumora catalog registrations only; it does not query or create Microsoft Foundry provider resources.")]
    public async Task<ActionResult<IReadOnlyList<AiModelDeploymentResponse>>> List(
        [FromQuery] AiModelType? type,
        [FromQuery] bool? enabledOnly,
        [FromQuery] bool? visibleToAdminsOnly,
        CancellationToken cancellationToken)
    {
        var result = await queryService.ListAsync(
            new GetAiModelDeploymentsQuery(
                type,
                enabledOnly,
                visibleToAdminsOnly),
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<AiModelDeploymentResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AiModelDeploymentById)]
    [Authorize(Policy = Permissions.AiModel.View)]
    [EndpointSummary("Get a registered model deployment")]
    [EndpointDescription("Returns catalog metadata only; it does not inspect or invoke the provider deployment.")]
    public async Task<ActionResult<AiModelDeploymentResponse>> GetById(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var result = await queryService.GetByIdAsync(
            new GetAiModelDeploymentByIdQuery(id),
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AiModelDeploymentResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AiModelDeployments)]
    [Authorize(Policy = Permissions.AiModel.Create)]
    [EndpointSummary("Register an existing Microsoft Foundry model deployment")]
    [EndpointDescription(
        "Registers an existing deployment in the Lumora catalog only; no provider resources are created or checked. " +
        "DisplayName, Type, ModelName, and the exact existing DeploymentName are required. Provider is fixed by backend configuration. " +
        "Chat models need input and output prices in USD per million tokens (cached input is optional) and may set a reasoning effort. " +
        "Metadata is optional. Provider endpoint/API key come from backend MicrosoftFoundry configuration/Key Vault, not this request.")]
    public async Task<ActionResult<AiModelDeploymentResponse>> Create(
        [FromBody] CreateAiModelDeploymentRequest request,
        CancellationToken cancellationToken)
    {
        var result = await commandService.CreateAsync(
            new CreateAiModelDeploymentCommand(
                DisplayName: request.DisplayName,
                Type: request.Type,
                ModelName: request.ModelName,
                DeploymentName: request.DeploymentName,
                IsDefault: request.IsDefault,
                IsEnabled: request.IsEnabled,
                IsVisibleToAdmins: request.IsVisibleToAdmins,
                Metadata: request.Metadata,
                ReasoningEffort: request.ReasoningEffort,
                InputUsdPerMillionTokens: request.InputUsdPerMillionTokens,
                CachedInputUsdPerMillionTokens: request.CachedInputUsdPerMillionTokens,
                OutputUsdPerMillionTokens: request.OutputUsdPerMillionTokens,
                CacheWriteUsdPerMillionTokens: request.CacheWriteUsdPerMillionTokens,
                AudioInputUsdPerMillionTokens: request.AudioInputUsdPerMillionTokens,
                AudioOutputUsdPerMillionTokens: request.AudioOutputUsdPerMillionTokens),
            cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { id = result.Value!.Id }, result.Value)
            : this.ToErrorResult<AiModelDeploymentResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AiModelDeploymentById)]
    [Authorize(Policy = Permissions.AiModel.Update)]
    [EndpointSummary("Update model deployment catalog metadata")]
    [EndpointDescription(
        "Updates only the Lumora catalog registration; it does not create or alter Microsoft Foundry resources. " +
        "DisplayName, Type, ModelName, and the exact existing DeploymentName are required. Provider is fixed by backend configuration. " +
        "Metadata is optional. Enablement remains a separate status action. " +
        "Provider endpoint/API key remain in backend MicrosoftFoundry configuration/Key Vault.")]
    public async Task<ActionResult<AiModelDeploymentResponse>> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateAiModelDeploymentRequest request,
        CancellationToken cancellationToken)
    {
        var result = await commandService.UpdateAsync(
            new UpdateAiModelDeploymentCommand(
                Id: id,
                DisplayName: request.DisplayName,
                Type: request.Type,
                ModelName: request.ModelName,
                DeploymentName: request.DeploymentName,
                IsDefault: request.IsDefault,
                IsVisibleToAdmins: request.IsVisibleToAdmins,
                Metadata: request.Metadata,
                ReasoningEffort: request.ReasoningEffort,
                InputUsdPerMillionTokens: request.InputUsdPerMillionTokens,
                CachedInputUsdPerMillionTokens: request.CachedInputUsdPerMillionTokens,
                OutputUsdPerMillionTokens: request.OutputUsdPerMillionTokens,
                CacheWriteUsdPerMillionTokens: request.CacheWriteUsdPerMillionTokens,
                AudioInputUsdPerMillionTokens: request.AudioInputUsdPerMillionTokens,
                AudioOutputUsdPerMillionTokens: request.AudioOutputUsdPerMillionTokens),
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AiModelDeploymentResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AiModelDeploymentEnable)]
    [Authorize(Policy = Permissions.AiModel.Enable)]
    [EndpointSummary("Enable a registered model deployment")]
    [EndpointDescription("Changes the catalog registration's enabled status only; it does not change the Foundry deployment or provider resources.")]
    public async Task<ActionResult<AiModelDeploymentResponse>> Enable(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var result = await commandService.EnableAsync(
            new EnableAiModelDeploymentCommand(id),
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AiModelDeploymentResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AiModelDeploymentDisable)]
    [Authorize(Policy = Permissions.AiModel.Disable)]
    [EndpointSummary("Disable a registered model deployment")]
    [EndpointDescription("Changes the catalog registration's enabled status only; it does not change the Foundry deployment or provider resources.")]
    public async Task<ActionResult<AiModelDeploymentResponse>> Disable(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        var result = await commandService.DisableAsync(
            new DisableAiModelDeploymentCommand(id),
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AiModelDeploymentResponse>(result.Error!);
    }
}
