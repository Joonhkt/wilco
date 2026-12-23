using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Position of the bulk action bar chosen by each person in My account, stored like their language.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserBulkBarRow> UserBulkBars => Set<UserBulkBarRow>();
}

/// <summary>Choice of a person (sign-in identifier): "bottom" or "top".</summary>
internal sealed class UserBulkBarRow
{
    public required string OwnerId { get; set; }
    public required string Position { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserBulkBarRowConfiguration : IEntityTypeConfiguration<UserBulkBarRow>
{
    public void Configure(EntityTypeBuilder<UserBulkBarRow> builder)
    {
        builder.ToTable("user_bulk_bars");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Position).HasMaxLength(8);
    }
}
