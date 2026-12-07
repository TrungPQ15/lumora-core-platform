namespace Lumora.Core.Domain.Entities;

public sealed class AgentFunctionMappingEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string FunctionKey { get; set; } = string.Empty;
    public Guid AgentId { get; set; }
    /// <summary>The agent's model the function uses (2026-11-27); null uses the agent's default model.</summary>
    public Guid? ModelDeploymentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public uint Version { get; set; }
}
