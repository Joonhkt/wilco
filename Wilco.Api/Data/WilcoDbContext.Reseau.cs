using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Network report: devices added by hand, declared VPN tunnels, VLAN names and colours.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NetworkDeviceRow> NetworkDevices => Set<NetworkDeviceRow>();
    internal DbSet<NetworkTunnelRow> NetworkTunnels => Set<NetworkTunnelRow>();
    internal DbSet<NetworkVlanRow> NetworkVlans => Set<NetworkVlanRow>();
}

/// <summary>Device that Proxmox does not see (firewall, router…): it gives a name to a gateway.</summary>
internal sealed class NetworkDeviceRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Ip { get; set; }

    /// <summary>Name of <see cref="Entities.Models.NetworkDeviceRole" />.</summary>
    public required string Role { get; set; }

    public string? Description { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Declared IPsec VPN tunnel: two ends (name or address) and the networks on each side (CIDRs separated by commas).</summary>
internal sealed class NetworkTunnelRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string EndpointA { get; set; }
    public required string EndpointB { get; set; }
    public string NetworksA { get; set; } = "";
    public string NetworksB { get; set; } = "";
    public string? Notes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Name and colour given by hand to a VLAN of a datacenter, deleted with it.</summary>
internal sealed class NetworkVlanRow
{
    public required string DatacenterId { get; set; }
    public int Tag { get; set; }
    public string? Name { get; set; }
    public string? Color { get; set; }
}

internal sealed class NetworkDeviceRowConfiguration : IEntityTypeConfiguration<NetworkDeviceRow>
{
    public void Configure(EntityTypeBuilder<NetworkDeviceRow> builder)
    {
        builder.ToTable("network_devices");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Ip).HasMaxLength(64);
        builder.HasIndex(x => x.Ip).IsUnique();
        builder.Property(x => x.Role).HasMaxLength(16);
        builder.Property(x => x.Description).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}

internal sealed class NetworkTunnelRowConfiguration : IEntityTypeConfiguration<NetworkTunnelRow>
{
    public void Configure(EntityTypeBuilder<NetworkTunnelRow> builder)
    {
        builder.ToTable("network_tunnels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.EndpointA).HasMaxLength(100);
        builder.Property(x => x.EndpointB).HasMaxLength(100);
        builder.Property(x => x.NetworksA).HasMaxLength(500);
        builder.Property(x => x.NetworksB).HasMaxLength(500);
        builder.Property(x => x.Notes).HasMaxLength(300);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}

internal sealed class NetworkVlanRowConfiguration : IEntityTypeConfiguration<NetworkVlanRow>
{
    public void Configure(EntityTypeBuilder<NetworkVlanRow> builder)
    {
        builder.ToTable("network_vlans");
        builder.HasKey(x => new { x.DatacenterId, x.Tag });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(32);
        builder.Property(x => x.Color).HasMaxLength(7);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
