using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Window of the live curves chosen by each person, stored like their language.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserLiveWindowRow> UserLiveWindows => Set<UserLiveWindowRow>();
}

/// <summary>Choice of a person (sign-in identifier): 5, 15 or 60 minutes.</summary>
internal sealed class UserLiveWindowRow
{
    public required string OwnerId { get; set; }
    public int Minutes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserLiveWindowRowConfiguration : IEntityTypeConfiguration<UserLiveWindowRow>
{
    public void Configure(EntityTypeBuilder<UserLiveWindowRow> builder)
    {
        builder.ToTable("user_live_windows");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
    }
}
