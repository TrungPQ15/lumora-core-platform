using System.Text;
using System.Text.RegularExpressions;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Language;

// What an upload read, for the Settings page (Phase 12, P12-D2 to P12-D4).
public sealed record OntologyConversionReport(
    int ObjectTypes,
    int Properties,
    int LinkTypes,
    int ValueTypes,
    int BoundObjectTypes,
    int RepairedTexts,
    string? OntologyLabel,
    string? OntologyVersion,
    IReadOnlyList<string> Warnings);

public sealed record OntologyConversionResult(OntologyModel? Model, OntologyConversionReport? Report, string? Error)
{
    // Phase 23: the IRIs of the ontologies the model imports (owl:imports) and the IRI of each object type, so a pack that
    // imports this one can link to its classes.
    public IReadOnlyList<string> Imports { get; init; } = [];
    public IReadOnlyDictionary<string, string> ClassIris { get; init; } = new Dictionary<string, string>();
}

// Phase 23: classes of imported packs (IRI → object type API name) that links may point at, and the database a mapping reads
// when its triples maps do not name one (lumora:database).
public sealed record OntologyTurtleContext(IReadOnlyDictionary<string, string>? ExternalClasses = null, string? DefaultDatabase = null);

/// <summary>
/// Converts an uploaded OWL/Turtle model and an optional R2RML mapping into Lumora ontology definitions (Phase 12).
/// Supported: owl:Class, owl:DatatypeProperty, owl:ObjectProperty, rdfs:label/skos:prefLabel per language,
/// rdfs:comment, SKOS code lists, the source/unit annotations; R2RML TriplesMaps with rr:sqlQuery or rr:tableName,
/// subject templates (the key), rr:column maps and rr:template object maps (links). Anything else is a warning.
/// </summary>
public static partial class OntologyTurtleConverter
{
    private const string Rdfs = "http://www.w3.org/2000/01/rdf-schema#";
    private const string Owl = "http://www.w3.org/2002/07/owl#";
    private const string Skos = "http://www.w3.org/2004/02/skos/core#";
    private const string Xsd = "http://www.w3.org/2001/XMLSchema#";
    private const string Rr = "http://www.w3.org/ns/r2rml#";
    // Phase 23: Lumora's mapping terms: lumora:database, lumora:tenantColumn, lumora:global, lumora:title (on a triples map).
    public const string Lumora = "https://lumora.app/ns/mapping#";
    private const int MaxWarnings = 200;

    public static OntologyConversionResult Convert(string modelText, string? mappingText, OntologyPackHeader pack,
        OntologyTurtleContext? context = null)
    {
        var model = TurtleReader.Read(modelText);
        if (!model.IsSuccess)
            return new(null, null, $"The ontology file is not valid Turtle (line {model.Line}): {model.Detail}");
        TurtleReadResult? mapping = null;
        if (!string.IsNullOrWhiteSpace(mappingText))
        {
            mapping = TurtleReader.Read(mappingText);
            if (!mapping.IsSuccess)
                return new(null, null, $"The mapping file is not valid Turtle (line {mapping.Line}): {mapping.Detail}");
        }
        return new Builder(model.Triples!, mapping?.Triples, pack, context ?? new OntologyTurtleContext()).Build();
    }

