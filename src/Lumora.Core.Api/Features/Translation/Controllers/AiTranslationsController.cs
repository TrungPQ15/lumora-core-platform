using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Features.Translation;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Translation.Controllers;

/// <summary>
/// AI translation of content (2026-11-28, Core docs/ai-translation-plan.md): editors send their texts and get them back
/// in the chosen languages, translated by the tenant's "Content translator" agent. Nothing is saved here.
/// </summary>
[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.AiTranslations)]
public sealed class AiTranslationsController(IContentTranslationService translation, TenantRequestScope scope) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = Permissions.Translation.Use)]
    [EndpointSummary("Translate texts into other languages with the workspace's translation agent")]
    public async Task<ActionResult<ContentTranslationResponse>> Translate(ContentTranslationRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ContentTranslationResponse>(error);
        var result = await translation.TranslateAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ContentTranslationResponse>(result.Error!);
    }
}
