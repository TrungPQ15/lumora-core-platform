namespace Lumora.Core.Application.Features.Agents.Contracts;

/// <summary>Requests a short-lived create-only upload for a chat attachment.</summary>
public sealed record CreateChatAttachmentRequest(string FileName, string ContentType, long SizeBytes, Guid? SessionId = null);

/// <summary>Ephemeral upload capability; never persist the URL in messages or metadata.</summary>
public sealed record ChatAttachmentUploadResponse(Guid Id, string UploadUrl, DateTimeOffset ExpiresAt);

/// <summary>Safe attachment metadata; download requires the owning chat scope.</summary>
public sealed record ChatAttachmentResponse(Guid Id, string FileName, string ContentType, long SizeBytes);

public sealed record ChatBlobProperties(long SizeBytes, string ContentType, string ETag);
public sealed record ChatAttachmentContent(byte[] Bytes, string FileName, string ContentType);

// A table derived from a workbook attachment (one per sheet), readable as CSV.
public sealed record ChatAttachmentTextResponse(string Text, bool Truncated);

public sealed record ChatAttachmentTableResponse(Guid Id, string Name, long SizeBytes);
