using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Short history of the health checks: the most recent serves after a restart, the others for the history of the page.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<HealthRunRow> HealthRuns => Set<HealthRunRow>();
}

/// <summary>A finished execution of the checks and the blocks it computed (JSON).</summary>
internal sealed class HealthRunRow
{
    public long Id { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    public HealthTrigger Trigger { get; set; }
    public string? RequestedBy { get; set; }

    /// <summary>Complete execution (all blocks); otherwise <see cref="TargetsJson" /> says which ones.</summary>
    public bool IsFull { get; set; }

    /// <summary>Targeted blocks (list of <see cref="HealthTargetDto" />, JSON), null for a complete execution.</summary>
    public string? TargetsJson { get; set; }

    public int Total { get; set; }
    public int Critical { get; set; }
    public int Warnings { get; set; }
    public int Infos { get; set; }
    public int Errors { get; set; }

    /// <summary>Computed blocks (list of <see cref="HealthSectionDto" />, JSON).</summary>
    public string SectionsJson { get; set; } = "[]";
}

internal sealed class HealthRunRowConfiguration : IEntityTypeConfiguration<HealthRunRow>
{
    public void Configure(EntityTypeBuilder<HealthRunRow> builder)
    {
        builder.ToTable("health_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.RequestedBy).HasMaxLength(200);
        builder.Property(x => x.TargetsJson).HasColumnType("jsonb");
        builder.Property(x => x.SectionsJson).HasColumnType("jsonb");
        // Last result, history and purge: everything goes by the start date.
        builder.HasIndex(x => x.StartedAt);
    }
}
