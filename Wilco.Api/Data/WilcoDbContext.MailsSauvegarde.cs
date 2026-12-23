using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Backup mails: a run of a scheduled backup is only processed once (sent, discarded by the setting or
///     failed), through its stable key.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<BackupMailRow> BackupMails => Set<BackupMailRow>();
}

/// <summary>Processed run: datacenter, backup, planned time; when, and what was done with it (sent, discarded, failed).</summary>
internal sealed class BackupMailRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string JobId { get; set; }
    public DateTimeOffset ScheduledAt { get; set; }
    public DateTimeOffset HandledAt { get; set; }
    public required string Outcome { get; set; }

    /// <summary>Stable key of the run (<c>BackupMailRules.Key</c>): UPID of the first task, or backup and planned time if it did not take place.</summary>
    public string RunKey { get; set; } = "";

    /// <summary>Outcome of the run ("Ok", "Warning", "Failed", "Missed"), for the report mail; null: old run.</summary>
    public string? Result { get; set; }
}

internal sealed class BackupMailRowConfiguration : IEntityTypeConfiguration<BackupMailRow>
{
    public void Configure(EntityTypeBuilder<BackupMailRow> builder)
    {
        builder.ToTable("backup_mails");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.Outcome).HasMaxLength(500);
        builder.Property(x => x.RunKey).HasMaxLength(200);
        builder.Property(x => x.Result).HasMaxLength(16);
        builder.HasIndex(x => x.RunKey).IsUnique();
        builder.HasIndex(x => new { x.DatacenterId, x.JobId, x.ScheduledAt });
    }
}
