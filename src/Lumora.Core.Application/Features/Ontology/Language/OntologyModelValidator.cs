using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Language;

public enum OntologyIssueSeverity
{
    Error = 1,
    Warning = 2
}

// Path uses API names, for example "objectTypes.project.properties.budget", so the UI can point at the item.
public sealed record OntologyIssue(OntologyIssueSeverity Severity, string Code, string Path, string Message);

// One pack version in memory: what validation, export and the runtime context work on.
public sealed record OntologyModel(
    OntologyPackHeader Pack,
    string? OperationalSpec,
    IReadOnlyList<ValueTypeDefinition> ValueTypes,
    IReadOnlyList<ObjectTypeDefinition> ObjectTypes,
    IReadOnlyList<LinkTypeDefinition> LinkTypes,
    IReadOnlyList<ActionTypeDefinition> ActionTypes,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<DatasourceBindingDefinition> Datasources,
    IReadOnlyList<InterfaceDefinition>? Interfaces = null,
    IReadOnlyList<AutomationDefinition>? Automations = null,
    // Phase 23: the packs this version imports (API names); null or empty when none, so older hashes stay the same.
    IReadOnlyList<string>? Imports = null)
{
    public IReadOnlyList<string> ImportList => Imports ?? [];

    // Phase 8 kinds are optional so versions without them keep their content hash.
    public IReadOnlyList<InterfaceDefinition> InterfaceList => Interfaces ?? [];
    public IReadOnlyList<AutomationDefinition> AutomationList => Automations ?? [];

    public int DefinitionCount => ValueTypes.Count + ObjectTypes.Count + LinkTypes.Count + ActionTypes.Count +
        Functions.Count + Datasources.Count + InterfaceList.Count + AutomationList.Count;

    // Object types that implement the interface (empty when the name is not an interface).
    public IReadOnlyList<ObjectTypeDefinition> Implementers(string interfaceName) =>
        InterfaceList.Any(item => item.ApiName == interfaceName)
            ? ObjectTypes.Where(type => (type.Implements ?? []).Contains(interfaceName)).ToArray()
            : [];
}

public static class OntologyIssueCodes
{
    public const string Required = "Required";
    public const string InvalidName = "InvalidName";
    public const string TooLong = "TooLong";
    public const string TooMany = "TooMany";
    public const string Duplicate = "Duplicate";
    public const string UnknownReference = "UnknownReference";
    public const string InvalidType = "InvalidType";
    public const string InvalidConstraint = "InvalidConstraint";
    public const string InvalidKey = "InvalidKey";
    public const string NameConflict = "NameConflict";
    public const string UnknownImplementation = "UnknownImplementation";
    public const string UnknownSystemSource = "UnknownSystemSource";
    public const string MissingDatasource = "MissingDatasource";
    public const string NotYetSupported = "NotYetSupported";
    public const string NotWritable = "NotWritable";
    public const string NotTraversable = "NotTraversable";
}

public static class OntologyLimits
{
    public const int MaxDefinitions = 300;
    public const int MaxProperties = 200;
    public const int MaxParameters = 50;
    public const int MaxRules = 50;
    public const int MaxAllowedValues = 200;
    public const int MaxGroups = 20;
    public const int MaxNameLength = 100;
    public const int MaxDisplayNameLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxOperationalSpecLength = 50_000;
    public const int MaxPatternLength = 500;
    public const int MaxSourceLength = 300;
    public const int MaxSqlSources = 50;
    public const int MaxSqlQueryLength = 50_000;
    public const int MaxLabels = 10;
    public const int MaxFileBytes = 2 * 1024 * 1024;
}

// System sources and the fields their adapters expose (Phase 4). Each adapter returns only rows the caller may see.
public static class OntologySystemSources
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Fields =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["agents"] = ["id", "name", "description", "category", "status", "visibility", "createdAt"],
            ["threads"] = ["id", "title", "agentId", "status", "createdAt", "updatedAt"],
            ["messages"] = ["id", "threadId", "role", "content", "createdAt"],
            ["files"] = ["id", "threadId", "fileName", "contentType", "sizeBytes", "createdAt"],
            ["knowledgeFiles"] = ["id", "agentId", "fileName", "status", "createdAt"],
            ["runs"] = ["id", "agentId", "threadId", "status", "modelCallCount", "inputTokenCount", "outputTokenCount", "startedAt", "completedAt"]
        };

    public static readonly IReadOnlySet<string> All = Fields.Keys.ToHashSet(StringComparer.Ordinal);
}

