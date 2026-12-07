using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Language;

// The typed bodies of ontology definitions. The same types are stored (as jsonb), edited through the API,
// validated, imported and exported, so the documented format and the stored data cannot drift apart.

public sealed record ValueTypeDefinition(
    string ApiName,
    string DisplayName,
    string? Description,
    OntologyBaseType BaseType,
    ValueTypeConstraints? Constraints = null);

public sealed record ValueTypeConstraints(
    string? Pattern = null,
    decimal? Minimum = null,
    decimal? Maximum = null,
    int? MinLength = null,
    int? MaxLength = null,
    IReadOnlyList<string>? AllowedValues = null,
    int? Scale = null);

public sealed record ObjectTypeDefinition(
    string ApiName,
    string DisplayName,
    string? PluralDisplayName,
    string? Description,
    string PrimaryKeyProperty,
    string TitleProperty,
    IReadOnlyList<PropertyDefinition> Properties,
    string? Icon = null,
    IReadOnlyList<string>? Groups = null,
    OntologyVisibility Visibility = OntologyVisibility.Normal,
    OntologyTypeStatus Status = OntologyTypeStatus.Experimental,
    bool WritebackEnabled = false,
    ObjectSecurityDefinition? Security = null,
    IReadOnlyList<string>? Implements = null,
    // Phase 12: display names in other languages (language tag → name), from the uploaded model.
    IReadOnlyDictionary<string, string>? Labels = null);

// Interface (Phase 8, P8-D4): a shape several object types share. Each implementing type has every interface property
// under the same API name with the same type (a required interface property must be required there too), so
// objects.query and object action parameters can name the interface and read every implementing type.
public sealed record InterfaceDefinition(
    string ApiName,
    string DisplayName,
    string? Description,
    IReadOnlyList<InterfacePropertyDefinition> Properties,
    string? Icon = null);

// Exactly one of BaseType or ValueType.
public sealed record InterfacePropertyDefinition(
    string ApiName,
    string DisplayName,
    string? Description = null,
    OntologyBaseType? BaseType = null,
    string? ValueType = null,
    bool IsRequired = false,
    bool IsArray = false);

// Object security policy (Phase 8, P8-D2): which objects and properties of a type a caller sees. Without one, every
// Viewer of the ontology sees every object and property. It applies to every read path (object browser, objects.query, links,
// action parameter lookups, citations) and takes effect when the version is published.
// Rows: a caller sees an object only when every condition holds, unless the caller's role on the ontology is in
// AllRowsRoles. RestrictedProperties: removed from objects for callers whose role on the ontology is not in VisibleTo.
public sealed record ObjectSecurityDefinition(
    IReadOnlyList<RowConditionDefinition>? Rows = null,
    IReadOnlyList<OntologyRole>? AllRowsRoles = null,
    IReadOnlyList<RestrictedPropertiesDefinition>? RestrictedProperties = null);

// A filter like objects.query's. Value is a literal (a list for In), or names the caller: "$user.id" or "$user.email",
// alone or as an element of an In list; caller values need a text property and Equals, NotEquals, In or Contains.
public sealed record RowConditionDefinition(string Property, OntologyFilterOperator Operator, JsonElement? Value = null);

public sealed record RestrictedPropertiesDefinition(IReadOnlyList<string> Properties, IReadOnlyList<OntologyRole> VisibleTo);

public static class OntologyCallerValues
{
    public const string UserId = "$user.id";
    public const string UserEmail = "$user.email";
    public const string Prefix = "$user.";

    public static bool IsKnown(string value) => value is UserId or UserEmail;
}

// Exactly one of BaseType or ValueType (a value type API name in the same pack version).
public sealed record PropertyDefinition(
    string ApiName,
    string DisplayName,
    string? Description = null,
    OntologyBaseType? BaseType = null,
    string? ValueType = null,
    bool IsRequired = false,
    bool IsArray = false,
    OntologyVisibility Visibility = OntologyVisibility.Normal,
    // Phase 12: from the uploaded model: names in other languages, the display unit and the business source system.
    IReadOnlyDictionary<string, string>? Labels = null,
    string? Unit = null,
    string? SourceSystem = null);

// A bidirectional relationship. Each side names the link as seen from its object type, for example
// source { objectType: "project", apiName: "offices" } and target { objectType: "office", apiName: "projects" }.
// ForeignKeyProperty (one-to-one and one-to-many): the target type's property that holds the source object's
// primary key, for example estimateProject.officeCode for office.projects. Without it the link cannot be traversed.
public sealed record LinkTypeDefinition(
    string ApiName,
    string? Description,
    OntologyLinkCardinality Cardinality,
    LinkSideDefinition Source,
    LinkSideDefinition Target,
    string? ForeignKeyProperty = null,
    LinkThroughDefinition? Through = null);

