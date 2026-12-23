using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Hardware console of the nodes (iDRAC, iLO, IPMI…): address entered on the node page, offered when the node does not come back.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NodeConsoleRow> NodeConsoles => Set<NodeConsoleRow>();
}

/// <summary>Address of the hardware console of a node of a datacenter, deleted with the datacenter.</summary>
internal sealed class NodeConsoleRow
{
    public required string EndpointId { get; set; }
    public required string Node { get; set; }
    public required string Url { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class NodeConsoleRowConfiguration : IEntityTypeConfiguration<NodeConsoleRow>
{
    public void Configure(EntityTypeBuilder<NodeConsoleRow> builder)
    {
        builder.ToTable("node_consoles");
        builder.HasKey(x => new { x.EndpointId, x.Node });
        builder.Property(x => x.EndpointId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.Url).HasMaxLength(500);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}
