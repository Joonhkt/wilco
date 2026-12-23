using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Docker per datacenter: the applied compose.yaml of each stack, kept by the API to see whether it has changed on the host.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<DockerComposeRow> DockerComposes => Set<DockerComposeRow>();
}

/// <summary>
///     compose.yaml of a stack as {app} applied it (or read it the first time, <see cref="AppliedBy" /> empty): its text and its SHA-256,
///     compared at each reading of the host with that of the file in place.
/// </summary>
internal sealed class DockerComposeRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Stack { get; set; }
    public required string ComposeFile { get; set; }
    public required string Compose { get; set; }

    /// <summary>SHA-256 of the file, in lowercase hexadecimal (like sha256sum).</summary>
    public required string Hash { get; set; }

    public DateTimeOffset AppliedAt { get; set; }

    /// <summary>Person who applied it; empty: read on the host the first time, not applied by {app}.</summary>
    public string AppliedBy { get; set; } = "";
}

internal sealed class DockerComposeRowConfiguration : IEntityTypeConfiguration<DockerComposeRow>
{
    public void Configure(EntityTypeBuilder<DockerComposeRow> builder)
    {
        builder.ToTable("docker_composes");
        builder.HasKey(x => new { x.DatacenterId, x.VmId, x.Stack });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Stack).HasMaxLength(128);
        builder.Property(x => x.ComposeFile).HasMaxLength(64);
        builder.Property(x => x.Hash).HasMaxLength(64);
        builder.Property(x => x.AppliedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
