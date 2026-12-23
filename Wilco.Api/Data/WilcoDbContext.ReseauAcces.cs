using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Network report: accesses of the firewalls (IPsec tunnels read from them) and UniFi controllers, encrypted secrets.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NetworkFirewallRow> NetworkFirewalls => Set<NetworkFirewallRow>();
    internal DbSet<NetworkUnifiRow> NetworkUnifiControllers => Set<NetworkUnifiRow>();
}

/// <summary>
///     Access of a firewall, entered on the card of its gateway: REST API (key or account, <see cref="Secret" /> encrypted AES-256-GCM) or SSH
///     with wilco's key (read-only account, host key retained at the first reading).
/// </summary>
internal sealed class NetworkFirewallRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }

    /// <summary>Address of the gateway of the diagram (only one per gateway).</summary>
    public required string GatewayIp { get; set; }

    /// <summary>Name of <see cref="Entities.Models.FirewallKind" />.</summary>
    public required string Kind { get; set; }

    /// <summary>Name of <see cref="Entities.Models.FirewallAccessMode" />.</summary>
    public required string Mode { get; set; }

    public required string Address { get; set; }
    public int? Port { get; set; }
    public string? Username { get; set; }

    /// <summary>API key or password, encrypted; null with SSH.</summary>
    public string? Secret { get; set; }

    public bool SkipTlsVerification { get; set; }
    public string? HostKey { get; set; }
    public DateTimeOffset? HostKeyPinnedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>UniFi controller read by the Network report: address, site, API key (<see cref="ApiKey" /> encrypted AES-256-GCM).</summary>
internal sealed class NetworkUnifiRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Url { get; set; }
    public required string Site { get; set; }
    public string? ApiKey { get; set; }
    public bool SkipTlsVerification { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class NetworkFirewallRowConfiguration : IEntityTypeConfiguration<NetworkFirewallRow>
{
    public void Configure(EntityTypeBuilder<NetworkFirewallRow> builder)
    {
        builder.ToTable("network_firewalls");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.GatewayIp).HasMaxLength(64);
        builder.HasIndex(x => x.GatewayIp).IsUnique();
        builder.Property(x => x.Kind).HasMaxLength(16);
        builder.Property(x => x.Mode).HasMaxLength(8);
        builder.Property(x => x.Address).HasMaxLength(200);
        builder.Property(x => x.Username).HasMaxLength(64);
        builder.Property(x => x.Secret).HasMaxLength(4000);
        builder.Property(x => x.HostKey).HasMaxLength(128);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}

internal sealed class NetworkUnifiRowConfiguration : IEntityTypeConfiguration<NetworkUnifiRow>
{
    public void Configure(EntityTypeBuilder<NetworkUnifiRow> builder)
    {
        builder.ToTable("network_unifi_controllers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Url).HasMaxLength(200);
        builder.Property(x => x.Site).HasMaxLength(64);
        builder.Property(x => x.ApiKey).HasMaxLength(4000);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}
