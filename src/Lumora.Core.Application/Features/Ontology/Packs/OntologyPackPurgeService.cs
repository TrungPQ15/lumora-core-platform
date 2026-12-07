using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public sealed record OntologyPackPurgeResponse(int Objects, int SourceFiles, int Edits, int Proposals);

public interface IOntologyPackPurgeService
{
    // Deletes an archived pack's data: source files (and their bytes), objects, edit patches and proposals. The pack's
    // definitions and the append-only action log stay. Needs ONTO_DELETE; refused while agents use the pack.
    Task<Result<OntologyPackPurgeResponse>> PurgeDataAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
}

public sealed class OntologyPackPurgeService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IOntologySourceFileRepository sourceFiles,
    IOntologyObjectRepository objects,
    IOntologyActionRepository actions,
    IAgentRepository agents,
    IFileService files,
    IAuditLogWriter auditLogWriter,
    ILogger<OntologyPackPurgeService> logger) : IOntologyPackPurgeService
{
    public async Task<Result<OntologyPackPurgeResponse>> PurgeDataAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        // Phase 13: purging needs ONTO_DELETE (the owner, CAN_MANAGE_ONTOLOGY or a share).
        var (pack, _, denied) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Delete, cancellationToken);
        if (denied is not null) return Result<OntologyPackPurgeResponse>.Failure(denied);
        if (pack!.ArchivedAt is null) return Result<OntologyPackPurgeResponse>.Failure(OntologyErrors.PackNotArchived);
        var users = await agents.CountUsingPackAsync(tenantId, packId, cancellationToken);
        if (users > 0) return Result<OntologyPackPurgeResponse>.Failure(OntologyErrors.PackInUse(users));

        // Rows first, under the pack lock (no indexer or action runs in between); bytes after, never failing the purge.
        var counts = (Objects: 0, Edits: 0, Proposals: 0);
        var sources = await sourceFiles.ListAsync(tenantId, packId, cancellationToken);
        await objects.RunWithPackLockAsync(tenantId, packId, async token =>
        {
            counts.Objects = await objects.DeleteForPackAsync(tenantId, packId, token);
            (counts.Edits, counts.Proposals) = await actions.DeletePackStateAsync(tenantId, packId, token);
            foreach (var listed in sources)
                if (await sourceFiles.GetAsync(tenantId, packId, listed.Id, token) is { } tracked) sourceFiles.Remove(tracked);
            await sourceFiles.SaveChangesAsync(token);
        }, cancellationToken);
        foreach (var source in sources)
            await files.ReleaseAsync(tenantId, source.FileId, CancellationToken.None);

        var response = new OntologyPackPurgeResponse(counts.Objects, sources.Count, counts.Edits, counts.Proposals);
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, AuditActions.OntologyPackDataPurged,
                AuditEntityTypes.OntologyPack, packId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new { packId, response.Objects, response.SourceFiles, response.Edits, response.Proposals })),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Operation {Operation} failed. PackId={PackId}, ErrorType={ErrorType}", "AuditPackPurge", packId, exception.GetType().Name);
        }
        return Result<OntologyPackPurgeResponse>.Success(response);
    }
}
