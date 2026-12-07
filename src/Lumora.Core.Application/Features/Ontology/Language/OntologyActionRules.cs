using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Language;

/// <summary>How action rules refer to parameters and which backing sources accept which edits.</summary>
public static class OntologyActionRules
{
    public const string Today = "$today";
    public const string Now = "$now";

    public static bool IsBuiltIn(string value) => value is Today or Now;

    // The parameter name of a "$name" reference, or null for a literal or a built-in value.
    public static string? ParameterName(string? value) =>
        value is { Length: > 1 } && value[0] == '$' && !IsBuiltIn(value) ? value[1..] : null;

    // The object parameter a ModifyObject or DeleteObject rule acts on: the named one, or the only parameter of the
    // rule's object type.
    public static ActionParameterDefinition? TargetParameter(ActionTypeDefinition action, ActionRuleDefinition rule)
    {
        var parameters = action.Parameters ?? [];
        if (ParameterName(rule.Object) is { } name) return parameters.FirstOrDefault(parameter => parameter.ApiName == name);
        var candidates = parameters.Where(parameter => parameter.ObjectType == rule.ObjectType).Take(2).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    public static (string Parameter, string? Property) SplitCriterion(string parameter)
    {
        var dot = parameter.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? (parameter, null) : (parameter[..dot], parameter[(dot + 1)..]);
    }

    /// <summary>
    /// System sources with a registered writer and the edits it supports. Edits to other System sources are refused at
    /// publish; the writer itself calls the owning application service.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, SystemWriteSupport> SystemWriters =
        new Dictionary<string, SystemWriteSupport>(StringComparer.Ordinal)
        {
            ["threads"] = new([OntologyActionRuleKind.ModifyObject], ["title"])
        };
}

public sealed record SystemWriteSupport(IReadOnlyList<OntologyActionRuleKind> Kinds, IReadOnlyList<string> SourceFields);
