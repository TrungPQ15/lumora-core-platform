using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>
/// Legal documents of one owner: <c>tenantId</c> null is the platform's, otherwise a tenant's own documents.
/// </summary>
public interface ILegalDocumentRepository
{
    Task<IReadOnlyList<LegalDocumentDraftEntity>> ListDraftsAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken);
    Task<LegalDocumentDraftEntity?> GetDraftAsync(Guid? tenantId, LegalDocumentKind kind, string language, CancellationToken cancellationToken);
    Task AddDraftAsync(LegalDocumentDraftEntity draft, CancellationToken cancellationToken);
    void RemoveDrafts(IEnumerable<LegalDocumentDraftEntity> drafts);

    Task<LegalDocumentVersionEntity?> LatestVersionAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken);
    /// <summary>The highest version users must have accepted (0 when no published version asks for it).</summary>
    Task<int> RequiredVersionAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken);
    Task<IReadOnlyList<LegalDocumentVersionEntity>> ListVersionsAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken);
    Task<LegalDocumentVersionEntity?> GetVersionAsync(Guid? tenantId, LegalDocumentKind kind, int version, CancellationToken cancellationToken);
    Task<IReadOnlyList<LegalDocumentTextEntity>> ListTextsAsync(Guid versionId, CancellationToken cancellationToken);
    Task AddVersionAsync(LegalDocumentVersionEntity version, IEnumerable<LegalDocumentTextEntity> texts, CancellationToken cancellationToken);
    /// <summary>Removes (on save) a tenant's own versions and drafts of a document, so the tenant uses the platform's again.</summary>
    Task RemoveTenantDocumentAsync(Guid tenantId, LegalDocumentKind kind, CancellationToken cancellationToken);

    /// <summary>The highest version of each document of this owner the user has accepted.</summary>
    Task<IReadOnlyDictionary<LegalDocumentKind, int>> AcceptedVersionsAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
    Task AddAcceptanceAsync(LegalAcceptanceEntity acceptance, CancellationToken cancellationToken);
}
