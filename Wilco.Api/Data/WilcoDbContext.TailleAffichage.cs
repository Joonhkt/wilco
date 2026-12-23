using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Display size chosen by each person in My account, stored like their language.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserDisplayScaleRow> UserDisplayScales => Set<UserDisplayScaleRow>();
}

/// <summary>Choice of a person (sign-in identifier): "small", "medium", "large" or "xlarge".</summary>
internal sealed class UserDisplayScaleRow
{
    public required string OwnerId { get; set; }
    public required string Scale { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserDisplayScaleRowConfiguration : IEntityTypeConfiguration<UserDisplayScaleRow>
{
    public void Configure(EntityTypeBuilder<UserDisplayScaleRow> builder)
    {
        builder.ToTable("user_display_scales");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Scale).HasMaxLength(8);
    }
}
