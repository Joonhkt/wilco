using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>"Snapshot before a package update" chosen by each person in My account, stored like their display size.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserSnapshotBeforeUpdateRow> UserSnapshotBeforeUpdates => Set<UserSnapshotBeforeUpdateRow>();
}

/// <summary>Choice of a person (sign-in identifier): Yes or No; the row only exists if it differs from the default (Yes), hence No.</summary>
internal sealed class UserSnapshotBeforeUpdateRow
{
    public required string OwnerId { get; set; }
    public bool Enabled { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserSnapshotBeforeUpdateRowConfiguration : IEntityTypeConfiguration<UserSnapshotBeforeUpdateRow>
{
    public void Configure(EntityTypeBuilder<UserSnapshotBeforeUpdateRow> builder)
    {
        builder.ToTable("user_snapshot_before_updates");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
    }
}
