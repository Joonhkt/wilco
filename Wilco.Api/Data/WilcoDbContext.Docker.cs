using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Docker: wilco's ed25519 SSH key for Docker (one row) and connected Docker hosts (one VM each).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<DockerKeyRow> DockerKeys => Set<DockerKeyRow>();
    internal DbSet<DockerHostRow> DockerHosts => Set<DockerHostRow>();
}

/// <summary>wilco's Docker SSH key: a single row (Id 1), private key encrypted at rest, never returned by the API.</summary>
internal sealed class DockerKeyRow
{
    public int Id { get; set; } = 1;

    /// <summary>ed25519 private key (PEM "OPENSSH PRIVATE KEY"), encrypted with the master key.</summary>
    public required string PrivateKey { get; set; }

    /// <summary>OpenSSH line of the public key.</summary>
    public required string PublicKey { get; set; }

    public required string Fingerprint { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>
///     Docker host: the VM (datacenter, VMID), its SSH address, the account of the docker group, the folder of the stacks, and the fingerprint of its
///     host key retained at the first connection (a different key afterwards is refused until the connection is forgotten).
/// </summary>
internal sealed class DockerHostRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Address { get; set; }
    public int Port { get; set; } = 22;
    public required string User { get; set; }
    public required string StacksDir { get; set; }
    public string? HostKey { get; set; }
    public DockerHostState State { get; set; }

    /// <summary>Level set by "Connect"; older hosts stay "Read and written" (docker group).</summary>
    public DockerAccessLevel Access { get; set; }

    public string? Error { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

internal sealed class DockerKeyRowConfiguration : IEntityTypeConfiguration<DockerKeyRow>
{
    public void Configure(EntityTypeBuilder<DockerKeyRow> builder)
    {
        builder.ToTable("docker_key");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.PublicKey).HasMaxLength(512);
        builder.Property(x => x.Fingerprint).HasMaxLength(128);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
    }
}

internal sealed class DockerHostRowConfiguration : IEntityTypeConfiguration<DockerHostRow>
{
    public void Configure(EntityTypeBuilder<DockerHostRow> builder)
    {
        builder.ToTable("docker_hosts");
        builder.HasKey(x => new { x.DatacenterId, x.VmId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Address).HasMaxLength(256);
        builder.Property(x => x.User).HasMaxLength(64);
        builder.Property(x => x.StacksDir).HasMaxLength(256);
        builder.Property(x => x.HostKey).HasMaxLength(128);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Access).HasConversion<string>().HasMaxLength(16).HasDefaultValue(DockerAccessLevel.ReadWrite).HasSentinel((DockerAccessLevel)(-1));
        builder.Property(x => x.Error).HasMaxLength(1000);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
