using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Display links of the wall screens: the TV opens the wall without signing in, with a token kept as a hash only.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<WallLinkRow> WallLinks => Set<WallLinkRow>();
}

/// <summary>
///     A display link: the wall, the SHA-256 hash of the token (never the token), who created it and the scope kept at creation (datacenters
///     read entirely), the end of validity, the revocation and the last reading.
/// </summary>
internal sealed class WallLinkRow
{
    public long Id { get; set; }
    public int WallId { get; set; }
    public required string Label { get; set; }
    public required string Hash { get; set; }
    public required string Hint { get; set; }
    public required string CreatedById { get; set; }
    public required string CreatedBy { get; set; }

    /// <summary>Roles carried by the person at creation, separated by commas: for those who hold them from their token (Entra, configuration, Dev), the only trace of their right to set up walls.</summary>
    public string CreatedRoles { get; set; } = "";

    /// <summary>Identifiers of the datacenters the person read entirely at creation, separated by commas: never more on display.</summary>
    public string DatacenterIds { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
}

internal sealed class WallLinkRowConfiguration : IEntityTypeConfiguration<WallLinkRow>
{
    public void Configure(EntityTypeBuilder<WallLinkRow> builder)
    {
        builder.ToTable("wall_links");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Label).HasMaxLength(80);
        builder.Property(x => x.Hash).HasMaxLength(64);
        builder.HasIndex(x => x.Hash).IsUnique();
        builder.Property(x => x.Hint).HasMaxLength(16);
        builder.Property(x => x.CreatedById).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.CreatedRoles).HasMaxLength(4000);
        builder.Property(x => x.DatacenterIds).HasMaxLength(4000);
        builder.HasIndex(x => x.WallId);
        // Deleted wall: its links go with it.
        builder.HasOne<WallRow>().WithMany().HasForeignKey(x => x.WallId).OnDelete(DeleteBehavior.Cascade);
    }
}
