using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Docker: the images of a stack as they were running before the last "Update", to go back to them.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<DockerPreviousImageRow> DockerPreviousImages => Set<DockerPreviousImageRow>();
}

/// <summary>
///     Image of a service before the last update of its stack: the tag (display), the hash of the local image (ID) and its
///     registry digest (may be missing). Only one rollback kept: each update replaces the rows of the stack.
/// </summary>
internal sealed class DockerPreviousImageRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string Stack { get; set; }
    public required string Service { get; set; }
    public string Image { get; set; } = "";
    public required string ImageId { get; set; }
    public string Digest { get; set; } = "";
    public DateTimeOffset SavedAt { get; set; }
    public string SavedBy { get; set; } = "";
}

internal sealed class DockerPreviousImageRowConfiguration : IEntityTypeConfiguration<DockerPreviousImageRow>
{
    public void Configure(EntityTypeBuilder<DockerPreviousImageRow> builder)
    {
        builder.ToTable("docker_previous_images");
        builder.HasKey(x => new { x.DatacenterId, x.VmId, x.Stack, x.Service });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Stack).HasMaxLength(128);
        builder.Property(x => x.Service).HasMaxLength(128);
        builder.Property(x => x.Image).HasMaxLength(256);
        builder.Property(x => x.ImageId).HasMaxLength(80);
        builder.Property(x => x.Digest).HasMaxLength(320);
        builder.Property(x => x.SavedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
