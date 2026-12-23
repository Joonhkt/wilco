using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     VM shut down by a maintenance, to start again: noted on its node like an evacuation, it survives
///     the interruption of the job; the way back of a later maintenance of this node starts it, then the row is closed.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<MaintenanceShutdownRow> MaintenanceShutdowns => Set<MaintenanceShutdownRow>();
}

internal sealed class MaintenanceShutdownRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public int VmId { get; set; }
    public required string Name { get; set; }
    public required string JobId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RestartedAt { get; set; }
}

internal sealed class MaintenanceShutdownRowConfiguration : IEntityTypeConfiguration<MaintenanceShutdownRow>
{
    public void Configure(EntityTypeBuilder<MaintenanceShutdownRow> builder)
    {
        builder.ToTable("maintenance_shutdowns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.Property(x => x.Name).HasMaxLength(256);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.HasIndex(x => new { x.DatacenterId, x.Node, x.RestartedAt });
    }
}
