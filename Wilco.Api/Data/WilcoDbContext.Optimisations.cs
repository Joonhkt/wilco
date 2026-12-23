using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Optimisations retained per node or PBS (chosen CPU governor, subscription banner to remove).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NodePreferenceRow> NodePreferences => Set<NodePreferenceRow>();
}

/// <summary>
///     Choices made for a node (datacenter + node) or a PBS (server + "localhost"): kept even if the SSH key is deleted or
///     the node fingerprint forgotten; deleted with the datacenter or PBS.
/// </summary>
internal sealed class NodePreferenceRow
{
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }

    /// <summary>CPU governor chosen for this node, null: that of the "Optimisations: proposed CPU governor" setting.</summary>
    public string? Governor { get; set; }

    /// <summary>"no subscription" banner removed on request: applied again after each update started by the application.</summary>
    public bool RemoveSubscriptionNag { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class NodePreferenceRowConfiguration : IEntityTypeConfiguration<NodePreferenceRow>
{
    public void Configure(EntityTypeBuilder<NodePreferenceRow> builder)
    {
        builder.ToTable("node_preferences");
        builder.HasKey(x => new { x.DatacenterId, x.Node });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.Property(x => x.Governor).HasMaxLength(32);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
