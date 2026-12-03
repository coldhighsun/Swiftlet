using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swiftlet.Domain.Drafts;

namespace Swiftlet.Infrastructure.Persistence.Configurations;

/// <summary>
/// EF Core mapping of <see cref="LocalDraft"/>.
/// </summary>
internal sealed class LocalDraftConfiguration : IEntityTypeConfiguration<LocalDraft>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<LocalDraft> builder)
    {
        builder.ToTable("LocalDrafts");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.AccountId).IsRequired();
        builder.Property(d => d.Subject).IsRequired();
        builder.Property(d => d.Recipients).IsRequired();
        builder.Property(d => d.Preview).IsRequired().HasDefaultValue(string.Empty);
        builder.Property(d => d.HasAttachments).IsRequired().HasDefaultValue(false);
        builder.Property(d => d.UpdatedAt).IsRequired();
        builder.Property(d => d.Content).IsRequired();
        builder.HasIndex(d => d.AccountId);
    }
}
