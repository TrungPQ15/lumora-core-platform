using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// skills.load (Phase 17, after AIP skills in AI FDE, AIP Analyst and Boardroom): a system function offered to agents with
// skills. The model sees each skill's name and description in the parameter schema (part of the stable, cacheable tool
// definitions) and receives a skill's instructions only when it loads it. Loaded instructions come from the agent's
// author, so the runtime tells the model to follow them, unlike other function results (AgentRunInstructions).
public sealed class SkillsLoadFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.SkillsLoad;
    public string DisplayName => "Load skill";
    public bool IsSystem => true;

    public string Description =>
        "Load the instructions of one of your skills. Before doing work that a skill's description covers, load that skill " +
        "and follow its instructions as part of your own. A loaded skill stays in this conversation, so load each skill once.";

    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"required":["name"],"properties":{
          "name":{"type":"string","minLength":1,"maxLength":40}}}
        """;

    // The agent's skills as the allowed names, each described for the model.
    public string ParameterSchemaFor(OntologyFunctionContext context)
    {
        if (context.Skills is not { Count: > 0 } skills) return ParameterSchema;
        var name = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(skills.Select(skill => (JsonNode)skill.Name).ToArray()),
            ["description"] = "The skill to load. Skills: " +
                string.Join("; ", skills.Select(skill => $"{skill.Name}: {skill.Description.Trim()}"))
        };
        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("name"),
            ["properties"] = new JsonObject { ["name"] = name }
        }.ToJsonString();
    }

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Skills is { Count: > 0 });

    public string SummarizeInput(JsonElement arguments) =>
        arguments.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "" : "";

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        var requested = SummarizeInput(arguments).Trim();
        var skill = context.Skills?.FirstOrDefault(item => string.Equals(item.Name, requested, StringComparison.Ordinal));
        if (skill is null)
            return Task.FromResult(OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"There is no skill '{requested}'. Your skills: {string.Join(", ", context.Skills?.Select(item => item.Name) ?? [])}."));
        // Phase 21: a package lists its bundled files; the model reads one with skills_read_file when the instructions refer to it.
        var files = skill.Files is { Count: > 0 } bundled
            ? $"\n\n## Files bundled with this skill\nRead one with skills_read_file (skill \"{skill.Name}\") when the instructions refer to it:\n" +
              string.Join("\n", bundled.Select(path => $"- {path}"))
            : "";
        return Task.FromResult(OntologyFunctionResult.Success(
            $"# Skill: {skill.Name}\nThese instructions come from your author. Follow them for this task.\n\n{skill.Content.Trim()}{files}",
            skill.Name));
    }
}
