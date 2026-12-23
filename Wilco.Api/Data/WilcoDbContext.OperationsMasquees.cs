using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Operations and kinds of operations that each person has hidden from the "running" lists (My account).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<HiddenOperationDbRow> HiddenOperations => Set<HiddenOperationDbRow>();
}

/// <summary>A choice of a person (sign-in identifier): its key ("kind:…" or "one:…"), hidden or shown again, and when.</summary>
internal sealed class HiddenOperationDbRow
{
    public required string OwnerId { get; set; }
    public required string Key { get; set; }
    public bool Hidden { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class HiddenOperationDbRowConfiguration : IEntityTypeConfiguration<HiddenOperationDbRow>
{
    public void Configure(EntityTypeBuilder<HiddenOperationDbRow> builder)
    {
        builder.ToTable("hidden_operations");
        builder.HasKey(x => new { x.OwnerId, x.Key });
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Key).HasMaxLength(400);
    }
}
