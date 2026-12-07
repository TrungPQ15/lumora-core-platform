namespace Lumora.Core.Domain.Enums;

public enum AgentStatus
{
    Draft = 0,
    Ready = 1,
    Published = 2,
    Archived = 3,
    // Failed and Provisioning are no longer set (agents need no provider provisioning since 2026-11-17); they stay
    // so rows saved before then still read, and saving such an agent makes it Ready.
    Failed = 4,
    Provisioning = 5
}