using System.Text;
using System.Text.RegularExpressions;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Language;

/// <summary>
/// Phase 13 (P13-D3): the operational spec generated from an uploaded model and mapping. The pack summary already lists the
/// types and properties for agents; the spec adds what it lacks: names in other languages (so a question in Vietnamese
/// finds segment_revenue_amount), units, source systems, code list labels and the tables each type is read from.
/// It fits OntologyPackContext.MaxSpecLength by dropping detail level by level.
/// </summary>
public static partial class OntologySpecGenerator
{
    public static string Generate(OntologyModel model, OntologyConversionReport? report)
    {
        foreach (var level in new[] { Detail.Full, Detail.NoEnglish, Detail.Minimal })
        {
            var text = Write(model, report, level);
            if (text.Length <= OntologyPackContext.MaxSpecLength) return text;
        }
        var minimal = Write(model, report, Detail.Minimal);
        var cut = minimal.LastIndexOf('\n', OntologyPackContext.MaxSpecLength - 40);
        return minimal[..Math.Max(cut, 0)] + "\n[Generated spec shortened]";
    }

    private enum Detail { Full, NoEnglish, Minimal }

    private static string Write(OntologyModel model, OntologyConversionReport? report, Detail level)
    {
        var text = new StringBuilder();
        var title = report?.OntologyLabel ?? model.Pack.DisplayName;
        text.Append("# ").Append(title);
        if (report?.OntologyVersion is { } version) text.Append(' ').Append(version);
        text.AppendLine().AppendLine("Generated from the uploaded ontology model and mapping. Match the user's words, in any language, to the names " +
            "below; API names are in `code`.");
        var bindings = model.Datasources.ToDictionary(binding => binding.ObjectType, StringComparer.Ordinal);
        var valueTypes = model.ValueTypes.ToDictionary(item => item.ApiName, StringComparer.Ordinal);

        text.AppendLine().AppendLine("## Object types");
        foreach (var type in model.ObjectTypes.OrderBy(type => type.ApiName, StringComparer.Ordinal))
        {
            text.AppendLine().Append("### `").Append(type.ApiName).Append("` ").Append(type.DisplayName);
            AppendLabels(text, type.Labels, type.DisplayName, level);
            text.AppendLine();
            if (bindings.TryGetValue(type.ApiName, out var binding) && binding.SqlSources is { Count: > 0 } sources)
            {
                var tables = sources.SelectMany(source => Tables(source.Query)).Distinct(StringComparer.Ordinal).ToList();
                if (tables.Count > 0) text.Append("Tables: ").AppendJoin(", ", tables).AppendLine(".");
            }
            foreach (var property in type.Properties.Where(property => property.Visibility != OntologyVisibility.Hidden))
            {
                var extras = new List<string>();
                if (property.Unit is { Length: > 0 } unit) extras.Add(unit);
                if (level == Detail.Full && property.SourceSystem is { Length: > 0 } source) extras.Add(source);
                if (property.ValueType is { } valueType && valueTypes.ContainsKey(valueType)) extras.Add($"codes: {valueType}");
                var labels = Labels(property.Labels, property.DisplayName, level);
                if (level == Detail.Minimal && labels.Count == 0 && extras.Count == 0) continue;
                text.Append("- `").Append(property.ApiName).Append('`');
                if (extras.Count > 0) text.Append(" (").AppendJoin(", ", extras).Append(')');
                if (labels.Count > 0) text.Append(": ").AppendJoin(" · ", labels);
                text.AppendLine();
            }
        }

        var codeLists = model.ValueTypes.Where(item => item.Constraints?.AllowedValues is { Count: > 0 }).ToList();
        if (codeLists.Count > 0)
        {
            text.AppendLine().AppendLine("## Code lists");
            foreach (var list in codeLists)
                text.Append("- `").Append(list.ApiName).Append("` ").Append(list.DisplayName).Append(": ")
                    .AppendJoin(", ", list.Constraints!.AllowedValues!).AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    private static void AppendLabels(StringBuilder text, IReadOnlyDictionary<string, string>? labels, string display, Detail level)
    {
        var names = Labels(labels, display, level);
        if (names.Count > 0) text.Append(" (").AppendJoin(" · ", names).Append(')');
    }

    // Names other than the display name; English alternatives are dropped first when the spec is too long.
    private static List<string> Labels(IReadOnlyDictionary<string, string>? labels, string display, Detail level) =>
        (labels ?? new Dictionary<string, string>())
            .Where(pair => pair.Value != display && (level == Detail.Full || pair.Key != "en"))
            .Select(pair => pair.Value).Distinct(StringComparer.Ordinal).ToList();

    // Tables a query reads: schema-qualified FROM/JOIN targets that are not functions, keywords, aliases or CTE names.
    public static IReadOnlyList<string> Tables(string query)
    {
        var ctes = CteName().Matches(query).Select(match => match.Groups[1].Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var aliases = AliasName().Matches(query).Select(match => match.Groups[1].Value.ToLowerInvariant())
            .Where(word => !Keywords.Contains(word)).ToHashSet(StringComparer.Ordinal);
        var tables = new List<string>();
        foreach (Match match in TableReference().Matches(query))
        {
            var name = match.Groups[1].Value.Replace("\"", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
            var rest = query[(match.Index + match.Length)..].TrimStart();
            if (rest.StartsWith('(') || rest.StartsWith(')') || Keywords.Contains(name.ToLowerInvariant())) continue;
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            var prefix = dot < 0 ? null : name[..dot].ToLowerInvariant();
            if (prefix is not null && (prefix.Length <= 2 || ctes.Contains(prefix) || aliases.Contains(prefix))) continue;
            if (prefix is null && (ctes.Contains(name.ToLowerInvariant()) || aliases.Contains(name.ToLowerInvariant()))) continue;
            if (!tables.Contains(name, StringComparer.Ordinal)) tables.Add(name);
        }
        return tables;
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "lateral", "cast", "select", "values", "on", "where", "join", "left", "right", "inner", "outer", "full", "cross", "group", "order",
        "limit", "union", "and", "or", "using", "natural", "with", "as", "unnest", "only"
    };

    [GeneratedRegex(@"(?:\bWITH\s+(?:RECURSIVE\s+)?|,\s*)([A-Za-z_]\w*)\s*(?:\([^)]*\))?\s+AS\s*(?:(?:NOT\s+)?MATERIALIZED\s*)?\(", RegexOptions.IgnoreCase)]
    private static partial Regex CteName();

    [GeneratedRegex(@"(?:\b(?:FROM|JOIN)\s+[\w.""]+|\))\s+(?:AS\s+)?([A-Za-z_]\w*)", RegexOptions.IgnoreCase)]
    private static partial Regex AliasName();

    [GeneratedRegex(@"\b(?:FROM|JOIN)\s+((?:""[^""]+""|[A-Za-z_][\w$]*)(?:\s*\.\s*(?:""[^""]+""|[A-Za-z_][\w$]*))?)", RegexOptions.IgnoreCase)]
    private static partial Regex TableReference();
}