    private sealed class Builder(IReadOnlyList<TurtleTriple> triples, IReadOnlyList<TurtleTriple>? mappingTriples, OntologyPackHeader pack,
        OntologyTurtleContext context)
    {
        private readonly Graph graph = new(triples);
        private readonly List<string> warnings = [];
        private int repaired;

        // Mutable working state per class, turned into records at the end.
        private sealed class TypeState
        {
            public required string Iri;
            public required string ApiName;
            public required string DisplayName;
            public IReadOnlyDictionary<string, string>? Labels;
            public string? Description;
            public List<PropertyDefinition> Properties { get; } = [];
            public Dictionary<string, string> PropertyByIri { get; } = new(StringComparer.Ordinal);
            public string? PrimaryKey;
            public string? Title;
            // lumora:title on the triples map: the property the type is titled by.
            public string? TitleHint;
            // Mapping
            public string? SubjectTemplate;
            public List<SqlSourceDefinition> SqlSources { get; } = [];
            public List<PropertyMappingDefinition> Mappings { get; } = [];
            public string? PrimaryKeyField;
            public string? Database;
            public string? TenantColumn;
            public bool Global;
            // A class of an imported pack: links may point at it; it is not part of this model.
            public bool External;
        }

        public OntologyConversionResult Build()
        {
            var ontology = graph.SubjectsOfType(Owl + "Ontology").FirstOrDefault();
            var ontologyLabel = ontology is null ? null : Repair(graph.Literal(ontology, Rdfs + "label", "en"));
            var ontologyVersion = ontology is null ? null : graph.Literal(ontology, Owl + "versionInfo", null);
            var group = string.IsNullOrWhiteSpace(ontologyLabel) ? pack.DisplayName : ontologyLabel;

            var types = new Dictionary<string, TypeState>(StringComparer.Ordinal);
            var typeNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var iri in graph.SubjectsOfType(Owl + "Class"))
            {
                var name = UniqueName(Name(LocalName(iri)), typeNames);
                var (display, labels) = Names(iri, LocalName(iri));
                types[iri] = new TypeState
                {
                    Iri = iri,
                    ApiName = name,
                    DisplayName = display,
                    Labels = labels,
                    Description = Description(iri)
                };
            }
            if (types.Count == 0) return new(null, null, "The ontology file declares no owl:Class.");

            var valueTypes = CodeLists();
            var codeListOf = graph.Triples.Where(t => LocalName(t.Predicate) == "hasCodeList" && t.Object.Kind == TurtleTermKind.Iri)
                .GroupBy(t => t.Subject.Value).ToDictionary(g => g.Key, g => g.First().Object.Value, StringComparer.Ordinal);

            var propertyCount = 0;
            foreach (var iri in graph.SubjectsOfType(Owl + "DatatypeProperty"))
            {
                var domain = graph.Iri(iri, Rdfs + "domain");
                if (domain is null || !types.TryGetValue(domain, out var type))
                {
                    Warn($"Property {LocalName(iri)} has no known rdfs:domain class and was skipped.");
                    continue;
                }
                var local = PropertyLocalName(iri);
                var apiName = UniqueName(Name(local), type.Properties.Select(p => p.ApiName).ToHashSet(StringComparer.Ordinal));
                var (display, labels) = Names(iri, local);
                var range = graph.Iri(iri, Rdfs + "range");
                var baseType = BaseType(range, iri);
                string? valueType = null;
                if (codeListOf.TryGetValue(iri, out var scheme) && valueTypes.TryGetValue(scheme, out var codes))
                {
                    if (baseType == OntologyBaseType.String) valueType = codes.ApiName;
                    else Warn($"Property {local} uses code list {codes.ApiName} but is not a string; the code list was not applied.");
                }
                type.Properties.Add(new PropertyDefinition(apiName, Clip(display, OntologyLimits.MaxDisplayNameLength)!, Description(iri),
                    valueType is null ? baseType : null, valueType,
                    Labels: labels, Unit: Clip(Repair(graph.LiteralByLocalName(iri, "unit")), 100),
                    SourceSystem: Clip(Repair(graph.LiteralByLocalName(iri, "source")), 200)));
                type.PropertyByIri[iri] = apiName;
                propertyCount++;
            }

            var links = new List<(string Iri, TypeState Domain, TypeState Range, string Local, string Display)>();
            foreach (var iri in graph.SubjectsOfType(Owl + "ObjectProperty"))
            {
                var domain = graph.Iri(iri, Rdfs + "domain");
                var range = graph.Iri(iri, Rdfs + "range");
                if (domain is null || range is null || !types.TryGetValue(domain, out var from) || ExternalOr(types, range) is not { } to)
                {
                    Warn($"Link {LocalName(iri)} needs a known rdfs:domain and rdfs:range class and was skipped.");
                    continue;
                }
                var local = PropertyLocalName(iri);
                links.Add((iri, from, to, local, Names(iri, local).Display));
            }

            var foreignKeys = new Dictionary<string, string>(StringComparer.Ordinal); // link IRI → FK property on the domain type
            var bound = 0;
            if (mappingTriples is not null) bound = ApplyMapping(types, foreignKeys);
            foreach (var type in types.Values) ChooseKeys(type);

            var linkTypes = new List<LinkTypeDefinition>();
            var linkNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (iri, from, to, local, display) in links)
            {
                // A domain object points at one range object: range (one) → domain (many), the key held by the domain type.
                var many = UniqueSideName(Plural(Snake(from.ApiName)), to, from, linkTypes);
                var one = Name(local);
                if (to == from && one == many) many = Name("child_" + local);
                linkTypes.Add(new LinkTypeDefinition(
                    UniqueName(Name(from.ApiName + "_" + local), linkNames),
                    Description(iri),
                    OntologyLinkCardinality.OneToMany,
                    new LinkSideDefinition(to.ApiName, many, Clip(from.DisplayName, OntologyLimits.MaxDisplayNameLength)!),
                    new LinkSideDefinition(from.ApiName, one, Clip(display, OntologyLimits.MaxDisplayNameLength)!),
                    foreignKeys.GetValueOrDefault(iri)));
            }

