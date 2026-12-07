using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class AgentDeploymentModelEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    public Guid AgentId { get; set; }

    public AgentEntity Agent { get; set; } = null!;
    public Guid AiModelDeploymentId { get; set; }

    public AiModelDeploymentEntity AiModelDeployment { get; set; } = null!;

    public bool IsDefault { get; set; } = false;

    public bool IsEnabled { get; set; } = true;

    public double? Temperature { get; set; }

    public int? MaxTokens { get; set; }
    public JsonDocument? Metadata { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}