using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Windows vulnerabilities (MSRC database): each monthly document read, reduced to the Windows systems (compact JSON), with its revision date; read
///     again only if it has been revised. Kept to show the last reading, dated, when MSRC no longer answers.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<MsrcDocumentRow> MsrcDocuments => Set<MsrcDocumentRow>();
}

/// <summary>A monthly MSRC document ("2026-Oct"): publication, revision read, reduced content (<see cref="Entities.Services.MsrcDocument" />).</summary>
internal sealed class MsrcDocumentRow
{
    public required string Id { get; set; }
    public DateTimeOffset Released { get; set; }
    public string Revised { get; set; } = "";
    public string Json { get; set; } = "";
    public DateTimeOffset ReadAt { get; set; }
}

internal sealed class MsrcDocumentRowConfiguration : IEntityTypeConfiguration<MsrcDocumentRow>
{
    public void Configure(EntityTypeBuilder<MsrcDocumentRow> builder)
    {
        builder.ToTable("msrc_documents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(32);
        builder.Property(x => x.Revised).HasMaxLength(64);
    }
}
