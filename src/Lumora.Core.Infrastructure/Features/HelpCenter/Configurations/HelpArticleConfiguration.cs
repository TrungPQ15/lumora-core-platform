using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class HelpArticleConfiguration : IEntityTypeConfiguration<HelpArticleEntity>
{
    public void Configure(EntityTypeBuilder<HelpArticleEntity> builder)
    {
        builder.ToTable(HelpCenterTableNames.Articles, table =>
            table.HasCheckConstraint("CK_HelpArticles_Version", "\"Version\" > 0"));
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Category).HasConversion<string>().HasMaxLength(30);
        builder.Property(value => value.Slug).HasMaxLength(100).IsRequired();
        builder.HasIndex(value => value.Slug).IsUnique();
        builder.Property(value => value.TitleJson).HasColumnType("jsonb").IsRequired();
        builder.Property(value => value.SummaryJson).HasColumnType("jsonb").IsRequired();
        builder.Property(value => value.BodyJson).HasColumnType("jsonb").IsRequired();
        builder.Property(value => value.Version).IsConcurrencyToken();
        builder.HasIndex(value => new { value.IsPublished, value.Category, value.SortOrder });
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
