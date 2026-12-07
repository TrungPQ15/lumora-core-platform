using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// One definition in a pack version. Kind and ApiName are columns for lookups; the typed body is
// validated by the Application contracts. References to other definitions use API names.
public class OntologyDefinitionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid VersionId { get; set; }
    public OntologyDefinitionKind Kind { get; set; }
    public string ApiName { get; set; } = string.Empty;
    public JsonDocument Body { get; set; } = JsonDocument.Parse("{}");
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public OntologyPackVersionEntity Version { get; set; } = null!;
}
