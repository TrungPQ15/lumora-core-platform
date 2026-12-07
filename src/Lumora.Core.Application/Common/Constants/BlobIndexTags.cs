namespace Lumora.Core.Application.Common.Constants;

/// <summary>
/// Blob index tags on stored files, for storage lifecycle rules (for example: delete blobs tagged
/// <c>state=released</c> after a day). Values hold no names, users or content; only the file purpose and its state.
/// </summary>
public static class BlobIndexTags
{
    public const string Purpose = "purpose";
    public const string State = "state";

    // The file (original or derived) is in use.
    public const string StateAvailable = "available";
    // No record uses the file any more; its bytes are being deleted. A blob left with this tag is safe to delete.
    public const string StateReleased = "released";
}
