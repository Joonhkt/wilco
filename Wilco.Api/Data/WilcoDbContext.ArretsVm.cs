using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     VM stopped by an operation that must start it again (disk move, restore, container conversion): noted before the stop, it survives
///     the interruption of the job. The row goes away once the VM is started again, or left off on purpose.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<GuestStopRow> GuestStops => Set<GuestStopRow>();
}

internal sealed class GuestStopRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Name { get; set; }
    public required string Node { get; set; }

    /// <summary>Job that stops the VM.</summary>
    public string? JobId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class GuestStopRowConfiguration : IEntityTypeConfiguration<GuestStopRow>
{
    public void Configure(EntityTypeBuilder<GuestStopRow> builder)
    {
        builder.ToTable("guest_stops");
        builder.HasKey(x => new { x.DatacenterId, x.VmId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(256);
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.Property(x => x.JobId).HasMaxLength(64);
    }
}