public sealed record LinkSideDefinition(string ObjectType, string ApiName, string DisplayName);

// The join object type of a many-to-many link: each of its objects pairs a source key with a target key.
public sealed record LinkThroughDefinition(string ObjectType, string SourceKeyProperty, string TargetKeyProperty);

// Authored and validated in Phase 3; executed by the action service from Phase 5.
public sealed record ActionTypeDefinition(
    string ApiName,
    string DisplayName,
    string? Description,
    IReadOnlyList<ActionParameterDefinition> Parameters,
    IReadOnlyList<ActionRuleDefinition> Rules,
    OntologyActionConfirmation Confirmation = OntologyActionConfirmation.UserConfirms,
    IReadOnlyList<SubmissionCriterionDefinition>? SubmissionCriteria = null,
    bool Revertible = false);

// Exactly one of BaseType, ValueType or ObjectType.
public sealed record ActionParameterDefinition(
    string ApiName,
    string DisplayName,
    string? Description = null,
    OntologyBaseType? BaseType = null,
    string? ValueType = null,
    string? ObjectType = null,
    bool IsRequired = true,
    IReadOnlyList<string>? AllowedValues = null);

// Values map a property to a literal, to a parameter written as "$parameterApiName" (an object parameter gives its
// primary key), or to "$today"/"$now". Object names the object parameter a ModifyObject or DeleteObject rule acts on
// (optional when exactly one parameter has the rule's object type); From and To name the object parameters a link
// rule connects, on the link's source and target side.
public sealed record ActionRuleDefinition(
    OntologyActionRuleKind Kind,
    string? ObjectType = null,
    string? LinkType = null,
    string? Function = null,
    IReadOnlyDictionary<string, string>? Values = null,
    string? Object = null,
    string? From = null,
    string? To = null);

// Parameter is a parameter API name, or "parameter.property" for a property of the object an object parameter names.
public sealed record SubmissionCriterionDefinition(
    string Parameter,
    OntologyCriterionOperator Operator,
    string? Value,
    string Message);

// A pack-level function: a typed, described entry point to a registered implementation.
public sealed record FunctionDefinition(
    string ApiName,
    string DisplayName,
    string? Description,
    string ImplementationKey,
    IReadOnlyList<FunctionParameterDefinition>? Parameters = null,
    FunctionOutputDefinition? Output = null);

public sealed record FunctionParameterDefinition(
    string ApiName,
    string? Description = null,
    OntologyBaseType? BaseType = null,
    string? ValueType = null,
    string? ObjectType = null,
    bool IsRequired = true);

public sealed record FunctionOutputDefinition(
    OntologyBaseType? BaseType = null,
    string? ObjectType = null,
    bool IsArray = false,
    string? Description = null);

// Automation (Phase 8, P8-D5): when the trigger fires, the effect runs in the API's worker for the person who
// published the version (the delegated principal, re-checked before every run). Enabled lets an Owner pause it
// without removing it.
public sealed record AutomationDefinition(
    string ApiName,
    string DisplayName,
    string? Description,
    AutomationTriggerDefinition Trigger,
    AutomationEffectDefinition Effect,
    bool Enabled = true);

// Schedule: Cron (UTC, five fields). ObjectChanged: ObjectType, optional Operations and Conditions the changed object
// must satisfy afterwards (objects.query filters; caller values are not allowed). ActionApplied: ActionType.
public sealed record AutomationTriggerDefinition(
    OntologyAutomationTriggerKind Kind,
    string? Cron = null,
    string? ObjectType = null,
    IReadOnlyList<OntologyObjectEditOperation>? Operations = null,
    IReadOnlyList<RowConditionDefinition>? Conditions = null,
    string? ActionType = null);

// RunAction: ActionType with Parameters (a literal, "$object" for the triggering object's key, "$object.property",
// "$today" or "$now"). Notify: Message ("{object}" is replaced by the object's title) to the workspace members whose
// role is in NotifyRoles. Webhook: the name of a webhook the tenant registered (allow-listed host, signing secret);
// the pack never holds a URL or a secret.
public sealed record AutomationEffectDefinition(
    OntologyAutomationEffectKind Kind,
    string? ActionType = null,
    IReadOnlyDictionary<string, string>? Parameters = null,
    string? Message = null,
    IReadOnlyList<OntologyRole>? NotifyRoles = null,
    string? Webhook = null,
    // RunAgent (Phase 16): the agent's id; Parameters then map its input names to values ("$object.prop", "$today", text).
    // SendSessionEvent: Agent, Message (the event; "{object}" is replaced by the object's title) and Session, the
    // session id ("$object.prop" or text); without Session the newest open session the automation started is used.
    string? Agent = null,
    string? Session = null);

