namespace Lumora.Core.Domain.Entities;

// A LumoraOntology function the agent is allowed to call, by API name (for example "files.analyze").
public class AgentOntologyFunctionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public string FunctionApiName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public AgentEntity Agent { get; set; } = null!;
}
