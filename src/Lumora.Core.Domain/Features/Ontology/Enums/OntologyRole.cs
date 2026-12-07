namespace Lumora.Core.Domain.Enums;

// A person's role on one ontology, from their permissions on it (Phase 15, P15-D3): Owner may publish, Editor may
// manage, Viewer may view. Ordered: a higher role includes every right of the lower ones. Used by the Ontology
// Language (row security, restricted properties, automation notifications).
public enum OntologyRole
{
    Viewer = 1,
    Editor = 2,
    Owner = 3
}
