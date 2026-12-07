namespace Lumora.Core.Domain.Enums;

// Ordered by capability: each role includes everything granted by the lower roles.
public enum AgentMemberRole
{
    Use = 1,
    Manage = 2,
    Owner = 3
}
