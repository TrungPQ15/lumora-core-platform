using Lumora.Core.Application.Features.Ontology.Functions;

namespace Lumora.Core.Application.Features.Ontology.Contracts;

// One LumoraOntology function an agent can be allowed to call. Clients localize labels by ApiName.
public sealed record OntologyFunctionResponse(
    string ApiName,
    string DisplayName,
    string Description,
    OntologyFunctionKind Kind)
{
    public static OntologyFunctionResponse From(OntologyFunctionDescriptor descriptor) =>
        new(descriptor.ApiName, descriptor.DisplayName, descriptor.Description, descriptor.Kind);
}
