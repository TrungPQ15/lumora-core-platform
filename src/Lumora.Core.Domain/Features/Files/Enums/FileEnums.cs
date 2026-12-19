namespace Lumora.Core.Domain.Enums;

// Why a file was uploaded; the records that use it (attachments, knowledge, pack sources) point at it by id.
public enum FilePurpose
{
    ChatAttachment = 1,
    GroupAttachment = 2,
    Knowledge = 3,
    PackSource = 4,
    // Phase 12: an ontology's uploaded OWL/Turtle model and its R2RML mapping.
    OntologyModel = 5,
    OntologyMapping = 6,
    // 2026-12-19: a photo or file of a Messenger or Telegram conversation.
    ChannelAttachment = 7
}

public enum FileStatus
{
    // A direct upload was granted and its bytes are not verified yet.
    Pending = 1,
    Available = 2,
    Deleted = 3
}

public enum FileArtifactKind
{
    // One sheet of a spreadsheet as UTF-8 CSV.
    Table = 1,
    // Extracted text.
    Text = 2
}

public enum FileArtifactStatus
{
    Ready = 1,
    Failed = 2
}
