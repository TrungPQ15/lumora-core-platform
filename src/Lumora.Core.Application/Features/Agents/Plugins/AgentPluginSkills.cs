using Lumora.Core.Application.Features.Agents.Sessions;

namespace Lumora.Core.Application.Features.Agents.Plugins;

public static class AgentPluginSkills
{
    /// <summary>The agent's skills plus its plugins' skills; on a name clash the agent's own skill wins (Phase 20).</summary>
    public static IReadOnlyList<AgentSkillDefinition>? Merge(IReadOnlyList<AgentSkillDefinition>? own, IReadOnlyList<AgentSkillDefinition> plugin)
    {
        if (plugin.Count == 0) return own;
        var merged = new List<AgentSkillDefinition>(own ?? []);
        foreach (var skill in plugin)
            if (merged.All(item => item.Name != skill.Name)) merged.Add(skill);
        return merged;
    }
}
