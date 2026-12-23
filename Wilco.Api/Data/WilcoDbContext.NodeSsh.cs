using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Maintenance SSH key of the nodes (one for the whole application) and fingerprints of the reached nodes.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NodeSshKeyRow> NodeSshKeys => Set<NodeSshKeyRow>();
    internal DbSet<NodeSshHostRow> NodeSshHosts => Set<NodeSshHostRow>();
}

/// <summary>SSH key of the application: a single row (Id 1), private key encrypted at rest, never returned by the API.</summary>
internal sealed class NodeSshKeyRow
{
    public int Id { get; set; } = 1;

    /// <summary>ECDSA P-256 private key (PEM "EC PRIVATE KEY"), encrypted with the master key.</summary>
    public required string PrivateKey { get; set; }

    /// <summary>OpenSSH line of the public key.</summary>
    public required string PublicKey { get; set; }

    public required string Fingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>
///     Fingerprint of the host key of a node, retained at the first connection: a different key afterwards is refused (node reinstalled,
///     or another machine at this address) until an administrator forgets it.
/// </summary>
internal sealed class NodeSshHostRow
{
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public required string Address { get; set; }
    public required string Fingerprint { get; set; }
    public DateTimeOffset PinnedAt { get; set; }

    /// <summary>Version of the maintenance script read at the last connection ("check"), null: not read yet.</summary>
    public int? ScriptVersion { get; set; }

    /// <summary>Date of that reading.</summary>
    public DateTimeOffset? ScriptSeenAt { get; set; }
}

internal sealed class NodeSshKeyRowConfiguration : IEntityTypeConfiguration<NodeSshKeyRow>
{
    public void Configure(EntityTypeBuilder<NodeSshKeyRow> builder)
    {
        builder.ToTable("node_ssh_key");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.PublicKey).HasMaxLength(512);
        builder.Property(x => x.Fingerprint).HasMaxLength(128);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
    }
}

internal sealed class NodeSshHostRowConfiguration : IEntityTypeConfiguration<NodeSshHostRow>
{
    public void Configure(EntityTypeBuilder<NodeSshHostRow> builder)
    {
        builder.ToTable("node_ssh_hosts");
        builder.HasKey(x => new { x.DatacenterId, x.Node });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.Property(x => x.Address).HasMaxLength(256);
        builder.Property(x => x.Fingerprint).HasMaxLength(128);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
