using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Restore tests of a PBS backup: result kept, shown on the group; temporary VM to delete tracked.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<PbsRestoreTestRow> PbsRestoreTests => Set<PbsRestoreTestRow>();
}

internal sealed class PbsRestoreTestRow
{
    public required string Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string DatacenterName { get; set; }
    public required string ServerId { get; set; }
    public required string Store { get; set; }
    public required string Namespace { get; set; }
    public required string BackupType { get; set; }
    public required string BackupId { get; set; }
    public DateTimeOffset BackupTime { get; set; }
    public int TempVmId { get; set; }

    /// <summary>Marked name of the temporary VM (the only machine the test stops or deletes).</summary>
    public required string TempName { get; set; }

    public required string Node { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public PbsRestoreTestStatus Status { get; set; }
    public string Message { get; set; } = "";
    public bool Cleaned { get; set; }
    public string? JobId { get; set; }
    public required string By { get; set; }
}

internal sealed class PbsRestoreTestRowConfiguration : IEntityTypeConfiguration<PbsRestoreTestRow>
{
    public void Configure(EntityTypeBuilder<PbsRestoreTestRow> builder)
    {
        builder.ToTable("pbs_restore_tests");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(40);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.DatacenterName).HasMaxLength(128);
        builder.Property(x => x.ServerId).HasMaxLength(64);
        builder.Property(x => x.Store).HasMaxLength(128);
        builder.Property(x => x.Namespace).HasMaxLength(256);
        builder.Property(x => x.BackupType).HasMaxLength(8);
        builder.Property(x => x.BackupId).HasMaxLength(64);
        builder.Property(x => x.TempName).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Message).HasMaxLength(1000);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.By).HasMaxLength(256);
        builder.HasIndex(x => new { x.ServerId, x.Store, x.Namespace, x.BackupType, x.BackupId, x.StartedAt });
        builder.HasIndex(x => new { x.DatacenterId, x.Cleaned });
    }
}
