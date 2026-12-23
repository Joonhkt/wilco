using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Small Ceph disks gone to a temporary storage through "Relaunch by migration": noted before they leave, erased on their
///     return; a remaining row (failed return, API restarted in the middle of the round trip) is offered as "Put back in place".
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<QemuDiskAwayRow> QemuDisksAway => Set<QemuDiskAwayRow>();
}

/// <summary>A disk that left: VM, key ("efidisk0"), original storage ("ceph-vm") and temporary storage, when.</summary>
internal sealed class QemuDiskAwayRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Disk { get; set; }
    public required string Storage { get; set; }
    public required string Temporary { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class QemuDiskAwayRowConfiguration : IEntityTypeConfiguration<QemuDiskAwayRow>
{
    public void Configure(EntityTypeBuilder<QemuDiskAwayRow> builder)
    {
        builder.ToTable("qemu_disks_away");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Disk).HasMaxLength(32);
        builder.Property(x => x.Storage).HasMaxLength(100);
        builder.Property(x => x.Temporary).HasMaxLength(100);
        builder.HasIndex(x => new { x.DatacenterId, x.VmId, x.Disk }).IsUnique();
    }
}
