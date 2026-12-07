using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations
{
    public sealed class TenantNavigationLayoutConfiguration : IEntityTypeConfiguration<TenantNavigationLayoutEntity>
    {
        public void Configure(EntityTypeBuilder<TenantNavigationLayoutEntity> builder)
        {
            builder.ToTable("TenantNavigationLayouts");
            builder.HasKey(layout => layout.TenantId);
            builder.Property(layout => layout.TenantId).ValueGeneratedNever();
            builder.Property(layout => layout.GroupsJson).HasColumnType("jsonb").IsRequired();
            builder.HasOne<TenantEntity>().WithOne().HasForeignKey<TenantNavigationLayoutEntity>(layout => layout.TenantId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}

namespace Lumora.Core.Infrastructure.Repositories
{
    public sealed class TenantNavigationLayoutRepository(CoreDbContext context) : ITenantNavigationLayoutRepository
    {
        private DbSet<TenantNavigationLayoutEntity> Layouts => context.Set<TenantNavigationLayoutEntity>();

        public Task<TenantNavigationLayoutEntity?> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Layouts.AsTracking().SingleOrDefaultAsync(layout => layout.TenantId == tenantId, cancellationToken);

        public void Add(TenantNavigationLayoutEntity layout) => Layouts.Add(layout);

        public void Remove(TenantNavigationLayoutEntity layout) => Layouts.Remove(layout);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
    }
}
