using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// skills.read_file (Phase 21, P21-D2): a system function offered when one of the agent's skills bundles files. It returns one
// file of a loaded skill package (a reference, a prompt for a sub-task, a script or a template). Like the skill itself, the
// content is the author's material; scripts are run by the model in its code interpreter, never by Lumora.
public sealed class SkillsReadFileFunction(IAgentConnectorRepository connectors) : IOntologyFunction
{
    public const int MaxContentChars = 60_000;

    public string ApiName => OntologyFunctionApiNames.SkillsReadFile;
    public string DisplayName => "Read skill file";
    public bool IsSystem => true;

    public string Description =>
        "Read a file bundled with one of your skills (listed when you load the skill), such as a reference, a sub-task prompt, " +
        "a script or a template. Read only the files the skill's instructions need.";

    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"required":["skill","path"],"properties":{
          "skill":{"type":"string","minLength":1,"maxLength":40},"path":{"type":"string","minLength":1,"maxLength":300}}}
        """;

    public string ParameterSchemaFor(OntologyFunctionContext context)
    {
        var withFiles = context.Skills?.Where(skill => skill.Files is { Count: > 0 }).Select(skill => (JsonNode)skill.Name).ToArray() ?? [];
        if (withFiles.Length == 0) return ParameterSchema;
        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("skill", "path"),
            ["properties"] = new JsonObject
            {
                ["skill"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(withFiles) },
                ["path"] = new JsonObject { ["type"] = "string", ["maxLength"] = 300, ["description"] = "A path the skill lists, for example agents/grader.md." }
            }
        }.ToJsonString();
    }

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Skills?.Any(skill => skill.Files is { Count: > 0 }) == true);

    public string SummarizeInput(JsonElement arguments) =>
        $"{Text(arguments, "skill")}/{Text(arguments, "path")}".Trim('/');

    public async Task<OntologyFunctionResult> ExecuteAsync(OntologyFunctionContext context, JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var name = Text(arguments, "skill");
        var path = Text(arguments, "path").TrimStart('/').Replace('\\', '/');
        var skill = context.Skills?.FirstOrDefault(item => item.Name == name);
        if (skill?.PluginId is not Guid pluginId || skill.Files is not { Count: > 0 } files)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, $"The skill '{name}' has no bundled files.");
        if (!files.Contains(path, StringComparer.Ordinal))
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"'{path}' is not a file of '{name}'. Its files: {string.Join(", ", files.Take(50))}.");
        var file = await connectors.GetSkillFileAsync(context.TenantId, pluginId, name, path, cancellationToken);
        if (file is null) return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, $"'{path}' is no longer available.");
        var content = file.Content.Length <= MaxContentChars ? file.Content
            : file.Content[..MaxContentChars] + "\n[File truncated]";
        return OntologyFunctionResult.Success($"# {name}/{path}\n\n{content}", $"{name}/{path} ({file.Content.Length} characters)");
    }

    private static string Text(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? "" : "";
}
