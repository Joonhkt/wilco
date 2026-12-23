using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Full shutdown of a cluster by the application: what will have to be started again at restart.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClusterPowerOffRow> ClusterPowerOffs => Set<ClusterPowerOffRow>();
}

/// <summary>
///     Cluster shut down by the application ("Full shutdown"): one row per datacenter, kept until the successful restart; it survives a
///     restart of the application (the outage may last).
/// </summary>
internal sealed class ClusterPowerOffRow
{
    public required string DatacenterId { get; set; }
    public DateTimeOffset StoppedAt { get; set; }
    public string StoppedBy { get; set; } = "";

    /// <summary>VMs and containers that were running before the shutdown (JSON: number, name, type, node, startup order).</summary>
    public string Guests { get; set; } = "[]";

    /// <summary>Ceph flags set by the shutdown (separated by commas), removed by the restart; empty: none.</summary>
    public string CephFlags { get; set; } = "";

    /// <summary>HA disarmed by the shutdown (PVE 9.1, no. 30): armed again at start-up or when the shutdown is forgotten, never left disarmed.</summary>
    public bool HaDisarmed { get; set; }
}

internal sealed class ClusterPowerOffRowConfiguration : IEntityTypeConfiguration<ClusterPowerOffRow>
{
    public void Configure(EntityTypeBuilder<ClusterPowerOffRow> builder)
    {
        builder.ToTable("cluster_power_offs");
        builder.HasKey(x => x.DatacenterId);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.StoppedBy).HasMaxLength(256);
        builder.Property(x => x.CephFlags).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
