using Lumora.Core.Application.Features.Agents.Sessions;

namespace Lumora.Core.Application.Features.Agents.Plugins;

// Phase 21: a plugin's skills may be packages imported as they are, so they allow longer descriptions and instructions than
// skills written on an agent (AgentSessionSetupRules).
public static class PluginSkillRules
{
    public static string? Check(IReadOnlyList<AgentSkillDefinition> skills)
    {
        if (skills.Count > AgentSessionSetup.MaxSkills) return $"A plugin can have at most {AgentSessionSetup.MaxSkills} skills.";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in skills)
        {
            if (!AgentSessionSetupRules.IsSkillName(skill.Name))
                return $"Skill name '{skill.Name}' must use lowercase letters, digits and '-' (at most {AgentSkillDefinition.MaxNameLength}).";
            if (!names.Add(skill.Name)) return $"Skill '{skill.Name}' is defined twice.";
            if (string.IsNullOrWhiteSpace(skill.Description) || skill.Description.Length > AgentSkillDefinition.MaxPackageDescriptionLength)
                return $"Skill '{skill.Name}' needs a description of at most {AgentSkillDefinition.MaxPackageDescriptionLength} characters.";
            if (string.IsNullOrWhiteSpace(skill.Content) || skill.Content.Length > AgentSkillDefinition.MaxPackageContentLength)
                return $"Skill '{skill.Name}' needs instructions of at most {AgentSkillDefinition.MaxPackageContentLength} characters.";
            if (skill.License?.Length > AgentSkillDefinition.MaxLicenseLength)
                return $"Skill '{skill.Name}' has a licence name longer than {AgentSkillDefinition.MaxLicenseLength} characters.";
        }
        return null;
    }
}
