using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     "Free the RAM": VMs whose balloon was inflated and not given back yet. Row written BEFORE inflating, erased after a successful
///     giving back; a row left after an API restart or a refused giving back (arming lost) becomes the Health item "Give the balloons back".
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<RamReclaimInflationRow> RamReclaimInflations => Set<RamReclaimInflationRow>();
}

/// <summary>An inflated balloon: VM, assigned RAM read at start, job that inflated it, who and when.</summary>
internal sealed class RamReclaimInflationRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Name { get; set; }
    public long MemoryMb { get; set; }
    public required string JobId { get; set; }
    public required string UserEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class RamReclaimInflationRowConfiguration : IEntityTypeConfiguration<RamReclaimInflationRow>
{
    public void Configure(EntityTypeBuilder<RamReclaimInflationRow> builder)
    {
        builder.ToTable("ram_reclaim_inflations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.HasIndex(x => new { x.DatacenterId, x.VmId }).IsUnique();
    }
}
