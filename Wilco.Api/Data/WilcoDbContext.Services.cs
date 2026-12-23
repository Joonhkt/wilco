using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>VM services: ports seen at each reading (first and last time), to say "new" and "gone".</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<GuestServicePortRow> GuestServicePorts => Set<GuestServicePortRow>();
}

/// <summary>
///     A listening port seen in a VM: its name at the last pass, the first and last reading that saw it, and the first one that
///     saw it absent (gone; null as long as it listens).
/// </summary>
internal sealed class GuestServicePortRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public int Port { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? GoneAt { get; set; }
}

internal sealed class GuestServicePortRowConfiguration : IEntityTypeConfiguration<GuestServicePortRow>
{
    public void Configure(EntityTypeBuilder<GuestServicePortRow> builder)
    {
        builder.ToTable("guest_service_ports");
        builder.HasKey(x => new { x.DatacenterId, x.VmId, x.Port });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
