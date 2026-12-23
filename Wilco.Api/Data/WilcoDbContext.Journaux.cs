using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Logs: the pattern alerts (the number is the identifier) and their triggers.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<LogAlertRow> LogAlerts => Set<LogAlertRow>();
    internal DbSet<LogAlertFiringRow> LogAlertFirings => Set<LogAlertFiringRow>();
}

/// <summary>A pattern alert: sources ("n|dc|nœud" keys, empty = all nodes), levels and channels as comma-separated lists.</summary>
internal sealed class LogAlertRow
{
    public int Id { get; set; }
    public required string Pattern { get; set; }
    public bool IsRegex { get; set; }
    public string Sources { get; set; } = "";
    public string Levels { get; set; } = "";
    public int Threshold { get; set; }
    public int Minutes { get; set; }
    public LogAlertSeverity Severity { get; set; }
    public string Systems { get; set; } = "";
    public bool Enabled { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastFiredAt { get; set; }
}

/// <summary>A trigger: when, how many lines in the window, from which sources (readable names).</summary>
internal sealed class LogAlertFiringRow
{
    public long Id { get; set; }
    public int AlertId { get; set; }
    public DateTimeOffset At { get; set; }
    public int Count { get; set; }
    public string Sources { get; set; } = "";

    /// <summary>Datacenter of the first source (Health, muting of notifications).</summary>
    public string? DatacenterId { get; set; }
}

internal sealed class LogAlertRowConfiguration : IEntityTypeConfiguration<LogAlertRow>
{
    public void Configure(EntityTypeBuilder<LogAlertRow> builder)
    {
        builder.ToTable("log_alerts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Pattern).HasMaxLength(500);
        builder.Property(x => x.Sources).HasMaxLength(4000);
        builder.Property(x => x.Levels).HasMaxLength(100);
        builder.Property(x => x.Systems).HasMaxLength(200);
        builder.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
    }
}

internal sealed class LogAlertFiringRowConfiguration : IEntityTypeConfiguration<LogAlertFiringRow>
{
    public void Configure(EntityTypeBuilder<LogAlertFiringRow> builder)
    {
        builder.ToTable("log_alert_firings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Sources).HasMaxLength(1000);
        builder.Property(x => x.DatacenterId).HasMaxLength(100);
        builder.HasIndex(x => new { x.AlertId, x.At });
    }
}
