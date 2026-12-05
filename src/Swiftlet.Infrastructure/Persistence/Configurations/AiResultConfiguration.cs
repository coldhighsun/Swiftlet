using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swiftlet.Domain.Messages;

namespace Swiftlet.Infrastructure.Persistence.Configurations;

/// <summary>
/// EF Core mapping of <see cref="AiResultRow"/>. The same table is created in place for databases of earlier versions by
/// <see cref="SqliteSchemaInitializer"/>, so the two must agree.
/// </summary>
internal sealed class AiResultConfiguration : IEntityTypeConfiguration<AiResultRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AiResultRow> builder)
    {
        builder.ToTable("AiResults");
        builder.HasKey(r => new { r.MessageId, r.Task, r.Language });
        builder.Property(r => r.Html).HasConversion<CompressedHtmlConverter>();
        builder.HasOne<MailMessage>().WithMany().HasForeignKey(r => r.MessageId).OnDelete(DeleteBehavior.Cascade);
    }
}
