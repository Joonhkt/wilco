using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>"Ignore" decisions on Health alerts: running ones, then kept in history once finished.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<HealthDecisionRow> HealthDecisions => Set<HealthDecisionRow>();
}

/// <summary>A decision on an alert (or on a type of check everywhere): who, when, why, until when, and how it ended.</summary>
internal sealed class HealthDecisionRow
{
    public long Id { get; set; }
    public HealthIgnoreScope Scope { get; set; }
    public string CheckId { get; set; } = "";

    /// <summary>Key of the alert ("this alert" scope), null for a type of check everywhere.</summary>
    public string? AlertKey { get; set; }

    public string? SectionId { get; set; }
    public string? SectionName { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public HealthSeverity Severity { get; set; }

    /// <summary>Elements concerned at the time of the decision (labels).</summary>
    public List<string> Items { get; set; } = [];

    public HealthIgnoreReason Reason { get; set; }
    public string? Comment { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? EndedBy { get; set; }
    public HealthDecisionEnd? EndReason { get; set; }
    public string? EndNote { get; set; }
}

internal sealed class HealthDecisionRowConfiguration : IEntityTypeConfiguration<HealthDecisionRow>
{
    public void Configure(EntityTypeBuilder<HealthDecisionRow> builder)
    {
        builder.ToTable("health_decisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.CheckId).HasMaxLength(100);
        builder.Property(x => x.AlertKey).HasMaxLength(HealthAlertRules.MaxKeyLength);
        builder.Property(x => x.SectionId).HasMaxLength(64);
        builder.Property(x => x.SectionName).HasMaxLength(100);
        builder.Property(x => x.Category).HasMaxLength(100);
        builder.Property(x => x.Title).HasMaxLength(1000);
        builder.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Reason).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.Comment).HasMaxLength(Entities.Validation.HealthDecisionValidator.MaxCommentLength);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
        builder.Property(x => x.EndedBy).HasMaxLength(256);
        builder.Property(x => x.EndReason).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.EndNote).HasMaxLength(500);
        // Running decisions: read at each reading of Health (finished ones stay in history).
        builder.HasIndex(x => x.EndedAt);
    }
}
