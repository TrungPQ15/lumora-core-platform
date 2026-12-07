using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations
{
    public sealed class LegalDocumentDraftConfiguration : IEntityTypeConfiguration<LegalDocumentDraftEntity>
    {
        public void Configure(EntityTypeBuilder<LegalDocumentDraftEntity> builder)
        {
            builder.ToTable("LegalDocumentDrafts");
            builder.HasKey(draft => draft.Id);
            builder.Property(draft => draft.Id).ValueGeneratedNever();
            builder.Property(draft => draft.Language).HasMaxLength(10).IsRequired();
            builder.Property(draft => draft.Title).HasMaxLength(LegalDocumentDraftEntity.MaxTitleLength).IsRequired();
            builder.Property(draft => draft.Body).HasColumnType("text").IsRequired();
            builder.HasIndex(draft => new { draft.TenantId, draft.Kind, draft.Language }).IsUnique().AreNullsDistinct(false);
            builder.HasOne<TenantEntity>().WithMany().HasForeignKey(draft => draft.TenantId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public sealed class LegalDocumentVersionConfiguration : IEntityTypeConfiguration<LegalDocumentVersionEntity>
    {
        public void Configure(EntityTypeBuilder<LegalDocumentVersionEntity> builder)
        {
            builder.ToTable("LegalDocumentVersions");
            builder.HasKey(version => version.Id);
            builder.Property(version => version.Id).ValueGeneratedNever();
            builder.Property(version => version.Note).HasMaxLength(LegalDocumentVersionEntity.MaxNoteLength);
            builder.HasIndex(version => new { version.TenantId, version.Kind, version.Version }).IsUnique().AreNullsDistinct(false);
            builder.HasOne<TenantEntity>().WithMany().HasForeignKey(version => version.TenantId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public sealed class LegalDocumentTextConfiguration : IEntityTypeConfiguration<LegalDocumentTextEntity>
    {
        public void Configure(EntityTypeBuilder<LegalDocumentTextEntity> builder)
        {
            builder.ToTable("LegalDocumentTexts");
            builder.HasKey(text => text.Id);
            builder.Property(text => text.Id).ValueGeneratedNever();
            builder.Property(text => text.Language).HasMaxLength(10).IsRequired();
            builder.Property(text => text.Title).HasMaxLength(LegalDocumentDraftEntity.MaxTitleLength).IsRequired();
            builder.Property(text => text.Body).HasColumnType("text").IsRequired();
            builder.HasIndex(text => new { text.VersionId, text.Language }).IsUnique();
            builder.HasOne<LegalDocumentVersionEntity>().WithMany().HasForeignKey(text => text.VersionId).OnDelete(DeleteBehavior.Cascade);
        }
    }

    public sealed class LegalAcceptanceConfiguration : IEntityTypeConfiguration<LegalAcceptanceEntity>
    {
        public void Configure(EntityTypeBuilder<LegalAcceptanceEntity> builder)
        {
            builder.ToTable("LegalAcceptances");
            builder.HasKey(acceptance => acceptance.Id);
            builder.Property(acceptance => acceptance.Id).ValueGeneratedNever();
            builder.HasIndex(acceptance => new { acceptance.UserId, acceptance.TenantId, acceptance.Kind, acceptance.Version })
                .IsUnique().AreNullsDistinct(false);
            builder.HasOne<TenantEntity>().WithMany().HasForeignKey(acceptance => acceptance.TenantId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne<UserEntity>().WithMany().HasForeignKey(acceptance => acceptance.UserId).OnDelete(DeleteBehavior.Cascade);
        }
    }
}

namespace Lumora.Core.Infrastructure.Repositories
{
    public sealed class LegalDocumentRepository(CoreDbContext context) : ILegalDocumentRepository
    {
        private DbSet<LegalDocumentDraftEntity> Drafts => context.Set<LegalDocumentDraftEntity>();
        private DbSet<LegalDocumentVersionEntity> Versions => context.Set<LegalDocumentVersionEntity>();
        private DbSet<LegalDocumentTextEntity> Texts => context.Set<LegalDocumentTextEntity>();
        private DbSet<LegalAcceptanceEntity> Acceptances => context.Set<LegalAcceptanceEntity>();

        public async Task<IReadOnlyList<LegalDocumentDraftEntity>> ListDraftsAsync(Guid? tenantId, LegalDocumentKind kind,
            CancellationToken cancellationToken) =>
            await Drafts.AsTracking().Where(draft => draft.TenantId == tenantId && draft.Kind == kind).ToListAsync(cancellationToken);

        public Task<LegalDocumentDraftEntity?> GetDraftAsync(Guid? tenantId, LegalDocumentKind kind, string language,
            CancellationToken cancellationToken) =>
            Drafts.AsTracking().SingleOrDefaultAsync(
                draft => draft.TenantId == tenantId && draft.Kind == kind && draft.Language == language, cancellationToken);

        public async Task AddDraftAsync(LegalDocumentDraftEntity draft, CancellationToken cancellationToken) =>
            await Drafts.AddAsync(draft, cancellationToken);

        public void RemoveDrafts(IEnumerable<LegalDocumentDraftEntity> drafts) => Drafts.RemoveRange(drafts);

        public Task<LegalDocumentVersionEntity?> LatestVersionAsync(Guid? tenantId, LegalDocumentKind kind,
            CancellationToken cancellationToken) =>
            Versions.AsNoTracking().Where(version => version.TenantId == tenantId && version.Kind == kind)
                .OrderByDescending(version => version.Version).FirstOrDefaultAsync(cancellationToken);

        public async Task<int> RequiredVersionAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken) =>
            await Versions.Where(version => version.TenantId == tenantId && version.Kind == kind && version.RequiresAcceptance)
                .MaxAsync(version => (int?)version.Version, cancellationToken) ?? 0;

        public async Task<IReadOnlyList<LegalDocumentVersionEntity>> ListVersionsAsync(Guid? tenantId, LegalDocumentKind kind,
            CancellationToken cancellationToken) =>
            await Versions.AsNoTracking().Where(version => version.TenantId == tenantId && version.Kind == kind)
                .OrderByDescending(version => version.Version).ToListAsync(cancellationToken);

        public Task<LegalDocumentVersionEntity?> GetVersionAsync(Guid? tenantId, LegalDocumentKind kind, int version,
            CancellationToken cancellationToken) =>
            Versions.AsNoTracking().SingleOrDefaultAsync(
                item => item.TenantId == tenantId && item.Kind == kind && item.Version == version, cancellationToken);

        public async Task<IReadOnlyList<LegalDocumentTextEntity>> ListTextsAsync(Guid versionId, CancellationToken cancellationToken) =>
            await Texts.AsNoTracking().Where(text => text.VersionId == versionId).ToListAsync(cancellationToken);

        public async Task AddVersionAsync(LegalDocumentVersionEntity version, IEnumerable<LegalDocumentTextEntity> texts,
            CancellationToken cancellationToken)
        {
            await Versions.AddAsync(version, cancellationToken);
            await Texts.AddRangeAsync(texts, cancellationToken);
        }

        public async Task RemoveTenantDocumentAsync(Guid tenantId, LegalDocumentKind kind, CancellationToken cancellationToken)
        {
            // Removed when the caller saves. Acceptances stay as the record of what members agreed to.
            var versions = await Versions.AsTracking().Where(version => version.TenantId == tenantId && version.Kind == kind)
                .ToListAsync(cancellationToken);
            var versionIds = versions.Select(version => version.Id).ToArray();
            Texts.RemoveRange(await Texts.AsTracking().Where(text => versionIds.Contains(text.VersionId)).ToListAsync(cancellationToken));
            Versions.RemoveRange(versions);
            Drafts.RemoveRange(await Drafts.AsTracking().Where(draft => draft.TenantId == tenantId && draft.Kind == kind)
                .ToListAsync(cancellationToken));
        }

        public async Task<IReadOnlyDictionary<LegalDocumentKind, int>> AcceptedVersionsAsync(Guid userId, Guid? tenantId,
            CancellationToken cancellationToken)
        {
            var rows = await Acceptances.AsNoTracking().Where(acceptance => acceptance.UserId == userId && acceptance.TenantId == tenantId)
                .GroupBy(acceptance => acceptance.Kind)
                .Select(group => new { Kind = group.Key, Version = group.Max(acceptance => acceptance.Version) })
                .ToListAsync(cancellationToken);
            return rows.ToDictionary(row => row.Kind, row => row.Version);
        }

        public async Task AddAcceptanceAsync(LegalAcceptanceEntity acceptance, CancellationToken cancellationToken) =>
            await Acceptances.AddAsync(acceptance, cancellationToken);
    }
}
