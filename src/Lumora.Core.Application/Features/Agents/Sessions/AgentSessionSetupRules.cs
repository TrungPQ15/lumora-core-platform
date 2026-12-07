using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// Structural checks of a session setup when an agent is saved. Whether types, properties and links exist in the
// agent's pack is checked when the variables run (and shown in the preview), because a pack can change after saving.
public static partial class AgentSessionSetupRules
{
    public const string InputReferencePrefix = "$input.";

    public static string? Check(AgentSessionSetup? setup)
    {
        if (setup is null) return null;
        if (setup.InputList.Count > AgentSessionSetup.MaxInputs) return $"An agent can have at most {AgentSessionSetup.MaxInputs} inputs.";
        if (setup.VariableList.Count > AgentSessionSetup.MaxVariables) return $"An agent can have at most {AgentSessionSetup.MaxVariables} variables.";
        if (setup.InitialMessage?.Length > AgentSessionSetup.MaxInitialMessageLength)
            return $"The initial message can have at most {AgentSessionSetup.MaxInitialMessageLength} characters.";

        var inputs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in setup.InputList)
        {
            if (!IsName(input.Name)) return $"Input name '{input.Name}' must start with a letter and use letters, digits or '_' (at most 40).";
            if (!inputs.Add(input.Name)) return $"Input '{input.Name}' is defined twice.";
            if (string.IsNullOrWhiteSpace(input.Label) || input.Label.Length > 120) return $"Input '{input.Name}' needs a label of at most 120 characters.";
            if (!Enum.IsDefined(input.Type)) return $"Input '{input.Name}' has an unknown type.";
            if (input.Type == AgentInputType.Object && !IsApiName(input.ObjectType))
                return $"Object input '{input.Name}' must name its object type.";
            if (input.Description?.Length > 500) return $"The description of input '{input.Name}' is too long.";
        }

        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variable in setup.VariableList)
        {
            if (!IsName(variable.Name)) return $"Variable name '{variable.Name}' must start with a letter and use letters, digits or '_' (at most 40).";
            if (inputs.Contains(variable.Name) || !variables.Add(variable.Name)) return $"The name '{variable.Name}' is used twice.";
            if (variable.Description?.Length > 500) return $"The description of variable '{variable.Name}' is too long.";
            if (variable.Limit is < 1 or > AgentVariableDefinition.MaxLimit)
                return $"Variable '{variable.Name}' can read 1 to {AgentVariableDefinition.MaxLimit} objects.";
            if (variable.Properties is { Count: > 40 } || variable.Properties?.Any(property => !IsApiName(property)) == true)
                return $"Variable '{variable.Name}' lists invalid properties.";
            if (variable.IsLinkStep)
            {
                // A link step reads from an earlier variable, so variables run in order.
                if (!variables.Contains(variable.FromVariable!) || variable.FromVariable == variable.Name)
                    return $"Variable '{variable.Name}' must start from an earlier variable.";
                if (!IsApiName(variable.Link)) return $"Variable '{variable.Name}' must name the link to follow.";
                if (variable.ObjectType is not null || variable.Filters is { Count: > 0 } || variable.OrderBy is not null)
                    return $"Variable '{variable.Name}' follows a link, so it takes no object type, filters or order.";
                continue;
            }
            if (!IsApiName(variable.ObjectType)) return $"Variable '{variable.Name}' must name an object type or follow a link.";
            if (variable.Link is not null) return $"Variable '{variable.Name}' names a link without the variable to start from.";
            if (variable.Filters is { Count: > 10 }) return $"Variable '{variable.Name}' can have at most 10 filters.";
            foreach (var filter in variable.Filters ?? [])
            {
                if (!IsApiName(filter.Property) || !Enum.IsDefined(filter.Operator)) return $"Variable '{variable.Name}' has an invalid filter.";
                if (InputReference(filter.Value) is { } name && !inputs.Contains(name))
                    return $"Variable '{variable.Name}' uses the unknown input '{name}'.";
                var needsValue = filter.Operator is not (OntologyFilterOperator.IsNull or OntologyFilterOperator.IsNotNull);
                if (needsValue != filter.Value is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
                    return $"A filter of variable '{variable.Name}' on '{filter.Property}' needs {(needsValue ? "a" : "no")} value.";
            }
            if (variable.OrderBy is { } order && !IsApiName(order.Property)) return $"Variable '{variable.Name}' has an invalid order.";
        }

        if (setup.InputPlaceholder?.Length > AgentSessionSetup.MaxInputPlaceholderLength)
            return $"The message box placeholder can have at most {AgentSessionSetup.MaxInputPlaceholderLength} characters.";
        if (setup.StarterPromptList.Count > AgentSessionSetup.MaxStarterPrompts)
            return $"An agent can have at most {AgentSessionSetup.MaxStarterPrompts} conversation starters.";
        if (setup.StarterPromptList.Any(prompt => string.IsNullOrWhiteSpace(prompt) || prompt.Length > AgentSessionSetup.MaxStarterPromptLength))
            return $"Each conversation starter needs 1 to {AgentSessionSetup.MaxStarterPromptLength} characters.";
        if (setup.ConnectorList.Count > Lumora.Core.Domain.Constants.AgentConnectorLimits.MaxPerAgent)
            return $"An agent can use at most {Lumora.Core.Domain.Constants.AgentConnectorLimits.MaxPerAgent} connectors.";
        if (setup.ConnectorList.Distinct().Count() != setup.ConnectorList.Count || setup.ConnectorList.Contains(Guid.Empty))
            return "Choose each connector once.";
        if (setup.SkillList.Count > AgentSessionSetup.MaxSkills) return $"An agent can have at most {AgentSessionSetup.MaxSkills} skills.";
        var skills = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in setup.SkillList)
        {
            if (!IsSkillName(skill.Name))
                return $"Skill name '{skill.Name}' must use lowercase letters, digits and '-' (at most {AgentSkillDefinition.MaxNameLength}).";
            if (!skills.Add(skill.Name)) return $"Skill '{skill.Name}' is defined twice.";
            if (string.IsNullOrWhiteSpace(skill.Description) || skill.Description.Length > AgentSkillDefinition.MaxDescriptionLength)
                return $"Skill '{skill.Name}' needs a description of at most {AgentSkillDefinition.MaxDescriptionLength} characters saying when to use it.";
            if (string.IsNullOrWhiteSpace(skill.Content) || skill.Content.Length > AgentSkillDefinition.MaxContentLength)
                return $"Skill '{skill.Name}' needs instructions of at most {AgentSkillDefinition.MaxContentLength} characters.";
        }

        if (setup.Output is { } output)
        {
            if (output.Count > AgentSessionSetup.MaxOutputFields) return $"An output can have at most {AgentSessionSetup.MaxOutputFields} fields.";
            if (output.Count > 0 && string.IsNullOrWhiteSpace(setup.InitialMessage))
                return "An agent that ends with an output needs an initial message describing its task.";
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in output)
            {
                if (!IsName(field.Name) || !fields.Add(field.Name)) return $"Output field '{field.Name}' needs a unique name of letters, digits or '_'.";
                if (!Enum.IsDefined(field.Type)) return $"Output field '{field.Name}' has an unknown type.";
                if (field.Description?.Length > 500) return $"The description of output field '{field.Name}' is too long.";
                if (field.Type == AgentOutputType.Enum &&
                    (field.Values is not { Count: >= 1 and <= 20 } || field.Values.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 100) ||
                     field.Values.Distinct(StringComparer.Ordinal).Count() != field.Values.Count))
                    return $"Output field '{field.Name}' needs 1 to 20 distinct values.";
            }
        }

        var scoped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in setup.ObjectScope ?? [])
        {
            if (!IsApiName(entry.ObjectType) || !scoped.Add(entry.ObjectType)) return "The object scope lists an invalid or repeated object type.";
            if (entry.Properties?.Any(property => !IsApiName(property)) == true) return $"The object scope of '{entry.ObjectType}' lists invalid properties.";
        }
        return null;
    }

    // "$input.orderId" -> "orderId"; null for any other value.
    public static string? InputReference(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } text && text.GetString() is { } raw && raw.StartsWith(InputReferencePrefix, StringComparison.Ordinal)
            ? raw[InputReferencePrefix.Length..]
            : null;

    private static bool IsName(string? name) => name is not null && Name().IsMatch(name);

    private static bool IsApiName(string? name) => name is not null && ApiName().IsMatch(name);

    public static bool IsSkillName(string? name) => name is not null && SkillName().IsMatch(name);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,38}[a-z0-9])?$")]
    private static partial Regex SkillName();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,39}$")]
    private static partial Regex Name();

    // Ontology API names (types, properties, links), as authored in packs or uploaded models.
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]{0,99}$")]
    private static partial Regex ApiName();
}
