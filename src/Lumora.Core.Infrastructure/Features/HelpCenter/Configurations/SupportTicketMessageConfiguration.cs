using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class SupportTicketMessageConfiguration : IEntityTypeConfiguration<SupportTicketMessageEntity>
{
    public void Configure(EntityTypeBuilder<SupportTicketMessageEntity> builder)
    {
        builder.ToTable(HelpCenterTableNames.SupportTicketMessages);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Body).HasMaxLength(5000).IsRequired();
        builder.HasIndex(value => new { value.TicketId, value.CreatedAt });
        // Restrict keeps the conversation intact; deleting a user is already blocked while related data exists.
        builder.HasOne(value => value.Author).WithMany().HasForeignKey(value => value.AuthorUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