// One binding per object type: where its objects come from and how source fields map to properties.
// For File sources, Source names the file and Sheet the sheet or table; for System sources, Source is a
// registered system source key; for External sources (Phase 8, P8-D7), Source names a tenant connector, Path the
// resource under its base URL (GET, JSON) and RecordsField the property holding the array of records (the response
// itself when it is an array; otherwise "items", "data", "value" or "records" are tried). Nested fields are "a.b".
public sealed record DatasourceBindingDefinition(
    string ObjectType,
    OntologyBackingSourceKind Kind,
    string Source,
    string PrimaryKeyField,
    IReadOnlyList<PropertyMappingDefinition> Mappings,
    string? Sheet = null,
    int? HeaderRow = null,
    string? Path = null,
    string? RecordsField = null,
    // Paged External sources (Phase 9): the response field holding the next page (an absolute URL on the connector's host,
    // or a cursor sent as CursorParameter). At most 100 pages per sync.
    string? NextField = null,
    string? CursorParameter = null,
    // Sql sources (Phase 12, R2RML): the queries that read the type. The first holds the type's rows; the others add
    // columns for the same objects (same key columns). Mappings name the query in SourceName (the first when null).
    IReadOnlyList<SqlSourceDefinition>? SqlSources = null,
    // Sql sources (Phase 23): the column (of the first query) holding the tenant ID, which the engine always filters on;
    // required on a shared database unless Global marks reference rows that belong to no tenant.
    string? TenantField = null,
    bool? Global = null);

// One R2RML logical table: the SQL query and the columns of the subject template (the object key).
public sealed record SqlSourceDefinition(string Name, string Query, IReadOnlyList<string> KeyColumns);

public sealed record PropertyMappingDefinition(string SourceField, string Property, string? Transform = null, string? SourceName = null);

public sealed record OntologyPackHeader(
    string ApiName,
    string DisplayName,
    string? Description = null,
    OntologyVisibility Visibility = OntologyVisibility.Normal,
    IReadOnlyList<string>? Groups = null);

// The ontology file ("lumora.ontology/v1"): one pack version.
public sealed record OntologyFileDocument(
    string Format,
    OntologyPackHeader Pack,
    string? OperationalSpec = null,
    IReadOnlyList<ValueTypeDefinition>? ValueTypes = null,
    IReadOnlyList<ObjectTypeDefinition>? ObjectTypes = null,
    IReadOnlyList<LinkTypeDefinition>? LinkTypes = null,
    IReadOnlyList<ActionTypeDefinition>? ActionTypes = null,
    IReadOnlyList<FunctionDefinition>? Functions = null,
    IReadOnlyList<DatasourceBindingDefinition>? Datasources = null,
    IReadOnlyList<InterfaceDefinition>? Interfaces = null,
    IReadOnlyList<AutomationDefinition>? Automations = null,
    // Phase 23: API names of the packs this version imports.
    IReadOnlyList<string>? Imports = null);

// The optional separate mapping file ("lumora.ontology-mapping/v1"); its bindings replace any in the
// ontology file for the same object type.
public sealed record OntologyMappingDocument(string Format, IReadOnlyList<DatasourceBindingDefinition> Datasources);

public static class OntologyFormats
{
    public const string Ontology = "lumora.ontology/v1";
    public const string Mapping = "lumora.ontology-mapping/v1";
}

public static class OntologyJson
{
    // camelCase, string enums, nulls omitted on write; unknown members are rejected so typos in an
    // imported file are reported instead of silently dropped.
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true,
            MaxDepth = 32
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static Type BodyType(OntologyDefinitionKind kind) => kind switch
    {
        OntologyDefinitionKind.ValueType => typeof(ValueTypeDefinition),
        OntologyDefinitionKind.ObjectType => typeof(ObjectTypeDefinition),
        OntologyDefinitionKind.LinkType => typeof(LinkTypeDefinition),
        OntologyDefinitionKind.ActionType => typeof(ActionTypeDefinition),
        OntologyDefinitionKind.Function => typeof(FunctionDefinition),
        OntologyDefinitionKind.Datasource => typeof(DatasourceBindingDefinition),
        OntologyDefinitionKind.Interface => typeof(InterfaceDefinition),
        OntologyDefinitionKind.Automation => typeof(AutomationDefinition),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // The API name a body is stored under: its own ApiName, or the bound object type for datasources.
    public static string ApiNameOf(object body) => body switch
    {
        ValueTypeDefinition item => item.ApiName,
        ObjectTypeDefinition item => item.ApiName,
        LinkTypeDefinition item => item.ApiName,
        ActionTypeDefinition item => item.ApiName,
        FunctionDefinition item => item.ApiName,
        DatasourceBindingDefinition item => item.ObjectType,
        InterfaceDefinition item => item.ApiName,
        AutomationDefinition item => item.ApiName,
        _ => throw new ArgumentException("Unknown definition body.", nameof(body))
    };
}
