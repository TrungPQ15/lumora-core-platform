namespace Lumora.Core.Domain.Enums;

public enum KnowledgeFileStatus
{
    Uploaded = 0,
    QueuedForIngestion = 1,
    Ingesting = 2,
    Indexed = 3,
    Failed = 4,
    Deleted = 5
}