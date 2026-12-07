namespace Lumora.Core.Domain.Constants;

/// <summary>
/// The categories every tenant starts with, in order. They replace the former fixed agent categories, so the
/// product migrations create the same names for existing tenants and map each agent to its former category.
/// </summary>
public static class TenantAgentCategoryDefaults
{
    public const int MaxNameLength = 60;
    public const int MaxCategories = 50;

    public static readonly IReadOnlyList<string> Names =
    [
        "General assistant",
        "Task assistant",
        "Document assistant",
        "Voice assistant",
        "Automation agent"
    ];
}
