using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AiModelDeploymentErrors
{
    public static readonly AppError DisableBeforeDelete = new(
        "AI_MODEL_DEPLOYMENT_DISABLE_BEFORE_DELETE", "Disable the model registration before deleting it.", ErrorType.Conflict);
    public static readonly AppError InUse = new(
        "AI_MODEL_DEPLOYMENT_IN_USE",
        "This model registration is assigned to an agent or retained in chat/usage history. Keep it disabled instead.",
        ErrorType.Conflict);
    public static readonly AppError NotFound = new(
        "AI_MODEL_DEPLOYMENT_NOT_FOUND",
        "The AI model deployment was not found.",
        ErrorType.NotFound);

    public static readonly AppError DuplicateDeploymentName = new(
        "AI_MODEL_DEPLOYMENT_DUPLICATE_DEPLOYMENT_NAME",
        "A registration with this deployment name already exists in the Lumora catalog.",
        ErrorType.Conflict);
}
