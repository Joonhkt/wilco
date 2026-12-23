using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Bin: one row per deleted object, its snapshot in JSON, erased on restore or after "Bin: duration".</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<TrashItemRow> TrashItems => Set<TrashItemRow>();
}

/// <summary>A deleted object: its type (<see cref="Entities.Models.TrashKinds" />), its name, who and when, and everything needed to bring it back.</summary>
internal sealed class TrashItemRow
{
    public long Id { get; set; }
    public required string Kind { get; set; }
    public required string Name { get; set; }

    /// <summary>Detail shown on screen (datacenter of a schedule, client of a probe).</summary>
    public string? Detail { get; set; }

    /// <summary>Datacenter of the object, for the per-datacenter rights (schedules).</summary>
    public string? DatacenterId { get; set; }

    /// <summary>JSON snapshot of the deleted row (and of what went with it).</summary>
    public required string Snapshot { get; set; }

    public DateTimeOffset DeletedAt { get; set; }
    public string DeletedBy { get; set; } = "";
    public string DeletedById { get; set; } = "";
}

internal sealed class TrashItemRowConfiguration : IEntityTypeConfiguration<TrashItemRow>
{
    public void Configure(EntityTypeBuilder<TrashItemRow> builder)
    {
        builder.ToTable("trash_items");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.Property(x => x.Name).HasMaxLength(200);
        builder.Property(x => x.Detail).HasMaxLength(200);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.DeletedBy).HasMaxLength(256);
        builder.Property(x => x.DeletedById).HasMaxLength(256);
        builder.HasIndex(x => x.DeletedAt);
    }
}
