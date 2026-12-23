using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Recovery code of the vault: a single row, the encrypted copy (unbounded text: an SSH key is longer than a setting row).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<CoffreSecoursRow> CoffreSecours => Set<CoffreSecoursRow>();
}

internal sealed class CoffreSecoursRow
{
    public int Id { get; set; }
    public required string Value { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class CoffreSecoursRowConfiguration : IEntityTypeConfiguration<CoffreSecoursRow>
{
    public void Configure(EntityTypeBuilder<CoffreSecoursRow> builder)
    {
        builder.ToTable("coffre_secours");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Value).HasColumnType("text");
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}
