using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Style of the CPU and RAM tiles of the VM page chosen by each person in My account, stored like their display size.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserTileStyleRow> UserTileStyles => Set<UserTileStyleRow>();
}

/// <summary>Choice of a person (sign-in identifier): style 1 to 4 and details under the circle; the row only exists if it differs from the default.</summary>
internal sealed class UserTileStyleRow
{
    public required string OwnerId { get; set; }
    public int Style { get; set; }
    public bool ShowDetails { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserTileStyleRowConfiguration : IEntityTypeConfiguration<UserTileStyleRow>
{
    public void Configure(EntityTypeBuilder<UserTileStyleRow> builder)
    {
        builder.ToTable("user_tile_styles");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
    }
}
