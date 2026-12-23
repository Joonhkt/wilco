using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Vulnerabilities without a published fix: Debian tracker notices for the installed packages (kept to show the last reading),
///     mutes (per vulnerability or per package), vulnerabilities waiting for a fix on each VM ("fix released on").
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<DebianTrackerRow> DebianTracker => Set<DebianTrackerRow>();
    internal DbSet<VulnerabilityMuteRow> VulnerabilityMutes => Set<VulnerabilityMuteRow>();
    internal DbSet<VulnerabilityWaitRow> VulnerabilityWaits => Set<VulnerabilityWaitRow>();
}

/// <summary>Debian tracker notice on a vulnerability of a source package in a version ("libxml2|CVE-2026-74860|trixie").</summary>
internal sealed class DebianTrackerRow
{
    public required string Key { get; set; }

    /// <summary><see cref="Entities.Services.DebianTrackerStatus" />.</summary>
    public int Status { get; set; }

    public string? Fixed { get; set; }
    public string Urgency { get; set; } = "";
    public bool NoDsa { get; set; }
    public string? NoDsaReason { get; set; }
    public string? Backports { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>A mute: vulnerability (CVE number) or source package, reason, review date, who and when.</summary>
internal sealed class VulnerabilityMuteRow
{
    public long Id { get; set; }

    /// <summary><see cref="Entities.Models.VulnerabilityMuteKind" />.</summary>
    public int Kind { get; set; }

    public required string Value { get; set; }
    public required string Reason { get; set; }
    public DateOnly ReviewOn { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A vulnerability waiting for a fix on a VM: since when, and the day the fix was released (with its version).</summary>
internal sealed class VulnerabilityWaitRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string VulnerabilityId { get; set; }
    public required string Package { get; set; }
    public DateTimeOffset Since { get; set; }
    public DateTimeOffset? FixSeenAt { get; set; }
    public string? FixVersion { get; set; }
}

internal sealed class DebianTrackerRowConfiguration : IEntityTypeConfiguration<DebianTrackerRow>
{
    public void Configure(EntityTypeBuilder<DebianTrackerRow> builder)
    {
        builder.ToTable("debian_tracker");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(300);
        builder.Property(x => x.Fixed).HasMaxLength(128);
        builder.Property(x => x.Urgency).HasMaxLength(64);
        builder.Property(x => x.NoDsaReason).HasMaxLength(64);
        builder.Property(x => x.Backports).HasMaxLength(128);
    }
}

internal sealed class VulnerabilityMuteRowConfiguration : IEntityTypeConfiguration<VulnerabilityMuteRow>
{
    public void Configure(EntityTypeBuilder<VulnerabilityMuteRow> builder)
    {
        builder.ToTable("vulnerability_mutes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Value).HasMaxLength(128);
        builder.Property(x => x.Reason).HasMaxLength(300);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
        builder.HasIndex(x => new { x.Kind, x.Value });
    }
}

internal sealed class VulnerabilityWaitRowConfiguration : IEntityTypeConfiguration<VulnerabilityWaitRow>
{
    public void Configure(EntityTypeBuilder<VulnerabilityWaitRow> builder)
    {
        builder.ToTable("vulnerability_waits");
        builder.HasKey(x => new { x.DatacenterId, x.VmId, x.VulnerabilityId, x.Package });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.VulnerabilityId).HasMaxLength(128);
        builder.Property(x => x.Package).HasMaxLength(128);
        builder.Property(x => x.FixVersion).HasMaxLength(128);
    }
}
