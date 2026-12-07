using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class TenantAgentSettingsErrors
{
    public static readonly AppError TenantNotFound = new("TENANT_AGENT_SETTINGS_TENANT_NOT_FOUND", "The tenant was not found.", ErrorType.NotFound);
    public static readonly AppError CategoriesRequired = new("TENANT_AGENT_SETTINGS_CATEGORIES_REQUIRED",
        "Send the complete list of categories.", ErrorType.Validation);
    public static readonly AppError TooManyCategories = new("TENANT_AGENT_SETTINGS_TOO_MANY_CATEGORIES",
        "A workspace can have at most 50 agent categories.", ErrorType.Validation);
    public static readonly AppError InvalidCategoryName = new("TENANT_AGENT_SETTINGS_INVALID_CATEGORY_NAME",
        "Category names need 1 to 60 characters.", ErrorType.Validation);
    public static readonly AppError DuplicateCategoryName = new("TENANT_AGENT_SETTINGS_DUPLICATE_CATEGORY_NAME",
        "Each category name can be used once.", ErrorType.Validation);
    public static readonly AppError UnknownCategory = new("TENANT_AGENT_SETTINGS_UNKNOWN_CATEGORY",
        "A category in the list does not belong to this tenant.", ErrorType.Validation);
    public static readonly AppError UnknownFunction = new("TENANT_AGENT_SETTINGS_UNKNOWN_FUNCTION",
        "Choose function tools from the catalog, each once.", ErrorType.Validation);
    public static readonly AppError InvalidPersonalPluginLimit = new AppError("TENANT_AGENT_SETTINGS_INVALID_PERSONAL_PLUGIN_LIMIT",
        $"The personal plugin limit is a number from 0 to {Lumora.Core.Domain.Constants.AgentConnectorLimits.MaxPersonalOn}.",
        ErrorType.Validation).WithValues(("max", Lumora.Core.Domain.Constants.AgentConnectorLimits.MaxPersonalOn));
}
