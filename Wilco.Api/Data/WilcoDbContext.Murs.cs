using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Wall screens: the main wall (address /wall, created by the migration) and the other walls (/wall/&lt;nom&gt;).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<WallRow> Walls => Set<WallRow>();
}

/// <summary>A wall screen: name (address), title, refresh, forced dark theme and blocks placed on the grid (JSON).</summary>
internal sealed class WallRow
{
    public int Id { get; set; }

    /// <summary>Unique slug, <c>[a-z0-9-]{1,40}</c>; "principal" for the main wall.</summary>
    public required string Name { get; set; }

    public required string Title { get; set; }
    public bool IsMain { get; set; }

    /// <summary>null: the global setting.</summary>
    public int? RefreshSeconds { get; set; }

    public bool ForceDark { get; set; }

    /// <summary>Serialised list of <c>WallBlockDto</c>.</summary>
    public string BlocksJson { get; set; } = "[]";

    /// <summary>Columns of the block grid: 12 (old walls, rescaled on reading) or 16.</summary>
    public int GridColumns { get; set; } = 16;

    /// <summary>Pages of a wall arranged in columns (list of <c>WallPageDto</c>); null: the previous grid (arranged in columns at the first opening).</summary>
    public string? PagesJson { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";

    /// <summary>Number of the person who created the wall: a limited account only sees its own; null: created before, seen only by accounts that see everything.</summary>
    public string? CreatedById { get; set; }
}

internal sealed class WallRowConfiguration : IEntityTypeConfiguration<WallRow>
{
    public void Configure(EntityTypeBuilder<WallRow> builder)
    {
        builder.ToTable("walls");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(40);
        builder.HasIndex(x => x.Name).IsUnique();
        builder.Property(x => x.Title).HasMaxLength(80);
        builder.Property(x => x.BlocksJson).HasColumnType("jsonb");
        builder.Property(x => x.PagesJson).HasColumnType("jsonb");
        builder.Property(x => x.GridColumns).HasDefaultValue(12);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
        builder.Property(x => x.CreatedById).HasMaxLength(200);
    }
}
