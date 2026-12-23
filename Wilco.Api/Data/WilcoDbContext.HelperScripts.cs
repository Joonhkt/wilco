using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Kept Helper-Scripts catalogue: read again in the background every night, never when the New LXC window opens.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<HelperScriptCatalogRow> HelperScriptCatalog => Set<HelperScriptCatalogRow>();
}

/// <summary>Last successful reading of the catalogue (a single row, no. 1): retained LXC scripts and address read.</summary>
internal sealed class HelperScriptCatalogRow
{
    public int Id { get; set; } = 1;
    public DateTimeOffset ReadAt { get; set; }
    public string Source { get; set; } = "";

    /// <summary>Scripts (list of <see cref="Entities.Models.HelperScriptDto" />, JSON).</summary>
    public string ScriptsJson { get; set; } = "[]";
}

internal sealed class HelperScriptCatalogRowConfiguration : IEntityTypeConfiguration<HelperScriptCatalogRow>
{
    public void Configure(EntityTypeBuilder<HelperScriptCatalogRow> builder)
    {
        builder.ToTable("helper_script_catalog");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Source).HasMaxLength(500);
        builder.Property(x => x.ScriptsJson).HasColumnType("jsonb");
    }
}
