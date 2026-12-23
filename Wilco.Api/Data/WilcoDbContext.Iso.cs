using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     ISOs downloaded by URL: the original address and the checksum of each volume of a datacenter, to download it again elsewhere
///     ("Download to another datacenter", ⋯ menu of the ISO page).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<IsoSourceRow> IsoSources => Set<IsoSourceRow>();
}

/// <summary>Original address of an ISO downloaded by URL ("stockage:iso/nom" volume); the last one wins.</summary>
internal sealed class IsoSourceRow
{
    public string DatacenterId { get; set; } = "";
    public string VolId { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Checksum { get; set; }
    public DateTimeOffset DownloadedAt { get; set; }
}

internal sealed class IsoSourceRowConfiguration : IEntityTypeConfiguration<IsoSourceRow>
{
    public void Configure(EntityTypeBuilder<IsoSourceRow> builder)
    {
        builder.ToTable("iso_sources");
        builder.HasKey(x => new { x.DatacenterId, x.VolId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.VolId).HasMaxLength(300);
        builder.Property(x => x.Url).HasMaxLength(2000);
        builder.Property(x => x.Checksum).HasMaxLength(64);
    }
}
