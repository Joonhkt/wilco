using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Reports in the database, written every time: passes of each
///     report per datacenter, vulnerabilities seen in each VM (first and last time, fixed on), backup coverage per VM and per day.
///     Purged beyond the configured retention (<c>rapports.historique.jours</c>).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ReportRunRow> ReportRuns => Set<ReportRunRow>();
    internal DbSet<ReportRunItemRow> ReportRunItems => Set<ReportRunItemRow>();
    internal DbSet<VulnerabilityFindingRow> VulnerabilityFindings => Set<VulnerabilityFindingRow>();
    internal DbSet<BackupCoverageDayRow> BackupCoverageDays => Set<BackupCoverageDayRow>();
}

/// <summary>
///     A state of a report on a datacenter: a pass with the same result (same hash, same status) extends the run (<see cref="ConfirmedAt" />,
///     <see cref="Reads" />) instead of writing a new one.
/// </summary>
internal sealed class ReportRunRow
{
    public long Id { get; set; }

    /// <summary>Rapport (<see cref="Entities.Models.ReportHistoryKind" />, en texte).</summary>
    public required string Kind { get; set; }

    public required string DatacenterId { get; set; }
    public string DatacenterName { get; set; } = "";

    /// <summary>Start and end of the first pass of this state.</summary>
    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset EndedAt { get; set; }

    /// <summary>Last pass with the same result.</summary>
    public DateTimeOffset ConfirmedAt { get; set; }

    public int Reads { get; set; } = 1;

    /// <summary><see cref="Entities.Models.ReportRunStatus" />.</summary>
    public int Status { get; set; }

    /// <summary>Hash of the result (counters, rows, snapshot): says whether a pass changes the state.</summary>
    public string Hash { get; set; } = "";

    /// <summary>Counters (JSON of a name → number dictionary).</summary>
    public string Summary { get; set; } = "{}";

    /// <summary>Whole report of the datacenter (JSON of the DTO), served right away after a restart; null: no snapshot for this report.</summary>
    public string? Snapshot { get; set; }

    public string? Error { get; set; }
}

/// <summary>A row of a run (a VM, a node): key, name, state and detail in JSON.</summary>
internal sealed class ReportRunItemRow
{
    public long Id { get; set; }
    public long RunId { get; set; }
    public required string Key { get; set; }
    public string Json { get; set; } = "{}";
}

/// <summary>A vulnerability seen in a VM (or a host): first and last time, fixed on (gone from a VM read again).</summary>
internal sealed class VulnerabilityFindingRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public string GuestName { get; set; } = "";
    public required string VulnerabilityId { get; set; }
    public string? Cve { get; set; }
    public required string Package { get; set; }
    public string Version { get; set; } = "";

    /// <summary><see cref="Entities.Models.VulnerabilitySeverity" />.</summary>
    public int Severity { get; set; }

    public double? Score { get; set; }
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? FixedAt { get; set; }
}

/// <summary>Backup coverage of a VM on a given day (last pass of the day).</summary>
internal sealed class BackupCoverageDayRow
{
    public DateOnly Day { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public string Name { get; set; } = "";

    /// <summary><see cref="Entities.Models.BackupCoverageState" />.</summary>
    public int State { get; set; }

    public DateTimeOffset? LastBackup { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

internal sealed class ReportRunRowConfiguration : IEntityTypeConfiguration<ReportRunRow>
{
    public void Configure(EntityTypeBuilder<ReportRunRow> builder)
    {
        builder.ToTable("report_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.DatacenterName).HasMaxLength(200);
        builder.Property(x => x.Hash).HasMaxLength(64);
        builder.Property(x => x.Error).HasMaxLength(400);
        // Last run of a report on a datacenter; purge by the last pass.
        builder.HasIndex(x => new { x.Kind, x.DatacenterId, x.Id });
        builder.HasIndex(x => x.ConfirmedAt);
    }
}

internal sealed class ReportRunItemRowConfiguration : IEntityTypeConfiguration<ReportRunItemRow>
{
    public void Configure(EntityTypeBuilder<ReportRunItemRow> builder)
    {
        builder.ToTable("report_run_items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Key).HasMaxLength(128);
        builder.HasIndex(x => new { x.RunId, x.Key }).IsUnique();
        builder.HasOne<ReportRunRow>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class VulnerabilityFindingRowConfiguration : IEntityTypeConfiguration<VulnerabilityFindingRow>
{
    public void Configure(EntityTypeBuilder<VulnerabilityFindingRow> builder)
    {
        builder.ToTable("vulnerability_findings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.GuestName).HasMaxLength(200);
        builder.Property(x => x.VulnerabilityId).HasMaxLength(128);
        builder.Property(x => x.Cve).HasMaxLength(64);
        builder.Property(x => x.Package).HasMaxLength(200);
        builder.Property(x => x.Version).HasMaxLength(200);
        // Open vulnerabilities of a VM (diff at each pass); recently fixed ones; purge.
        builder.HasIndex(x => new { x.DatacenterId, x.VmId, x.FixedAt });
        builder.HasIndex(x => x.FixedAt);
        builder.HasIndex(x => x.LastSeen);
    }
}

internal sealed class BackupCoverageDayRowConfiguration : IEntityTypeConfiguration<BackupCoverageDayRow>
{
    public void Configure(EntityTypeBuilder<BackupCoverageDayRow> builder)
    {
        builder.ToTable("backup_coverage_days");
        builder.HasKey(x => new { x.Day, x.DatacenterId, x.VmId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(200);
    }
}
