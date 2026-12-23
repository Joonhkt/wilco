using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Reverse proxy page: proxies declared in Integrations (Traefik read through its API, HAProxy through SSH).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ReverseProxyRow> ReverseProxies => Set<ReverseProxyRow>();
}

/// <summary>
///     Proxy to read: Traefik (API URL, optional account, <see cref="Secret" /> encrypted AES-256-GCM) or HAProxy (SSH host, read-only
///     account, file read, host key retained at the first reading).
/// </summary>
internal sealed class ReverseProxyRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }

    /// <summary>Name of <see cref="Entities.Models.ReverseProxyKind" />.</summary>
    public required string Kind { get; set; }

    public required string Address { get; set; }
    public int? Port { get; set; }
    public string? Username { get; set; }

    /// <summary>Traefik: API password, encrypted; null for HAProxy.</summary>
    public string? Secret { get; set; }

    public string? ConfigPath { get; set; }
    public string? Note { get; set; }
    public bool SkipTlsVerification { get; set; }
    public string? HostKey { get; set; }
    public DateTimeOffset? HostKeyPinnedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class ReverseProxyRowConfiguration : IEntityTypeConfiguration<ReverseProxyRow>
{
    public void Configure(EntityTypeBuilder<ReverseProxyRow> builder)
    {
        builder.ToTable("reverse_proxies");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Kind).HasMaxLength(16);
        builder.Property(x => x.Address).HasMaxLength(200);
        builder.Property(x => x.Username).HasMaxLength(64);
        builder.Property(x => x.Secret).HasMaxLength(4000);
        builder.Property(x => x.ConfigPath).HasMaxLength(200);
        builder.Property(x => x.Note).HasMaxLength(64);
        builder.Property(x => x.HostKey).HasMaxLength(128);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}