            var objectTypes = types.Values.Select(type => new ObjectTypeDefinition(
                type.ApiName, Clip(type.DisplayName, OntologyLimits.MaxDisplayNameLength)!, null, type.Description,
                type.PrimaryKey!, type.Title!, type.Properties, Groups: [Clip(group, 100)!],
                Status: OntologyTypeStatus.Active, Labels: type.Labels)).ToList();
            var datasources = types.Values.Where(type => type.SqlSources.Count > 0).Select(type => new DatasourceBindingDefinition(
                type.ApiName, OntologyBackingSourceKind.Sql, type.Database ?? context.DefaultDatabase ?? type.SqlSources[0].Name,
                type.PrimaryKeyField!, type.Mappings, SqlSources: type.SqlSources, TenantField: type.TenantColumn,
                Global: type.Global ? true : null)).ToList();

            var imports = ontology is null ? [] : graph.Triples
                .Where(t => t.Subject.Value == ontology && t.Predicate == Owl + "imports" && t.Object.Kind == TurtleTermKind.Iri)
                .Select(t => t.Object.Value).Distinct(StringComparer.Ordinal).ToArray();
            var result = new OntologyModel(pack with { Groups = pack.Groups ?? [] }, null,
                valueTypes.Values.Select(item => item.Definition).ToList(), objectTypes, linkTypes, [], [], datasources);
            var report = new OntologyConversionReport(objectTypes.Count, propertyCount, linkTypes.Count, valueTypes.Count, bound, repaired,
                ontologyLabel, ontologyVersion, warnings);
            return new(result, report, null)
            {
                Imports = imports,
                ClassIris = types.Values.ToDictionary(type => type.ApiName, type => type.Iri, StringComparer.Ordinal)
            };
        }

        // A class of this model, or of an imported pack (a placeholder that is never output).
        private TypeState? ExternalOr(Dictionary<string, TypeState> types, string iri)
        {
            if (types.TryGetValue(iri, out var own)) return own;
            if (context.ExternalClasses?.TryGetValue(iri, out var apiName) != true) return null;
            return new TypeState { Iri = iri, ApiName = apiName!, DisplayName = apiName!, External = true };
        }

        private Dictionary<string, (string ApiName, ValueTypeDefinition Definition)> CodeLists()
        {
            var result = new Dictionary<string, (string, ValueTypeDefinition)>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var scheme in graph.SubjectsOfType(Skos + "ConceptScheme"))
            {
                var codes = graph.Triples.Where(t => t.Predicate == Skos + "inScheme" && t.Object.Value == scheme)
                    .Select(t => graph.Literal(t.Subject.Value, Skos + "notation", null))
                    .Where(code => !string.IsNullOrWhiteSpace(code)).Select(code => code!).Distinct(StringComparer.Ordinal).ToList();
                if (codes.Count > OntologyLimits.MaxAllowedValues)
                {
                    Warn($"Code list {LocalName(scheme)} has {codes.Count} codes; only the first {OntologyLimits.MaxAllowedValues} are kept.");
                    codes = codes.Take(OntologyLimits.MaxAllowedValues).ToList();
                }
                var name = UniqueName(Name(LocalName(scheme)), names);
                var display = Repair(graph.Literal(scheme, Skos + "prefLabel", "en")) ?? LocalName(scheme);
                result[scheme] = (name, new ValueTypeDefinition(name, Clip(display, OntologyLimits.MaxDisplayNameLength)!, Description(scheme),
                    OntologyBaseType.String, codes.Count == 0 ? null : new ValueTypeConstraints(AllowedValues: codes)));
            }
            return result;
        }

        private int ApplyMapping(Dictionary<string, TypeState> types, Dictionary<string, string> foreignKeys)
        {
            var map = new Graph(mappingTriples!);
            var maps = map.SubjectsOfType(Rr + "TriplesMap").ToList();
            var byTemplate = new Dictionary<string, TypeState>(StringComparer.Ordinal);
            // Class maps first (their template identifies the type), then the maps that add columns to the same objects.
            var ordered = maps.Select(iri => (Iri: iri, Subject: map.Node(iri, Rr + "subjectMap")))
                .OrderBy(item => item.Subject is null || map.Iri(item.Subject, Rr + "class") is null ? 1 : 0).ToList();
            foreach (var (mapIri, subject) in ordered)
            {
                var mapName = Clip(LocalName(mapIri), OntologyLimits.MaxSourceLength)!;
                if (subject is null) { Warn($"Mapping {mapName} has no rr:subjectMap and was skipped."); continue; }
                var template = map.Literal(subject, Rr + "template", null);
                var classIri = map.Iri(subject, Rr + "class");
                TypeState? type = null;
                if (classIri is not null && !types.TryGetValue(classIri, out type))
                {
                    Warn($"Mapping {mapName} maps class {LocalName(classIri)}, which the model does not declare.");
                    continue;
                }
                if (type is null && template is not null) byTemplate.TryGetValue(template, out type);
                if (type is null) { Warn($"Mapping {mapName} matches no object type and was skipped."); continue; }
                if (template is null) { Warn($"Mapping {mapName} has no subject template (only templates are supported)."); continue; }
                if (classIri is not null) { type.SubjectTemplate = template; byTemplate[template] = type; }
                if (type.SqlSources.Count == 0)
                {
                    type.Database = Clip(map.Literal(mapIri, Lumora + "database", null), OntologyLimits.MaxSourceLength);
                    type.TenantColumn = Clip(map.Literal(mapIri, Lumora + "tenantColumn", null), OntologyLimits.MaxSourceLength);
                    type.Global = map.Literal(mapIri, Lumora + "global", null) is "true" or "1";
                }
                type.TitleHint ??= Clip(map.Literal(mapIri, Lumora + "title", null), OntologyLimits.MaxSourceLength);

                var table = map.Node(mapIri, Rr + "logicalTable");
                var query = table is null ? null : map.Literal(table, Rr + "sqlQuery", null);
                var tableName = table is null ? null : map.Literal(table, Rr + "tableName", null);
                query ??= tableName is null ? null : $"SELECT * FROM {tableName}";
                if (query is null) { Warn($"Mapping {mapName} has no rr:sqlQuery or rr:tableName."); continue; }
                var keys = TemplateColumns(template);
                if (type.SqlSources.Count >= OntologyLimits.MaxSqlSources)
                {
                    Warn($"{type.DisplayName} has more than {OntologyLimits.MaxSqlSources} mappings; {mapName} was skipped.");
                    continue;
                }
                var sourceName = type.SqlSources.Count == 0 ? null : mapName;
                type.SqlSources.Add(new SqlSourceDefinition(mapName, Clip(query, OntologyLimits.MaxSqlQueryLength)!, keys));
                if (type.SqlSources.Count == 1) type.PrimaryKeyField = string.Join("/", keys);

                foreach (var pom in map.Nodes(mapIri, Rr + "predicateObjectMap"))
                {
                    var predicate = map.Iri(pom, Rr + "predicate");
                    var objectMap = map.Node(pom, Rr + "objectMap");
                    if (predicate is null || objectMap is null) continue;
                    var column = map.Literal(objectMap, Rr + "column", null);
                    var objectTemplate = map.Literal(objectMap, Rr + "template", null);
                    if (column is not null && type.PropertyByIri.TryGetValue(predicate, out var property))
                    {
                        if (type.Mappings.All(mapping => mapping.Property != property))
                            type.Mappings.Add(new PropertyMappingDefinition(column, property, SourceName: sourceName));
                    }
                    else if (objectTemplate is not null)
                    {
                        var fk = TemplateColumns(objectTemplate);
                        if (fk.Count == 1)
                            foreignKeys[predicate] = KeyProperty(type, fk[0], sourceName);
                        else
                            Warn($"Link {LocalName(predicate)} uses a composite key ({string.Join(", ", fk)}); it is shown but cannot be followed.");
                    }
                    else if (column is not null)
                        Warn($"Mapping {mapName} maps column {column} to {LocalName(predicate)}, which is not a property of {type.DisplayName}.");
                }
            }
            return types.Values.Count(type => type.SqlSources.Count > 0);
        }

        // The property holding a key column: the mapped property, or a hidden key property added for it.
        private static string KeyProperty(TypeState type, string column, string? sourceName)
        {
            var mapped = type.Mappings.FirstOrDefault(mapping => mapping.SourceField == column && mapping.SourceName == sourceName)
                ?? type.Mappings.FirstOrDefault(mapping => mapping.SourceField == column);
            if (mapped is not null) return mapped.Property;
            var name = UniqueName(Name(column), type.Properties.Select(p => p.ApiName).ToHashSet(StringComparer.Ordinal));
            type.Properties.Add(new PropertyDefinition(name, Clip(column, OntologyLimits.MaxDisplayNameLength)!, "Key column added from the mapping.",
                OntologyBaseType.String, Visibility: OntologyVisibility.Hidden));
            type.Mappings.Add(new PropertyMappingDefinition(column, name, SourceName: sourceName));
            return name;
        }

        private void ChooseKeys(TypeState type)
        {
            string key;
            if (type.PrimaryKeyField is { } field)
            {
                key = field.Contains('/', StringComparison.Ordinal) ? CompositeKey(type, field) : KeyProperty(type, field, null);
            }
            else
            {
                var own = Snake(type.ApiName) + "_id";
                key = type.Properties.FirstOrDefault(p => p.ApiName == own && IsKeyType(p))?.ApiName
                    ?? type.Properties.FirstOrDefault(p => p.ApiName == "id" && IsKeyType(p))?.ApiName
                    ?? AddHiddenKey(type, "object_id", "Object key (no mapping uploaded).");
            }
            var index = type.Properties.FindIndex(p => p.ApiName == key);
            type.Properties[index] = type.Properties[index] with { IsRequired = true, IsArray = false };
            if (type.Properties[index].BaseType is not (OntologyBaseType.String or OntologyBaseType.Integer or OntologyBaseType.Long))
                type.Properties[index] = type.Properties[index] with { BaseType = OntologyBaseType.String, ValueType = null };
            type.PrimaryKey = key;
            // The mapping names the title (lumora:title, a property API name or IRI); otherwise the first visible text
            // property, then the key. The author can change it in the editor after the import.
            type.Title = TitleFromHint(type)
                ?? type.Properties.FirstOrDefault(p => p.Visibility == OntologyVisibility.Normal && p.BaseType == OntologyBaseType.String &&
                    p.ApiName != key)?.ApiName
                ?? key;
        }

        private static string? TitleFromHint(TypeState type) =>
            type.TitleHint is not { Length: > 0 } hint ? null
            : type.Properties.Any(p => p.ApiName == hint) ? hint
            : type.PropertyByIri.GetValueOrDefault(hint);

        private static string CompositeKey(TypeState type, string field)
        {
            var name = AddHiddenKey(type, "object_key", $"Composite key: {field.Replace("/", ", ", StringComparison.Ordinal)}.");
            type.Mappings.Add(new PropertyMappingDefinition(field, name));
            return name;
        }

        private static string AddHiddenKey(TypeState type, string apiName, string description)
        {
            var name = UniqueName(apiName, type.Properties.Select(p => p.ApiName).ToHashSet(StringComparer.Ordinal));
            type.Properties.Add(new PropertyDefinition(name, name, description, OntologyBaseType.String, Visibility: OntologyVisibility.Hidden));
            return name;
        }

        private static bool IsKeyType(PropertyDefinition property) =>
            property.BaseType is OntologyBaseType.String or OntologyBaseType.Integer or OntologyBaseType.Long;

        private static string UniqueSideName(string name, TypeState one, TypeState many, List<LinkTypeDefinition> existing)
        {
            var taken = existing.Where(link => link.Source.ObjectType == one.ApiName).Select(link => link.Source.ApiName)
                .Concat(existing.Where(link => link.Target.ObjectType == one.ApiName).Select(link => link.Target.ApiName))
                .Concat(one.Properties.Select(p => p.ApiName)).ToHashSet(StringComparer.Ordinal);
            return UniqueName(name, taken);
        }

        private OntologyBaseType BaseType(string? range, string property)
        {
            switch (range?.StartsWith(Xsd, StringComparison.Ordinal) == true ? range[Xsd.Length..] : null)
            {
                case "string" or "normalizedString" or "token" or "anyURI" or "language": return OntologyBaseType.String;
                case "integer" or "int" or "short" or "byte" or "nonNegativeInteger" or "positiveInteger" or "unsignedInt" or "unsignedShort":
                    return OntologyBaseType.Integer;
                case "long" or "unsignedLong": return OntologyBaseType.Long;
                case "decimal" or "double" or "float": return OntologyBaseType.Decimal;
                case "boolean": return OntologyBaseType.Boolean;
                case "date": return OntologyBaseType.Date;
                case "dateTime" or "dateTimeStamp": return OntologyBaseType.Timestamp;
                default:
                    Warn($"Property {LocalName(property)} has range {(range is null ? "(none)" : LocalName(range))}; it is read as text.");
                    return OntologyBaseType.String;
            }
        }

        private (string Display, IReadOnlyDictionary<string, string>? Labels) Names(string iri, string fallback)
        {
            var display = Repair(graph.Literal(iri, Rdfs + "label", "en")) ?? Repair(graph.Literal(iri, Rdfs + "label", null)) ?? fallback;
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var predicate in new[] { Skos + "prefLabel", Rdfs + "label" })
                foreach (var literal in graph.Literals(iri, predicate).Where(l => l.Language is not null))
                {
                    var text = Repair(literal.Value)!;
                    if (labels.Count < OntologyLimits.MaxLabels && !labels.ContainsKey(literal.Language!) && text != display)
                        labels[literal.Language!] = Clip(text, OntologyLimits.MaxDisplayNameLength)!;
                }
            return (display, labels.Count == 0 ? null : labels);
        }

        private string? Description(string iri) =>
            Clip(Repair(graph.Literal(iri, Rdfs + "comment", "en") ?? graph.Literal(iri, Rdfs + "comment", null)), OntologyLimits.MaxDescriptionLength);

        // P12-D3: text that is UTF-8 read as Windows-1252/Latin-1 ("TÃ i khoáº£n") is restored when that gives valid UTF-8.
        private string? Repair(string? text)
        {
            if (text is null || !text.Any(c => c is >= 'Â' and <= 'ô')) return text;
            var bytes = new byte[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c <= 'ÿ') bytes[i] = (byte)c;
                else if (Windows1252.TryGetValue(c, out var b)) bytes[i] = b;
                else return text;
            }
            // Some copies lost the 0xA0 continuation byte to a plain space ("TÃ i" for "Tài"): a space where a UTF-8
            // continuation byte must be is restored to 0xA0.
            for (var i = 0; i < bytes.Length; i++)
            {
                var continuations = bytes[i] switch { >= 0xC2 and <= 0xDF => 1, >= 0xE0 and <= 0xEF => 2, >= 0xF0 and <= 0xF4 => 3, _ => 0 };
                for (var k = 1; k <= continuations && i + k < bytes.Length; k++)
                    if (bytes[i + k] == 0x20) bytes[i + k] = 0xA0;
                    else if (bytes[i + k] is < 0x80 or > 0xBF) break;
            }
            try
            {
                var fixedText = new UTF8Encoding(false, true).GetString(bytes);
                if (fixedText == text) return text;
                repaired++;
                return fixedText;
            }
            catch (DecoderFallbackException)
            {
                return text;
            }
        }

        private void Warn(string message)
        {
            if (warnings.Count < MaxWarnings) warnings.Add(message);
        }
    }

    private static readonly Dictionary<char, byte> Windows1252 = new()
    {
        ['€'] = 0x80,
        ['‚'] = 0x82,
        ['ƒ'] = 0x83,
        ['„'] = 0x84,
        ['…'] = 0x85,
        ['†'] = 0x86,
        ['‡'] = 0x87,
        ['ˆ'] = 0x88,
        ['‰'] = 0x89,
        ['Š'] = 0x8A,
        ['‹'] = 0x8B,
        ['Œ'] = 0x8C,
        ['Ž'] = 0x8E,
        ['‘'] = 0x91,
        ['’'] = 0x92,
        ['“'] = 0x93,
        ['”'] = 0x94,
        ['•'] = 0x95,
        ['–'] = 0x96,
        ['—'] = 0x97,
        ['˜'] = 0x98,
        ['™'] = 0x99,
        ['š'] = 0x9A,
        ['›'] = 0x9B,
        ['œ'] = 0x9C,
        ['ž'] = 0x9E,
        ['Ÿ'] = 0x9F
    };

    private static List<string> TemplateColumns(string template) =>
        [.. TemplateColumn().Matches(template).Select(match => match.Groups[1].Value)];

    // The part after the last '/' or '#': the local name of an IRI.
    public static string LocalName(string iri)
    {
        var index = Math.Max(iri.LastIndexOf('/'), iri.LastIndexOf('#'));
        index = Math.Max(index, iri.LastIndexOf(':'));
        return index >= 0 && index < iri.Length - 1 ? iri[(index + 1)..] : iri;
    }

    // Property IRIs are often <…/Class/property_name>; the label is the snake name.
    private static string PropertyLocalName(string iri) => LocalName(iri);

    // Phase 13 (P13-D1): the name as the model writes it, with characters outside [A-Za-z0-9_] turned into '_'.
    public static string Name(string value)
    {
        var name = NonAlphanumeric().Replace(value, "_").Trim('_');
        if (name.Length == 0) return "item";
        if (!char.IsAsciiLetter(name[0])) name = "n" + name;
        return name.Length > OntologyLimits.MaxNameLength ? name[..OntologyLimits.MaxNameLength] : name;
    }

    // BikeModel → bike_model (the "many" side of a link, like the model's snake property names).
    public static string Snake(string value) => Name(PascalBoundary().Replace(value, "$1_$2")).ToLowerInvariant();

    // snake_case, PascalCase or kebab-case → camelCase.
    public static string Camel(string value)
    {
        var parts = NonAlphanumeric().Split(value).Where(part => part.Length > 0).ToList();
        if (parts.Count == 0) return "item";
        var builder = new StringBuilder();
        foreach (var part in parts)
            builder.Append(builder.Length == 0 ? char.ToLowerInvariant(part[0]) + part[1..] : char.ToUpperInvariant(part[0]) + part[1..]);
        var name = builder.ToString();
        if (!char.IsAsciiLetter(name[0])) name = "n" + name;
        name = char.ToLowerInvariant(name[0]) + name[1..];
        return name.Length > OntologyLimits.MaxNameLength ? name[..OntologyLimits.MaxNameLength] : name;
    }

    private static string Plural(string name) =>
        name.EndsWith('y') && name.Length > 1 && !"aeiou".Contains(name[^2]) ? name[..^1] + "ies"
        : name.EndsWith('s') || name.EndsWith('x') || name.EndsWith("ch", StringComparison.Ordinal) ? name + "es"
        : name + "s";

    private static string UniqueName(string name, ISet<string> taken)
    {
        var candidate = name;
        for (var i = 2; !taken.Add(candidate); i++) candidate = $"{name}{i}";
        return candidate;
    }

    private static string? Clip(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    [GeneratedRegex("\\{([^}]+)\\}")]
    private static partial Regex TemplateColumn();

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NonAlphanumeric();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex PascalBoundary();

    private sealed class Graph
    {
        private readonly Dictionary<string, List<TurtleTriple>> bySubject;
        public IReadOnlyList<TurtleTriple> Triples { get; }

        public Graph(IReadOnlyList<TurtleTriple> triples)
        {
            Triples = triples;
            bySubject = triples.GroupBy(t => t.Subject.Value).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        }

        private IEnumerable<TurtleTriple> Of(string subject) => bySubject.TryGetValue(subject, out var list) ? list : [];

        public IEnumerable<string> SubjectsOfType(string type) => Triples
            .Where(t => t.Predicate == TurtleReader.RdfType && t.Object.Value == type && t.Subject.Kind == TurtleTermKind.Iri)
            .Select(t => t.Subject.Value).Distinct(StringComparer.Ordinal);

        public string? Iri(string subject, string predicate) =>
            Of(subject).FirstOrDefault(t => t.Predicate == predicate && t.Object.Kind == TurtleTermKind.Iri)?.Object.Value;

        public string? Node(string subject, string predicate) => Nodes(subject, predicate).FirstOrDefault();

        public IEnumerable<string> Nodes(string subject, string predicate) =>
            Of(subject).Where(t => t.Predicate == predicate && t.Object.Kind is TurtleTermKind.BlankNode or TurtleTermKind.Iri).Select(t => t.Object.Value);

        public IEnumerable<TurtleTerm> Literals(string subject, string predicate) =>
            Of(subject).Where(t => t.Predicate == predicate && t.Object.Kind == TurtleTermKind.Literal).Select(t => t.Object);

        // The literal in the language (or the first one when language is null or missing).
        public string? Literal(string subject, string predicate, string? language)
        {
            var literals = Literals(subject, predicate).ToList();
            return (language is null ? null : literals.FirstOrDefault(l => l.Language == language))?.Value
                ?? (language is null ? literals.FirstOrDefault()?.Value : null);
        }

        public string? LiteralByLocalName(string subject, string localName) =>
            Of(subject).FirstOrDefault(t => t.Object.Kind == TurtleTermKind.Literal && LocalName(t.Predicate) == localName)?.Object.Value;
    }
}
