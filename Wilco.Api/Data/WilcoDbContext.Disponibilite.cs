using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Availability (SLA): intervals recorded by the connection check, purged beyond the configured retention.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<AvailabilitySpanRow> AvailabilitySpans => Set<AvailabilitySpanRow>();
}

/// <summary>
///     An interval in a same state: node of a datacenter, cluster of a datacenter (empty Subject) or PBS server (empty Subject). The
///     last interval of a subject is the open interval: its end moves forward at each reading.
/// </summary>
internal sealed class AvailabilitySpanRow
{
    public long Id { get; set; }
    public AvailabilityKind Kind { get; set; }

    /// <summary>Datacenter (node, cluster) or PBS server.</summary>
    public required string OwnerId { get; set; }

    /// <summary>Name of the node; empty for a cluster or a PBS.</summary>
    public string Subject { get; set; } = "";

    public AvailabilityState State { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
}

internal sealed class AvailabilitySpanRowConfiguration : IEntityTypeConfiguration<AvailabilitySpanRow>
{
    public void Configure(EntityTypeBuilder<AvailabilitySpanRow> builder)
    {
        builder.ToTable("availability_spans");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(8);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Subject).HasMaxLength(100);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        // Report and open interval of a subject: by subject then by end; purge by the end.
        builder.HasIndex(x => new { x.OwnerId, x.Kind, x.Subject, x.End });
        builder.HasIndex(x => x.End);
    }
}
