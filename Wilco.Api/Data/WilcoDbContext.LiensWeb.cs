using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Web links of the datacenters and PBS servers (Web links page), generated when they are added then kept.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<WebLinksRow> WebLinks => Set<WebLinksRow>();
}

/// <summary>
///     Links of an access point, deleted with it: cluster nodes and their IP (datacenter) or datastores (PBS), read from Proxmox when
///     the access point is added (or on demand, "Regenerate"), never when the page is opened.
/// </summary>
internal sealed class WebLinksRow
{
    public required string EndpointId { get; set; }
    public DateTimeOffset GeneratedAt { get; set; }

    /// <summary>Targets (list of <see cref="Entities.Models.WebLinkTargetDto" />, JSON).</summary>
    public string TargetsJson { get; set; } = "[]";
}

internal sealed class WebLinksRowConfiguration : IEntityTypeConfiguration<WebLinksRow>
{
    public void Configure(EntityTypeBuilder<WebLinksRow> builder)
    {
        builder.ToTable("web_links");
        builder.HasKey(x => x.EndpointId);
        builder.Property(x => x.EndpointId).HasMaxLength(64);
        builder.Property(x => x.TargetsJson).HasColumnType("jsonb");
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}
