namespace Lumora.Core.Domain.Constants;

public static class AgentConnectorLimits
{
    // Phase 21: skill packages are plugins too, so a workspace may hold more of them.
    public const int MaxPerTenant = 100;
    public const int MaxPerAgent = 5;
    // Personal plugins a person may have on: a workspace chooses 0 (none) to MaxPersonalOn, DefaultPersonalOn until then.
    public const int DefaultPersonalOn = 5;
    public const int MaxPersonalOn = 10;
    // Servers one chat turn can send (the AI platform refuses more). The agent's own come first; personal plugins take
    // the places left. Plugins with skills only have no server and take none.
    public const int MaxServersPerTurn = 10;
    public const int MaxNameLength = 100;
    public const int MaxLabelLength = 40;
    public const int MaxUrlLength = 500;
    public const int MaxDescriptionLength = 500;
    public const int MaxTokenLength = 4_000;
    public const int MaxAllowedTools = 50;
    public const int MaxToolNameLength = 128;
}

public static class AgentMemoryLimits
{
    public const int MaxPerPersonAndAgent = 30;
    public const int MaxContentLength = 300;
    public const int MaxSavedPerCall = 3;
}
