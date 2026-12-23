using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Backups paused by a node maintenance: resumed at "Check", even by a later maintenance.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<BackupPauseRow> BackupPauses => Set<BackupPauseRow>();
}

/// <summary>A backup disabled by a maintenance: datacenter, node, backup, maintenance job, pause and resume.</summary>
internal sealed class BackupPauseRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public required string JobId { get; set; }
    public required string MaintenanceJobId { get; set; }
    public DateTimeOffset PausedAt { get; set; }
    public DateTimeOffset? ResumedAt { get; set; }
}

internal sealed class BackupPauseRowConfiguration : IEntityTypeConfiguration<BackupPauseRow>
{
    public void Configure(EntityTypeBuilder<BackupPauseRow> builder)
    {
        builder.ToTable("backup_pauses");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.MaintenanceJobId).HasMaxLength(64);
        builder.HasIndex(x => new { x.DatacenterId, x.Node, x.ResumedAt });
    }
}