public static partial class OntologyModelValidator
{
    // Phase 13 (P13-D1): names as the uploaded model writes them (BikeModel, frame_size); camelCase stays valid.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,99}$")]
    public static partial Regex TypeName();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,99}$")]
    public static partial Regex PackName();

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+$")]
    public static partial Regex FunctionName();

    // Every check, including references between definitions: used by validate and publish.
    public static IReadOnlyList<OntologyIssue> Validate(OntologyModel model, IReadOnlySet<string> implementationKeys) =>
        [.. ValidateStructure(model), .. ValidateReferences(model, implementationKeys)];

    // Names, shapes, limits and duplicates: what every stored draft must satisfy.
    public static IReadOnlyList<OntologyIssue> ValidateStructure(OntologyModel model)
    {
        var issues = new List<OntologyIssue>();
        ValidatePack(model, issues);
        foreach (var item in model.ValueTypes) issues.AddRange(ValidateShape(item));
        foreach (var item in model.ObjectTypes) issues.AddRange(ValidateShape(item));
        foreach (var item in model.LinkTypes) issues.AddRange(ValidateShape(item));
        foreach (var item in model.ActionTypes) issues.AddRange(ValidateShape(item));
        foreach (var item in model.Functions) issues.AddRange(ValidateShape(item));
        foreach (var item in model.Datasources) issues.AddRange(ValidateShape(item));
        foreach (var item in model.InterfaceList) issues.AddRange(ValidateShape(item));
        foreach (var item in model.AutomationList) issues.AddRange(ValidateShape(item));
        Duplicates(model.ValueTypes.Select(item => item.ApiName), "valueTypes", issues);
        Duplicates(model.ObjectTypes.Select(item => item.ApiName), "objectTypes", issues);
        Duplicates(model.LinkTypes.Select(item => item.ApiName), "linkTypes", issues);
        Duplicates(model.ActionTypes.Select(item => item.ApiName), "actionTypes", issues);
        Duplicates(model.Functions.Select(item => item.ApiName), "functions", issues);
        Duplicates(model.Datasources.Select(item => item.ObjectType), "datasources", issues);
        Duplicates(model.InterfaceList.Select(item => item.ApiName), "interfaces", issues);
        Duplicates(model.AutomationList.Select(item => item.ApiName), "automations", issues);
        // An object parameter or query names a type or an interface, so the two share one namespace.
        foreach (var item in model.InterfaceList.Where(item => model.ObjectTypes.Any(type => type.ApiName == item.ApiName)))
            issues.Add(Error(OntologyIssueCodes.NameConflict, $"interfaces.{item.ApiName}", $"'{item.ApiName}' is already an object type."));
        return issues;
    }

    // References between definitions and to registered implementations: reported on drafts, enforced on publish.
    public static IReadOnlyList<OntologyIssue> ValidateReferences(OntologyModel model, IReadOnlySet<string> implementationKeys)
    {
        var issues = new List<OntologyIssue>();
        ValidateReferences(model, implementationKeys, issues);
        return issues;
    }

    // Checks that need only the definition itself: run on every save of a draft.
    public static IReadOnlyList<OntologyIssue> ValidateShape(object body) => body switch
    {
        ValueTypeDefinition item => ValueType(item),
        ObjectTypeDefinition item => ObjectType(item),
        LinkTypeDefinition item => LinkType(item),
        ActionTypeDefinition item => ActionType(item),
        FunctionDefinition item => Function(item),
        DatasourceBindingDefinition item => Datasource(item),
        InterfaceDefinition item => Interface(item),
        AutomationDefinition item => Automation(item),
        _ => [new(OntologyIssueSeverity.Error, OntologyIssueCodes.InvalidType, "", "Unknown definition kind.")]
    };

    private static void ValidatePack(OntologyModel model, List<OntologyIssue> issues)
    {
        Name(model.Pack.ApiName, PackName(), "pack.apiName", issues);
        Text(model.Pack.DisplayName, "pack.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(model.Pack.Description, "pack.description", OntologyLimits.MaxDescriptionLength, false, issues);
        Groups(model.Pack.Groups, "pack.groups", issues);
        if (model.OperationalSpec?.Length > OntologyLimits.MaxOperationalSpecLength)
            issues.Add(Error(OntologyIssueCodes.TooLong, "operationalSpec",
                $"The operational spec is longer than {OntologyLimits.MaxOperationalSpecLength} characters."));
        if (model.DefinitionCount > OntologyLimits.MaxDefinitions)
            issues.Add(Error(OntologyIssueCodes.TooMany, "pack",
                $"A version can hold at most {OntologyLimits.MaxDefinitions} definitions."));
    }

    private static List<OntologyIssue> ValueType(ValueTypeDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"valueTypes.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        if (!Enum.IsDefined(item.BaseType) || item.BaseType is OntologyBaseType.ObjectReference)
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.baseType", "A value type wraps a scalar base type."));
        var constraints = item.Constraints;
        if (constraints is null) return issues;
        var cpath = $"{path}.constraints";
        var numeric = item.BaseType is OntologyBaseType.Integer or OntologyBaseType.Long or OntologyBaseType.Decimal;
        if (constraints.Pattern is { } pattern)
        {
            if (item.BaseType != OntologyBaseType.String)
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.pattern", "Only string value types can have a pattern."));
            else if (pattern.Length > OntologyLimits.MaxPatternLength || !IsValidPattern(pattern))
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.pattern", "The pattern is not a valid regular expression."));
        }
        if ((constraints.Minimum is not null || constraints.Maximum is not null) && !numeric)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.minimum", "Only numeric value types can have a range."));
        if (constraints.Minimum > constraints.Maximum)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.minimum", "The minimum is greater than the maximum."));
        if ((constraints.MinLength is not null || constraints.MaxLength is not null) && item.BaseType != OntologyBaseType.String)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.minLength", "Only string value types can have a length."));
        if (constraints.MinLength < 0 || constraints.MaxLength < 1 || constraints.MinLength > constraints.MaxLength)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.minLength", "The length range is not valid."));
        if (constraints.Scale is not null && (item.BaseType != OntologyBaseType.Decimal || constraints.Scale is < 0 or > 18))
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.scale", "Only decimal value types can have a scale (0 to 18)."));
        if (constraints.AllowedValues is { } allowed)
        {
            if (allowed.Count is 0 or > OntologyLimits.MaxAllowedValues)
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{cpath}.allowedValues",
                    $"Allowed values need 1 to {OntologyLimits.MaxAllowedValues} entries."));
            else if (allowed.Distinct(StringComparer.Ordinal).Count() != allowed.Count)
                issues.Add(Error(OntologyIssueCodes.Duplicate, $"{cpath}.allowedValues", "Allowed values must be distinct."));
        }
        return issues;
    }

    private static List<OntologyIssue> ObjectType(ObjectTypeDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"objectTypes.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.PluralDisplayName, $"{path}.pluralDisplayName", OntologyLimits.MaxDisplayNameLength, false, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        Text(item.Icon, $"{path}.icon", 64, false, issues);
        Groups(item.Groups, $"{path}.groups", issues);
        var properties = item.Properties ?? [];
        if (properties.Count == 0)
            issues.Add(Error(OntologyIssueCodes.Required, $"{path}.properties", "An object type needs at least one property."));
        if (properties.Count > OntologyLimits.MaxProperties)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.properties",
                $"An object type can have at most {OntologyLimits.MaxProperties} properties."));
        foreach (var property in properties)
        {
            var ppath = $"{path}.properties.{property.ApiName}";
            Name(property.ApiName, TypeName(), $"{ppath}.apiName", issues);
            Text(property.DisplayName, $"{ppath}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
            Text(property.Description, $"{ppath}.description", OntologyLimits.MaxDescriptionLength, false, issues);
            OneType(property.BaseType, property.ValueType, null, $"{ppath}", issues);
            Labels(property.Labels, $"{ppath}.labels", issues);
            Text(property.Unit, $"{ppath}.unit", 100, false, issues);
            Text(property.SourceSystem, $"{ppath}.sourceSystem", 200, false, issues);
        }
        Labels(item.Labels, $"{path}.labels", issues);
        Duplicates(properties.Select(property => property.ApiName), $"{path}.properties", issues);

        var key = properties.FirstOrDefault(property => property.ApiName == item.PrimaryKeyProperty);
        if (key is null)
            issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.primaryKeyProperty",
                $"The primary key '{item.PrimaryKeyProperty}' is not a property of this type."));
        else if (key.IsArray || !key.IsRequired ||
                 key.BaseType is not (null or OntologyBaseType.String or OntologyBaseType.Integer or OntologyBaseType.Long))
            issues.Add(Error(OntologyIssueCodes.InvalidKey, $"{path}.primaryKeyProperty",
                "The primary key must be a required, single string or integer property."));
        if (properties.All(property => property.ApiName != item.TitleProperty))
            issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.titleProperty",
                $"The title property '{item.TitleProperty}' is not a property of this type."));
        if (item.Security is { } security) Security(item, properties, security, $"{path}.security", issues);
        return issues;
    }

    // Shape of an object security policy; value types of row conditions are checked with the references.
    private static void Security(ObjectTypeDefinition item, IReadOnlyList<PropertyDefinition> properties,
        ObjectSecurityDefinition security, string path, List<OntologyIssue> issues)
    {
        var names = properties.Select(property => property.ApiName).ToHashSet(StringComparer.Ordinal);
        var rows = security.Rows ?? [];
        if (rows.Count > OntologyObjectSecurity.MaxRowConditions)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.rows",
                $"A policy can have at most {OntologyObjectSecurity.MaxRowConditions} row conditions."));
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var rpath = $"{path}.rows[{index}]";
            if (row is null || string.IsNullOrWhiteSpace(row.Property))
            {
                issues.Add(Error(OntologyIssueCodes.Required, rpath, "A row condition needs a property."));
                continue;
            }
            if (!names.Contains(row.Property))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.property",
                    $"'{row.Property}' is not a property of this type."));
            if (!Enum.IsDefined(row.Operator))
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{rpath}.operator", "Unknown operator."));
            foreach (var value in OntologyObjectSecurity.CallerValues(row.Value).Where(value => !OntologyCallerValues.IsKnown(value)))
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{rpath}.value",
                    $"'{value}' is not a caller value; use {OntologyCallerValues.UserId} or {OntologyCallerValues.UserEmail}."));
        }
        Roles(security.AllRowsRoles, $"{path}.allRowsRoles", issues);

        var groups = security.RestrictedProperties ?? [];
        if (groups.Count > OntologyObjectSecurity.MaxRestrictedGroups)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.restrictedProperties",
                $"A policy can have at most {OntologyObjectSecurity.MaxRestrictedGroups} restricted property groups."));
        var restricted = new List<string>();
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            var gpath = $"{path}.restrictedProperties[{index}]";
            if (group?.Properties is not { Count: > 0 })
                issues.Add(Error(OntologyIssueCodes.Required, $"{gpath}.properties", "Name the properties to restrict."));
            foreach (var property in group?.Properties ?? [])
            {
                if (!names.Contains(property))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{gpath}.properties", $"'{property}' is not a property of this type."));
                else if (property == item.PrimaryKeyProperty || property == item.TitleProperty)
                    issues.Add(Error(OntologyIssueCodes.InvalidKey, $"{gpath}.properties",
                        $"'{property}' identifies each object (primary key or title) and cannot be restricted."));
                restricted.Add(property);
            }
            if (group?.VisibleTo is not { Count: > 0 })
                issues.Add(Error(OntologyIssueCodes.Required, $"{gpath}.visibleTo", "Name the workspace roles that may see these properties."));
            Roles(group?.VisibleTo, $"{gpath}.visibleTo", issues);
        }
        // A property in two groups would have two answers to who may see it.
        foreach (var name in restricted.GroupBy(name => name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
            issues.Add(Error(OntologyIssueCodes.Duplicate, $"{path}.restrictedProperties.{name}",
                $"'{name}' is restricted in more than one group; list it once with every role that may see it."));
    }

    private static void Roles(IReadOnlyList<OntologyRole>? roles, string path, List<OntologyIssue> issues)
    {
        foreach (var role in roles ?? [])
            if (!Enum.IsDefined(role))
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, path, "Unknown workspace role."));
    }

    private static List<OntologyIssue> LinkType(LinkTypeDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"linkTypes.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        if (!Enum.IsDefined(item.Cardinality))
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.cardinality", "Unknown cardinality."));
        foreach (var (side, name) in new[] { (item.Source, "source"), (item.Target, "target") })
        {
            if (side is null)
            {
                issues.Add(Error(OntologyIssueCodes.Required, $"{path}.{name}", "Both link sides are required."));
                continue;
            }
            Name(side.ObjectType, TypeName(), $"{path}.{name}.objectType", issues);
            Name(side.ApiName, TypeName(), $"{path}.{name}.apiName", issues);
            Text(side.DisplayName, $"{path}.{name}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        }
        if (item.Source is not null && item.Target is not null && item.Source.ObjectType == item.Target.ObjectType &&
            item.Source.ApiName == item.Target.ApiName)
            issues.Add(Error(OntologyIssueCodes.NameConflict, $"{path}.target.apiName",
                "A self-link needs a different name on each side."));
        return issues;
    }

    private static List<OntologyIssue> ActionType(ActionTypeDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"actionTypes.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        if (!Enum.IsDefined(item.Confirmation))
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.confirmation", "Unknown confirmation mode."));
        var parameters = item.Parameters ?? [];
        if (parameters.Count > OntologyLimits.MaxParameters)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.parameters", $"At most {OntologyLimits.MaxParameters} parameters."));
        foreach (var parameter in parameters)
        {
            var ppath = $"{path}.parameters.{parameter.ApiName}";
            Name(parameter.ApiName, TypeName(), $"{ppath}.apiName", issues);
            Text(parameter.DisplayName, $"{ppath}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
            OneType(parameter.BaseType, parameter.ValueType, parameter.ObjectType, ppath, issues);
            if (parameter.AllowedValues?.Count > OntologyLimits.MaxAllowedValues)
                issues.Add(Error(OntologyIssueCodes.TooMany, $"{ppath}.allowedValues", "Too many allowed values."));
        }
        Duplicates(parameters.Select(parameter => parameter.ApiName), $"{path}.parameters", issues);
        var rules = item.Rules ?? [];
        if (rules.Count == 0)
            issues.Add(Error(OntologyIssueCodes.Required, $"{path}.rules", "An action type needs at least one rule."));
        if (rules.Count > OntologyLimits.MaxRules)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.rules", $"At most {OntologyLimits.MaxRules} rules."));
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            var rpath = $"{path}.rules[{index}]";
            var needsObject = rule.Kind is OntologyActionRuleKind.CreateObject or OntologyActionRuleKind.ModifyObject
                or OntologyActionRuleKind.DeleteObject;
            var needsLink = rule.Kind is OntologyActionRuleKind.AddLink or OntologyActionRuleKind.RemoveLink;
            if (!Enum.IsDefined(rule.Kind))
                issues.Add(Error(OntologyIssueCodes.InvalidType, $"{rpath}.kind", "Unknown rule kind."));
            if (needsObject && string.IsNullOrWhiteSpace(rule.ObjectType))
                issues.Add(Error(OntologyIssueCodes.Required, $"{rpath}.objectType", "This rule needs an object type."));
            if (needsLink && string.IsNullOrWhiteSpace(rule.LinkType))
                issues.Add(Error(OntologyIssueCodes.Required, $"{rpath}.linkType", "This rule needs a link type."));
            if (rule.Kind == OntologyActionRuleKind.CallFunction && string.IsNullOrWhiteSpace(rule.Function))
                issues.Add(Error(OntologyIssueCodes.Required, $"{rpath}.function", "This rule needs a function."));
            foreach (var value in rule.Values ?? new Dictionary<string, string>())
            {
                if (value.Value.StartsWith('$') && !OntologyActionRules.IsBuiltIn(value.Value) &&
                    parameters.All(parameter => $"${parameter.ApiName}" != value.Value))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.values.{value.Key}",
                        $"The parameter '{value.Value[1..]}' is not defined."));
            }
            foreach (var (field, reference) in new[] { ("object", rule.Object), ("from", rule.From), ("to", rule.To) })
            {
                if (reference is null) continue;
                var name = OntologyActionRules.ParameterName(reference);
                if (name is null || parameters.All(parameter => parameter.ApiName != name))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.{field}",
                        $"'{reference}' must name a parameter as \"$parameterApiName\"."));
            }
            if (needsLink && (rule.From is null || rule.To is null))
                issues.Add(Error(OntologyIssueCodes.Required, $"{rpath}.from",
                    "A link rule names the objects it connects in \"from\" (source side) and \"to\" (target side)."));
        }
        foreach (var criterion in item.SubmissionCriteria ?? [])
        {
            var (name, _) = OntologyActionRules.SplitCriterion(criterion.Parameter);
            if (parameters.All(parameter => parameter.ApiName != name))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.submissionCriteria.{criterion.Parameter}",
                    $"The parameter '{name}' is not defined."));
            if (!Enum.IsDefined(criterion.Operator))
                issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.submissionCriteria.{criterion.Parameter}.operator", "Unknown operator."));
            Text(criterion.Message, $"{path}.submissionCriteria.{criterion.Parameter}.message", 500, true, issues);
        }
        return issues;
    }

    // Whether a rule's edits can be carried out: the object type is bound, writeback is enabled, and its backing source
    // accepts this kind of edit (File: modify only; System: a registered writer; Native: everything). A rule on an
    // interface is checked for every implementing type; a CallFunction rule as a modify of the properties it sets; a
    // many-to-many link rule as a create or delete of a join object.
    private static void ActionRuleReferences(OntologyModel model, IReadOnlyDictionary<string, ObjectTypeDefinition> objectTypes,
        ActionTypeDefinition action, ActionRuleDefinition rule, string rpath, List<OntologyIssue> issues)
    {
        var kind = rule.Kind;
        string? editedType = rule.ObjectType;
        IReadOnlyList<string> editedProperties = [.. (rule.Values ?? new Dictionary<string, string>()).Keys];
        if (rule.Kind == OntologyActionRuleKind.CallFunction)
        {
            var function = model.Functions.FirstOrDefault(item => item.ApiName == rule.Function);
            if (function is null) return;
            if (!OntologyRuleFunctions.All.TryGetValue(function.ImplementationKey, out var implementation))
            {
                issues.Add(Error(OntologyIssueCodes.UnknownImplementation, $"{rpath}.function",
                    $"'{function.ImplementationKey}' cannot run as an action rule. Rule functions: {string.Join(", ", OntologyRuleFunctions.Keys.Order())}."));
                return;
            }
            var parameter = OntologyActionRules.ParameterName(rule.Object) is { } name
                ? (action.Parameters ?? []).FirstOrDefault(item => item.ApiName == name)
                : null;
            if (parameter?.ObjectType is null || !objectTypes.TryGetValue(parameter.ObjectType, out var subject))
            {
                issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.object",
                    "Name the object parameter the function acts on in \"object\" (an object type, not an interface)."));
                return;
            }
            var arguments = rule.Values ?? new Dictionary<string, string>();
            foreach (var argument in implementation.Arguments.Where(item => item.Required && !arguments.ContainsKey(item.Name)))
                issues.Add(Error(OntologyIssueCodes.Required, $"{rpath}.values.{argument.Name}", $"{implementation.Key} needs '{argument.Name}': {argument.Description}"));
            foreach (var key in arguments.Keys.Where(key => implementation.Arguments.All(item => item.Name != key)))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.values.{key}",
                    $"{implementation.Key} takes {string.Join(", ", implementation.Arguments.Select(item => item.Name))}."));
            if (implementation.Check(subject, model, arguments) is { } problem)
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{rpath}.values", problem));
            editedType = subject.ApiName;
            editedProperties = [.. arguments.Where(pair => pair.Key is "property" or "to").Select(pair => pair.Value)];
            kind = OntologyActionRuleKind.ModifyObject;
        }
        else if (rule.Kind is OntologyActionRuleKind.AddLink or OntologyActionRuleKind.RemoveLink)
        {
            var link = model.LinkTypes.FirstOrDefault(item => item.ApiName == rule.LinkType);
            if (link is null) return;
            foreach (var (field, reference, side) in new[] { ("from", rule.From, link.Source.ObjectType), ("to", rule.To, link.Target.ObjectType) })
            {
                var parameter = (action.Parameters ?? []).FirstOrDefault(item => item.ApiName == OntologyActionRules.ParameterName(reference));
                if (parameter is not null && parameter.ObjectType != side)
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.{field}",
                        $"'{reference}' must be a parameter of type '{side}'."));
            }
            if (link.Cardinality == OntologyLinkCardinality.ManyToMany)
            {
                // A many-to-many link edit creates or deletes the join object that pairs the two keys.
                if (link.Through is not { } through)
                {
                    issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.linkType",
                        "A many-to-many link needs a join type (through) to be edited."));
                    return;
                }
                editedType = through.ObjectType;
                editedProperties = [through.SourceKeyProperty, through.TargetKeyProperty];
                kind = rule.Kind == OntologyActionRuleKind.AddLink ? OntologyActionRuleKind.CreateObject : OntologyActionRuleKind.DeleteObject;
                if (model.Datasources.FirstOrDefault(item => item.ObjectType == editedType)?.Kind is not (null or OntologyBackingSourceKind.Native))
                {
                    issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.linkType",
                        $"The join type '{editedType}' must be stored in Lumora (a Native binding) for its links to be edited."));
                    return;
                }
            }
            else
            {
                if (link.ForeignKeyProperty is null)
                {
                    issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.linkType",
                        "A link without a foreign key property cannot be edited."));
                    return;
                }
                // A link edit sets the foreign key on the target object.
                editedType = link.Target.ObjectType;
                editedProperties = [link.ForeignKeyProperty];
                kind = OntologyActionRuleKind.ModifyObject;
            }
        }
        else if (rule.Kind is OntologyActionRuleKind.ModifyObject or OntologyActionRuleKind.DeleteObject &&
                 OntologyActionRules.TargetParameter(action, rule) is null)
            issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.object",
                $"Name the '{editedType}' parameter this rule acts on in \"object\"."));

        if (editedType is null) return;
        var types = objectTypes.TryGetValue(editedType, out var single) ? [single] : model.Implementers(editedType);
        foreach (var type in types)
            EditableChecks(model, kind, rule, type, editedProperties, rpath, issues);
    }

    private static void EditableChecks(OntologyModel model, OntologyActionRuleKind kind, ActionRuleDefinition rule, ObjectTypeDefinition type,
        IReadOnlyList<string> editedProperties, string rpath, List<OntologyIssue> issues)
    {
        var editedType = type.ApiName;
        if (kind == OntologyActionRuleKind.ModifyObject && editedProperties.Contains(type.PrimaryKeyProperty))
            issues.Add(Error(OntologyIssueCodes.InvalidKey, $"{rpath}.values.{type.PrimaryKeyProperty}",
                "A primary key cannot be changed."));
        if (rule.Kind is OntologyActionRuleKind.ModifyObject or OntologyActionRuleKind.CreateObject)
            foreach (var (key, raw) in rule.Values ?? new Dictionary<string, string>())
            {
                var property = (type.Properties ?? []).FirstOrDefault(item => item.ApiName == key);
                if (property is null || raw.StartsWith('$')) continue;
                if (!Engine.OntologyValues.TryConvert(raw, Engine.OntologyValues.BaseTypeOf(property, model), property.IsArray, out var converted, out var error))
                    issues.Add(Error(OntologyIssueCodes.InvalidType, $"{rpath}.values.{key}", error ?? $"'{raw}' does not fit '{key}'."));
                else if (converted is not null && model.ValueTypes.FirstOrDefault(item => item.ApiName == property.ValueType) is { } valueType &&
                         Engine.OntologyValues.CheckConstraints(converted, valueType) is { } violation)
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{rpath}.values.{key}", violation));
            }
        if (!type.WritebackEnabled)
        {
            issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.objectType",
                $"'{editedType}' does not allow writeback; set writebackEnabled on the object type."));
            return;
        }
        var binding = model.Datasources.FirstOrDefault(item => item.ObjectType == editedType);
        switch (binding?.Kind)
        {
            case null:
                issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.objectType", $"'{editedType}' has no datasource binding."));
                break;
            case OntologyBackingSourceKind.File when kind is OntologyActionRuleKind.CreateObject or OntologyActionRuleKind.DeleteObject:
                issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.kind",
                    $"'{editedType}' comes from a file: its rows can be modified but not created or deleted. Change the file instead."));
                break;
            case OntologyBackingSourceKind.System:
                var mapped = (binding.Mappings ?? []).Where(item => editedProperties.Contains(item.Property)).Select(item => item.SourceField);
                if (!OntologyActionRules.SystemWriters.TryGetValue(binding.Source, out var writer) || !writer.Kinds.Contains(kind) ||
                    mapped.Any(field => !writer.SourceFields.Contains(field)))
                    issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.kind",
                        $"The system source '{binding.Source}' does not accept this edit." +
                        (OntologyActionRules.SystemWriters.TryGetValue(binding.Source, out var known)
                            ? $" It accepts {string.Join(", ", known.Kinds)} of {string.Join(", ", known.SourceFields)}."
                            : " No system source accepts edits except: " + string.Join(", ", OntologyActionRules.SystemWriters.Keys) + ".")));
                break;
            case OntologyBackingSourceKind.External:
                issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.objectType",
                    $"'{editedType}' is read from a connector; change it in the external system (or with a webhook automation)."));
                break;
            case OntologyBackingSourceKind.Sql:
                issues.Add(Error(OntologyIssueCodes.NotWritable, $"{rpath}.objectType",
                    $"'{editedType}' is read from a database, which ontology actions never change."));
                break;
        }
    }

    private static List<OntologyIssue> Interface(InterfaceDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"interfaces.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        Text(item.Icon, $"{path}.icon", 64, false, issues);
        var properties = item.Properties ?? [];
        if (properties.Count == 0)
            issues.Add(Error(OntologyIssueCodes.Required, $"{path}.properties", "An interface needs at least one property."));
        if (properties.Count > OntologyLimits.MaxProperties)
            issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.properties", $"At most {OntologyLimits.MaxProperties} properties."));
        foreach (var property in properties)
        {
            var ppath = $"{path}.properties.{property.ApiName}";
            Name(property.ApiName, TypeName(), $"{ppath}.apiName", issues);
            Text(property.DisplayName, $"{ppath}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
            Text(property.Description, $"{ppath}.description", OntologyLimits.MaxDescriptionLength, false, issues);
            OneType(property.BaseType, property.ValueType, null, ppath, issues);
        }
        Duplicates(properties.Select(property => property.ApiName), $"{path}.properties", issues);
        return issues;
    }

    private static List<OntologyIssue> Automation(AutomationDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"automations.{item.ApiName}";
        Name(item.ApiName, TypeName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        var trigger = item.Trigger;
        if (trigger is null) issues.Add(Error(OntologyIssueCodes.Required, $"{path}.trigger", "An automation needs a trigger."));
        else
        {
            if (!Enum.IsDefined(trigger.Kind)) issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.trigger.kind", "Unknown trigger kind."));
            if (trigger.Kind == OntologyAutomationTriggerKind.Schedule &&
                Automations.CronSchedule.TryParse(trigger.Cron, out var cronError) is null)
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.trigger.cron", cronError!));
            if (trigger.Kind == OntologyAutomationTriggerKind.ObjectChanged && string.IsNullOrWhiteSpace(trigger.ObjectType))
                issues.Add(Error(OntologyIssueCodes.Required, $"{path}.trigger.objectType", "Name the object type whose changes start it."));
            if (trigger.Kind == OntologyAutomationTriggerKind.ActionApplied && string.IsNullOrWhiteSpace(trigger.ActionType))
                issues.Add(Error(OntologyIssueCodes.Required, $"{path}.trigger.actionType", "Name the action type whose runs start it."));
            if ((trigger.Conditions ?? []).Count > OntologyObjectSecurity.MaxRowConditions)
                issues.Add(Error(OntologyIssueCodes.TooMany, $"{path}.trigger.conditions", $"At most {OntologyObjectSecurity.MaxRowConditions} conditions."));
            foreach (var condition in trigger.Conditions ?? [])
                if (OntologyObjectSecurity.CallerValues(condition.Value).Any())
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.trigger.conditions",
                        "Automation conditions cannot use caller values; nobody is calling."));
        }
        var effect = item.Effect;
        if (effect is null) issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect", "An automation needs an effect."));
        else
        {
            if (!Enum.IsDefined(effect.Kind)) issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.effect.kind", "Unknown effect kind."));
            if (effect.Kind == OntologyAutomationEffectKind.RunAction && string.IsNullOrWhiteSpace(effect.ActionType))
                issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect.actionType", "Name the action type to run."));
            if (effect.Kind == OntologyAutomationEffectKind.Notify)
            {
                Text(effect.Message, $"{path}.effect.message", 500, true, issues);
                if (effect.NotifyRoles is not { Count: > 0 })
                    issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect.notifyRoles", "Name the workspace roles to notify."));
                Roles(effect.NotifyRoles, $"{path}.effect.notifyRoles", issues);
            }
            if (effect.Kind == OntologyAutomationEffectKind.Webhook)
                Name(effect.Webhook, TypeName(), $"{path}.effect.webhook", issues);
            if (effect.Kind == OntologyAutomationEffectKind.RunAgent)
            {
                if (!Guid.TryParse(effect.Agent, out _))
                    issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect.agent", "Choose the agent to run."));
                if (effect.Parameters is { Count: > 10 })
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.effect.parameters", "An agent takes at most 10 inputs."));
            }
            if (effect.Kind == OntologyAutomationEffectKind.SendSessionEvent)
            {
                if (!Guid.TryParse(effect.Agent, out _))
                    issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect.agent", "Choose the agent whose session receives the event."));
                Text(effect.Message, $"{path}.effect.message", 500, true, issues);
                if (effect.Session is { Length: > 200 })
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.effect.session", "The session is a session id or \"$object.property\"."));
            }
        }
        return issues;
    }

    private static List<OntologyIssue> Function(FunctionDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"functions.{item.ApiName}";
        Name(item.ApiName, FunctionName(), $"{path}.apiName", issues);
        Text(item.DisplayName, $"{path}.displayName", OntologyLimits.MaxDisplayNameLength, true, issues);
        Text(item.Description, $"{path}.description", OntologyLimits.MaxDescriptionLength, false, issues);
        Name(item.ImplementationKey, FunctionName(), $"{path}.implementationKey", issues);
        var parameters = item.Parameters ?? [];
        foreach (var parameter in parameters)
        {
            var ppath = $"{path}.parameters.{parameter.ApiName}";
            Name(parameter.ApiName, TypeName(), $"{ppath}.apiName", issues);
            OneType(parameter.BaseType, parameter.ValueType, parameter.ObjectType, ppath, issues);
        }
        Duplicates(parameters.Select(parameter => parameter.ApiName), $"{path}.parameters", issues);
        if (item.Output is { } output && (output.BaseType is null) == (output.ObjectType is null))
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.output", "The output needs a base type or an object type."));
        return issues;
    }

    private static List<OntologyIssue> Datasource(DatasourceBindingDefinition item)
    {
        var issues = new List<OntologyIssue>();
        var path = $"datasources.{item.ObjectType}";
        Name(item.ObjectType, TypeName(), $"{path}.objectType", issues);
        if (!Enum.IsDefined(item.Kind))
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.kind", "Unknown backing source kind."));
        Text(item.Source, $"{path}.source", OntologyLimits.MaxSourceLength, true, issues);
        Text(item.Sheet, $"{path}.sheet", OntologyLimits.MaxSourceLength, false, issues);
        Text(item.PrimaryKeyField, $"{path}.primaryKeyField", OntologyLimits.MaxSourceLength, true, issues);
        if (item.HeaderRow is < 1 or > 1000)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.headerRow", "The header row must be between 1 and 1000."));
        if (item.Kind == OntologyBackingSourceKind.System && !OntologySystemSources.All.Contains(item.Source))
            issues.Add(Error(OntologyIssueCodes.UnknownSystemSource, $"{path}.source",
                $"Unknown system source. Known sources: {string.Join(", ", OntologySystemSources.All.Order())}."));
        if (item.Kind == OntologyBackingSourceKind.System && OntologySystemSources.Fields.TryGetValue(item.Source, out var fields))
            foreach (var mapping in item.Mappings ?? [])
                if (!fields.Contains(mapping.SourceField, StringComparer.Ordinal))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.mappings.{mapping.Property}.sourceField",
                        $"'{mapping.SourceField}' is not a field of the {item.Source} source. Fields: {string.Join(", ", fields)}."));
        if (item.Kind == OntologyBackingSourceKind.External)
        {
            // The connector (Source) is a tenant registration checked when the type syncs; the path stays under its base URL.
            Name(item.Source, TypeName(), $"{path}.source", issues);
            Text(item.Path, $"{path}.path", 500, true, issues);
            if (item.Path is { } resource && (resource.Contains("://", StringComparison.Ordinal) || resource.Contains("..", StringComparison.Ordinal) ||
                resource.StartsWith("//", StringComparison.Ordinal)))
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.path", "The path is relative to the connector's base URL."));
            Text(item.RecordsField, $"{path}.recordsField", 100, false, issues);
            Text(item.NextField, $"{path}.nextField", 100, false, issues);
            Text(item.CursorParameter, $"{path}.cursorParameter", 100, false, issues);
        }
        else if (item.Path is not null || item.RecordsField is not null || item.NextField is not null || item.CursorParameter is not null)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.path", "Only External sources have a path."));
        var mappings = item.Mappings ?? [];
        if (mappings.Count == 0)
            issues.Add(Error(OntologyIssueCodes.Required, $"{path}.mappings", "A binding needs at least one mapping."));
        var sqlSources = item.SqlSources ?? [];
        if (item.Kind == OntologyBackingSourceKind.Sql)
        {
            if (sqlSources.Count is 0 or > OntologyLimits.MaxSqlSources)
                issues.Add(Error(OntologyIssueCodes.Required, $"{path}.sqlSources",
                    $"A Sql binding needs between 1 and {OntologyLimits.MaxSqlSources} queries."));
            foreach (var source in sqlSources)
            {
                var spath = $"{path}.sqlSources.{source.Name}";
                Text(source.Name, $"{spath}.name", OntologyLimits.MaxSourceLength, true, issues);
                Text(source.Query, $"{spath}.query", OntologyLimits.MaxSqlQueryLength, true, issues);
                // Phase 23: mapping queries are run, so each must be one read-only statement.
                if (!string.IsNullOrWhiteSpace(source.Query) && Engine.OntologySqlQueryCheck.Check(source.Query) is { } problem)
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{spath}.query", problem));
                if ((source.KeyColumns ?? []).Count == 0)
                    issues.Add(Error(OntologyIssueCodes.Required, $"{spath}.keyColumns", "A query needs the key columns of its objects."));
            }
            Duplicates(sqlSources.Select(source => source.Name), $"{path}.sqlSources", issues);
        }
        else if (sqlSources.Count > 0)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.sqlSources", "Only Sql sources have queries."));
        if (item.Kind != OntologyBackingSourceKind.Sql && (item.TenantField is not null || item.Global is not null))
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.tenantField", "Only Sql sources have a tenant column."));
        Text(item.TenantField, $"{path}.tenantField", OntologyLimits.MaxSourceLength, false, issues);
        if (item.Global == true && item.TenantField is not null)
            issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.global", "Rows with a tenant column are not global."));
        foreach (var mapping in mappings)
        {
            Text(mapping.SourceField, $"{path}.mappings.{mapping.Property}.sourceField", OntologyLimits.MaxSourceLength, true, issues);
            Name(mapping.Property, TypeName(), $"{path}.mappings.{mapping.Property}.property", issues);
            Text(mapping.Transform, $"{path}.mappings.{mapping.Property}.transform", 200, false, issues);
            if (mapping.SourceName is { } sourceName && sqlSources.All(source => source.Name != sourceName))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.mappings.{mapping.Property}.sourceName",
                    $"'{sourceName}' is not one of this binding's queries."));
        }
        Duplicates(mappings.Select(mapping => mapping.Property), $"{path}.mappings", issues);
        if (mappings.All(mapping => mapping.SourceField != item.PrimaryKeyField))
            issues.Add(Error(OntologyIssueCodes.InvalidKey, $"{path}.primaryKeyField",
                "The primary key field must be one of the mapped source fields."));
        return issues;
    }

    private static void ValidateReferences(OntologyModel model, IReadOnlySet<string> implementationKeys, List<OntologyIssue> issues)
    {
        var valueTypes = model.ValueTypes.Select(item => item.ApiName).ToHashSet(StringComparer.Ordinal);
        var objectTypes = model.ObjectTypes.GroupBy(item => item.ApiName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var linkTypes = model.LinkTypes.Select(item => item.ApiName).ToHashSet(StringComparer.Ordinal);
        var functions = model.Functions.Select(item => item.ApiName).ToHashSet(StringComparer.Ordinal);

        void ValueTypeRef(string? name, string path)
        {
            if (name is not null && !valueTypes.Contains(name))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, path, $"The value type '{name}' is not defined in this pack."));
        }
        void ObjectTypeRef(string? name, string path)
        {
            if (name is not null && !objectTypes.ContainsKey(name))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, path, $"The object type '{name}' is not defined in this pack."));
        }

        var interfaces = model.InterfaceList.GroupBy(item => item.ApiName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        void ObjectOrInterfaceRef(string? name, string path)
        {
            if (name is not null && !objectTypes.ContainsKey(name) && !interfaces.ContainsKey(name))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, path, $"'{name}' is not an object type or interface of this pack."));
        }
        foreach (var item in model.InterfaceList)
            foreach (var property in item.Properties ?? [])
                ValueTypeRef(property.ValueType, $"interfaces.{item.ApiName}.properties.{property.ApiName}.valueType");

        foreach (var objectType in model.ObjectTypes)
        {
            foreach (var property in objectType.Properties ?? [])
                ValueTypeRef(property.ValueType, $"objectTypes.{objectType.ApiName}.properties.{property.ApiName}.valueType");
            // An implementing type carries every interface property with the same type.
            foreach (var name in objectType.Implements ?? [])
            {
                var ipath = $"objectTypes.{objectType.ApiName}.implements";
                if (!interfaces.TryGetValue(name, out var contract))
                {
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, ipath, $"'{name}' is not an interface of this pack."));
                    continue;
                }
                foreach (var wanted in contract.Properties ?? [])
                {
                    var own = (objectType.Properties ?? []).FirstOrDefault(item => item.ApiName == wanted.ApiName);
                    var wantedType = wanted.BaseType ?? model.ValueTypes.FirstOrDefault(item => item.ApiName == wanted.ValueType)?.BaseType ?? OntologyBaseType.String;
                    if (own is null)
                        issues.Add(Error(OntologyIssueCodes.UnknownReference, ipath, $"'{name}' needs the property '{wanted.ApiName}'."));
                    else if (OntologyValues.BaseTypeOf(own, model) != wantedType || own.IsArray != wanted.IsArray)
                        issues.Add(Error(OntologyIssueCodes.InvalidType, ipath,
                            $"'{wanted.ApiName}' must be {(wanted.IsArray ? "a list of " : "")}{wantedType} to implement '{name}'."));
                    else if (wanted.IsRequired && !own.IsRequired)
                        issues.Add(Error(OntologyIssueCodes.InvalidConstraint, ipath, $"'{wanted.ApiName}' must be required to implement '{name}'."));
                }
            }
            // Row conditions use the engine's filter rules, so a published policy always builds a valid filter.
            var rows = objectType.Security?.Rows ?? [];
            if (rows.Count > 0)
            {
                var kinds = OntologyValues.KindsOf(objectType, model);
                for (var index = 0; index < rows.Count; index++)
                    if (rows[index] is { } row && Enum.IsDefined(row.Operator) &&
                        OntologyObjectSecurity.CheckRow(objectType, kinds, row) is { } message)
                        issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"objectTypes.{objectType.ApiName}.security.rows[{index}]", message));
            }
            if (model.Datasources.All(binding => binding.ObjectType != objectType.ApiName))
                issues.Add(Warning(OntologyIssueCodes.MissingDatasource, $"objectTypes.{objectType.ApiName}",
                    "This type has no datasource binding, so its objects cannot be read."));
        }

        // Link side names must not collide with properties or other link sides of the same object type.
        var sideNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var link in model.LinkTypes)
        {
            foreach (var (side, name) in new[] { (link.Source, "source"), (link.Target, "target") })
            {
                if (side is null) continue;
                var path = $"linkTypes.{link.ApiName}.{name}";
                ObjectTypeRef(side.ObjectType, $"{path}.objectType");
                if (!objectTypes.TryGetValue(side.ObjectType, out var owner)) continue;
                var names = sideNames.TryGetValue(side.ObjectType, out var existing)
                    ? existing
                    : sideNames[side.ObjectType] = (owner.Properties ?? []).Select(property => property.ApiName)
                        .ToHashSet(StringComparer.Ordinal);
                if (!names.Add(side.ApiName))
                    issues.Add(Error(OntologyIssueCodes.NameConflict, $"{path}.apiName",
                        $"'{side.ApiName}' is already a property or link of '{side.ObjectType}'."));
            }
        }

        foreach (var link in model.LinkTypes)
        {
            var path = $"linkTypes.{link.ApiName}.foreignKeyProperty";
            if (link.Cardinality == OntologyLinkCardinality.ManyToMany)
            {
                // Many-to-many links are followed through a join object type that pairs the two sides' keys.
                var throughPath = $"linkTypes.{link.ApiName}.through";
                if (link.ForeignKeyProperty is not null)
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, path,
                        "A many-to-many link is followed through its join type, not a foreign key property."));
                if (link.Through is not { } through)
                {
                    issues.Add(Warning(OntologyIssueCodes.NotTraversable, throughPath,
                        "Without a join type (through) this many-to-many link cannot be followed when reading objects."));
                    continue;
                }
                if (!objectTypes.TryGetValue(through.ObjectType, out var join))
                {
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{throughPath}.objectType",
                        $"'{through.ObjectType}' is not an object type of this pack."));
                    continue;
                }
                foreach (var (name, property) in new[] { ("sourceKeyProperty", through.SourceKeyProperty), ("targetKeyProperty", through.TargetKeyProperty) })
                    if ((join.Properties ?? []).All(item => item.ApiName != property))
                        issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{throughPath}.{name}",
                            $"'{property}' is not a property of '{through.ObjectType}'."));
                continue;
            }
            if (link.Through is not null)
                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"linkTypes.{link.ApiName}.through",
                    "Only many-to-many links have a join type."));
            if (link.ForeignKeyProperty is null)
            {
                issues.Add(Warning(OntologyIssueCodes.NotTraversable, path,
                    "Without a foreign key property this link cannot be followed when reading objects."));
                continue;
            }
            else if (link.Target is not null && objectTypes.TryGetValue(link.Target.ObjectType, out var target) &&
                     (target.Properties ?? []).All(property => property.ApiName != link.ForeignKeyProperty))
                issues.Add(Error(OntologyIssueCodes.UnknownReference, path,
                    $"'{link.ForeignKeyProperty}' is not a property of '{link.Target.ObjectType}'."));
        }

        foreach (var action in model.ActionTypes)
        {
            var path = $"actionTypes.{action.ApiName}";
            foreach (var parameter in action.Parameters ?? [])
            {
                ValueTypeRef(parameter.ValueType, $"{path}.parameters.{parameter.ApiName}.valueType");
                ObjectOrInterfaceRef(parameter.ObjectType, $"{path}.parameters.{parameter.ApiName}.objectType");
            }
            var rules = action.Rules ?? [];
            for (var index = 0; index < rules.Count; index++)
            {
                var rule = rules[index];
                var rpath = $"{path}.rules[{index}]";
                if (rule.Kind == OntologyActionRuleKind.ModifyObject) ObjectOrInterfaceRef(rule.ObjectType, $"{rpath}.objectType");
                else
                {
                    ObjectTypeRef(rule.ObjectType, $"{rpath}.objectType");
                    if (rule.ObjectType is not null && interfaces.ContainsKey(rule.ObjectType))
                        issues.Add(Error(OntologyIssueCodes.InvalidType, $"{rpath}.objectType", "Only ModifyObject rules can act on an interface."));
                }
                if (rule.LinkType is not null && !linkTypes.Contains(rule.LinkType))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.linkType",
                        $"The link type '{rule.LinkType}' is not defined in this pack."));
                if (rule.Function is not null && !functions.Contains(rule.Function))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.function",
                        $"The function '{rule.Function}' is not defined in this pack."));
                if (rule.ObjectType is not null && interfaces.TryGetValue(rule.ObjectType, out var shared))
                    foreach (var key in (rule.Values ?? new Dictionary<string, string>()).Keys)
                        if ((shared.Properties ?? []).All(property => property.ApiName != key))
                            issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.values.{key}",
                                $"'{key}' is not a property of the interface '{rule.ObjectType}'."));
                if (rule.ObjectType is not null && objectTypes.TryGetValue(rule.ObjectType, out var target))
                {
                    foreach (var key in (rule.Values ?? new Dictionary<string, string>()).Keys)
                        if ((target.Properties ?? []).All(property => property.ApiName != key))
                            issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{rpath}.values.{key}",
                                $"'{key}' is not a property of '{rule.ObjectType}'."));
                }
                ActionRuleReferences(model, objectTypes, action, rule, rpath, issues);
            }
            foreach (var criterion in action.SubmissionCriteria ?? [])
            {
                var (name, property) = OntologyActionRules.SplitCriterion(criterion.Parameter);
                var parameter = (action.Parameters ?? []).FirstOrDefault(item => item.ApiName == name);
                if (property is null || parameter is null) continue;
                if (parameter.ObjectType is null || !objectTypes.TryGetValue(parameter.ObjectType, out var type))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.submissionCriteria.{criterion.Parameter}",
                        $"'{name}' is not an object parameter, so it has no property '{property}'."));
                else if ((type.Properties ?? []).All(item => item.ApiName != property))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.submissionCriteria.{criterion.Parameter}",
                        $"'{property}' is not a property of '{type.ApiName}'."));
            }
        }

        foreach (var automation in model.AutomationList)
        {
            var path = $"automations.{automation.ApiName}";
            var actions = model.ActionTypes.ToDictionary(item => item.ApiName, StringComparer.Ordinal);
            if (automation.Trigger is { } trigger)
            {
                if (trigger.Kind == OntologyAutomationTriggerKind.ObjectChanged && trigger.ObjectType is not null)
                {
                    ObjectTypeRef(trigger.ObjectType, $"{path}.trigger.objectType");
                    if (objectTypes.TryGetValue(trigger.ObjectType, out var watched) && (trigger.Conditions ?? []).Count > 0)
                    {
                        var kinds = OntologyValues.KindsOf(watched, model);
                        foreach (var condition in trigger.Conditions!)
                            if (condition is not null && OntologyObjectSecurity.CheckRow(watched, kinds, condition) is { } message)
                                issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.trigger.conditions", message));
                    }
                }
                if (trigger.Kind == OntologyAutomationTriggerKind.ActionApplied && trigger.ActionType is not null && !actions.ContainsKey(trigger.ActionType))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.trigger.actionType", $"'{trigger.ActionType}' is not an action type of this pack."));
            }
            if (automation.Effect is { Kind: OntologyAutomationEffectKind.RunAction, ActionType: { } actionName } effect)
            {
                if (!actions.TryGetValue(actionName, out var run))
                {
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.effect.actionType", $"'{actionName}' is not an action type of this pack."));
                    continue;
                }
                foreach (var (name, value) in effect.Parameters ?? new Dictionary<string, string>())
                {
                    var parameter = (run.Parameters ?? []).FirstOrDefault(item => item.ApiName == name);
                    if (parameter is null)
                        issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.effect.parameters.{name}", $"'{name}' is not a parameter of '{actionName}'."));
                    else if (value.StartsWith("$object", StringComparison.Ordinal) && automation.Trigger?.Kind == OntologyAutomationTriggerKind.Schedule)
                        issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.effect.parameters.{name}", "A schedule has no triggering object."));
                }
                foreach (var missing in (run.Parameters ?? []).Where(item => item.IsRequired && !(effect.Parameters ?? new Dictionary<string, string>()).ContainsKey(item.ApiName)))
                    issues.Add(Error(OntologyIssueCodes.Required, $"{path}.effect.parameters.{missing.ApiName}", $"'{actionName}' needs '{missing.ApiName}'."));
                // Automations act without a person to confirm, so only actions that need no confirmation can run.
                if (run.Confirmation != OntologyActionConfirmation.None)
                    issues.Add(Error(OntologyIssueCodes.InvalidConstraint, $"{path}.effect.actionType",
                        $"'{actionName}' needs confirmation ({run.Confirmation}); automations run only actions with confirmation None."));
            }
        }

        foreach (var function in model.Functions)
        {
            var path = $"functions.{function.ApiName}";
            if (!implementationKeys.Contains(function.ImplementationKey) && !OntologyRuleFunctions.Keys.Contains(function.ImplementationKey))
                issues.Add(Error(OntologyIssueCodes.UnknownImplementation, $"{path}.implementationKey",
                    $"No registered function implements '{function.ImplementationKey}'. Available: {string.Join(", ", implementationKeys.Concat(OntologyRuleFunctions.Keys).Order())}."));
            foreach (var parameter in function.Parameters ?? [])
            {
                ValueTypeRef(parameter.ValueType, $"{path}.parameters.{parameter.ApiName}.valueType");
                ObjectTypeRef(parameter.ObjectType, $"{path}.parameters.{parameter.ApiName}.objectType");
            }
            ObjectTypeRef(function.Output?.ObjectType, $"{path}.output.objectType");
        }

        foreach (var binding in model.Datasources)
        {
            var path = $"datasources.{binding.ObjectType}";
            ObjectTypeRef(binding.ObjectType, $"{path}.objectType");
            if (!objectTypes.TryGetValue(binding.ObjectType, out var objectType)) continue;
            var properties = (objectType.Properties ?? []).Select(property => property.ApiName).ToHashSet(StringComparer.Ordinal);
            foreach (var mapping in binding.Mappings ?? [])
                if (!properties.Contains(mapping.Property))
                    issues.Add(Error(OntologyIssueCodes.UnknownReference, $"{path}.mappings.{mapping.Property}.property",
                        $"'{mapping.Property}' is not a property of '{binding.ObjectType}'."));
            var keyMapping = (binding.Mappings ?? []).FirstOrDefault(mapping => mapping.Property == objectType.PrimaryKeyProperty);
            if (keyMapping is null || keyMapping.SourceField != binding.PrimaryKeyField)
                issues.Add(Error(OntologyIssueCodes.InvalidKey, $"{path}.primaryKeyField",
                    $"The primary key field must map to the primary key property '{objectType.PrimaryKeyProperty}'."));
        }
    }

    private static void OneType(OntologyBaseType? baseType, string? valueType, string? objectType, string path,
        List<OntologyIssue> issues)
    {
        var count = (baseType is null ? 0 : 1) + (valueType is null ? 0 : 1) + (objectType is null ? 0 : 1);
        if (count != 1)
        {
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.type",
                objectType is null && path.Contains(".properties.", StringComparison.Ordinal)
                    ? "Set exactly one of baseType or valueType."
                    : "Set exactly one of baseType, valueType or objectType."));
            return;
        }
        if (baseType is { } value && !Enum.IsDefined(value))
            issues.Add(Error(OntologyIssueCodes.InvalidType, $"{path}.baseType", "Unknown base type."));
    }

    private static void Duplicates(IEnumerable<string> names, string path, List<OntologyIssue> issues)
    {
        foreach (var group in names.GroupBy(name => name, StringComparer.Ordinal).Where(group => group.Count() > 1))
            issues.Add(Error(OntologyIssueCodes.Duplicate, $"{path}.{group.Key}", $"'{group.Key}' is defined more than once."));
    }

    private static void Groups(IReadOnlyList<string>? groups, string path, List<OntologyIssue> issues)
    {
        if (groups is null) return;
        if (groups.Count > OntologyLimits.MaxGroups)
            issues.Add(Error(OntologyIssueCodes.TooMany, path, $"At most {OntologyLimits.MaxGroups} groups."));
        if (groups.Any(group => string.IsNullOrWhiteSpace(group) || group.Length > 64))
            issues.Add(Error(OntologyIssueCodes.InvalidName, path, "Group names need 1 to 64 characters."));
    }

    private static void Name(string? value, Regex pattern, string path, List<OntologyIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(value))
            issues.Add(Error(OntologyIssueCodes.Required, path, "An API name is required."));
        else if (!pattern.IsMatch(value))
            issues.Add(Error(OntologyIssueCodes.InvalidName, path, $"'{value}' is not a valid API name."));
    }

    private static void Labels(IReadOnlyDictionary<string, string>? labels, string path, List<OntologyIssue> issues)
    {
        if (labels is null) return;
        if (labels.Count > OntologyLimits.MaxLabels)
            issues.Add(Error(OntologyIssueCodes.TooMany, path, $"At most {OntologyLimits.MaxLabels} languages."));
        foreach (var (language, label) in labels)
        {
            Text(language, $"{path}.{language}", 20, true, issues);
            Text(label, $"{path}.{language}", OntologyLimits.MaxDisplayNameLength, true, issues);
        }
    }

    private static void Text(string? value, string path, int maxLength, bool required, List<OntologyIssue> issues)
    {
        if (required && string.IsNullOrWhiteSpace(value))
            issues.Add(Error(OntologyIssueCodes.Required, path, "A value is required."));
        else if (value?.Length > maxLength)
            issues.Add(Error(OntologyIssueCodes.TooLong, path, $"At most {maxLength} characters."));
    }

    private static bool IsValidPattern(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static OntologyIssue Error(string code, string path, string message) =>
        new(OntologyIssueSeverity.Error, code, path, message);

    private static OntologyIssue Warning(string code, string path, string message) =>
        new(OntologyIssueSeverity.Warning, code, path, message);
}
