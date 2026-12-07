namespace Lumora.Core.Domain.Enums;

public enum OntologyPackVersionStatus
{
    Draft = 1,
    Published = 2
}

// How prominently a pack or type is shown in apps; Hidden is not shown but still usable.
public enum OntologyVisibility
{
    Normal = 1,
    Prominent = 2,
    Hidden = 3
}

// One row kind per definition in a pack version. Properties live inside their object type.
public enum OntologyDefinitionKind
{
    ValueType = 1,
    ObjectType = 2,
    LinkType = 3,
    ActionType = 4,
    Function = 5,
    Datasource = 6,
    Interface = 7,
    Automation = 8
}

public enum OntologyBaseType
{
    String = 1,
    Integer = 2,
    Long = 3,
    Decimal = 4,
    Boolean = 5,
    Date = 6,
    Timestamp = 7,
    Json = 8,
    FileReference = 9,
    ObjectReference = 10
}

public enum OntologyTypeStatus
{
    Experimental = 1,
    Active = 2,
    Deprecated = 3
}

public enum OntologyLinkCardinality
{
    OneToOne = 1,
    OneToMany = 2,
    ManyToMany = 3
}

// Who must confirm before an action applies. Agents may only propose actions that require confirmation.
public enum OntologyActionConfirmation
{
    None = 1,
    UserConfirms = 2,
    ApproverConfirms = 3
}

public enum OntologyActionRuleKind
{
    CreateObject = 1,
    ModifyObject = 2,
    DeleteObject = 3,
    AddLink = 4,
    RemoveLink = 5,
    CallFunction = 6
}

public enum OntologyCriterionOperator
{
    Equals = 1,
    NotEquals = 2,
    GreaterThan = 3,
    LessThan = 4,
    IsSet = 5
}

// Where objects of a type come from (see docs/ontology/ontology-language.md#datasource-binding).
public enum OntologyBackingSourceKind
{
    System = 1,
    Native = 2,
    File = 3,
    External = 4,
    // Phase 12: tables of a relational database described by an R2RML mapping (SQL queries per object type).
    Sql = 5
}

public enum OntologySourceFileStatus
{
    Uploaded = 1,
    Indexed = 2,
    Failed = 3,
    // Large files wait for the background indexer, then show Indexing while it runs.
    Queued = 4,
    Indexing = 5
}

public enum OntologyActionProposalStatus
{
    Pending = 1,
    Applied = 2,
    Rejected = 3,
    Expired = 4,
    Failed = 5,
    // The reply that proposed it failed, so the person was never asked to decide.
    Cancelled = 6
}

public enum OntologyActionLogKind
{
    Apply = 1,
    Revert = 2
}

// Automations (Phase 8, P8-D5).
public enum OntologyAutomationTriggerKind
{
    // A UTC cron schedule ("m h dom mon dow").
    Schedule = 1,
    // An object of a type was created, modified or deleted by an action.
    ObjectChanged = 2,
    // An action type was applied.
    ActionApplied = 3
}

public enum OntologyAutomationEffectKind
{
    RunAction = 1,
    Notify = 2,
    Webhook = 3,
    // Starts a session of an agent with inputs from the trigger (Phase 16, Palantir's Agent effect in Automate).
    RunAgent = 4,
    // Sends an event into an open session of an agent that an automation started (Phase 16, Palantir's "Send event to
    // session"); the agent continues from it.
    SendSessionEvent = 5
}

public enum OntologyAutomationRunStatus
{
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    // Not run: the automation was disabled, removed, or its principal lost access.
    Skipped = 5
}

// Phase 13 (P13-D2): what a person may do with one ontology, as the earlier product names them (ONTO_VIEW, ONTO_MANAGE,
// ONTO_PUBLISH, ONTO_DELETE, ONTO_SHARE). A share grants them; the owner and CAN_MANAGE_ONTOLOGY have all.
[Flags]
public enum OntologyPackPermission
{
    None = 0,
    View = 1,
    Manage = 2,
    Publish = 4,
    Delete = 8,
    Share = 16,
    All = View | Manage | Publish | Delete | Share
}
