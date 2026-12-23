using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Local disks of an evacuated VM, copied to another storage: their original storage, where "Bring back" sends them back.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<EvacuationDiskRow> EvacuationDisks => Set<EvacuationDiskRow>();
}

/// <summary>A disk of an evacuation: disk key ("scsi1") and original storage ("local-lvm").</summary>
internal sealed class EvacuationDiskRow
{
    public long Id { get; set; }
    public long EvacuationId { get; set; }
    public required string Disk { get; set; }
    public required string Storage { get; set; }
}

internal sealed class EvacuationDiskRowConfiguration : IEntityTypeConfiguration<EvacuationDiskRow>
{
    public void Configure(EntityTypeBuilder<EvacuationDiskRow> builder)
    {
        builder.ToTable("evacuation_disks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Disk).HasMaxLength(32);
        builder.Property(x => x.Storage).HasMaxLength(100);
        builder.HasOne<EvacuationRow>().WithMany().HasForeignKey(x => x.EvacuationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.EvacuationId);
    }
}
