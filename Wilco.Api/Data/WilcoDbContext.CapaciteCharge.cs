using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Load report, capacity: target CPU per node and "before / after" references.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<LoadCpuTargetRow> LoadCpuTargets => Set<LoadCpuTargetRow>();
    internal DbSet<LoadReferenceRow> LoadReferences => Set<LoadReferenceRow>();
}

/// <summary>Target CPU of a node (hardware on order) entered by an admin; wilco data, deleted with the datacenter.</summary>
internal sealed class LoadCpuTargetRow
{
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public required string Model { get; set; }
    public int Cores { get; set; }
    public int Threads { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Capacity reference of a datacenter: compact snapshot (JSON of the aggregates), a single active one, the older ones in a short history.</summary>
internal sealed class LoadReferenceRow
{
    public Guid Id { get; set; }
    public required string DatacenterId { get; set; }
    public DateTimeOffset SavedAt { get; set; }
    public string SavedBy { get; set; } = "";
    public required string Timeframe { get; set; }
    public required string Cf { get; set; }
    public bool Active { get; set; }
    public required string Snapshot { get; set; }
}

internal sealed class LoadCpuTargetRowConfiguration : IEntityTypeConfiguration<LoadCpuTargetRow>
{
    public void Configure(EntityTypeBuilder<LoadCpuTargetRow> builder)
    {
        builder.ToTable("load_cpu_targets");
        builder.HasKey(x => new { x.DatacenterId, x.Node });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.Model).HasMaxLength(64);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LoadReferenceRowConfiguration : IEntityTypeConfiguration<LoadReferenceRow>
{
    public void Configure(EntityTypeBuilder<LoadReferenceRow> builder)
    {
        builder.ToTable("load_references");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.SavedBy).HasMaxLength(256);
        builder.Property(x => x.Timeframe).HasMaxLength(16);
        builder.Property(x => x.Cf).HasMaxLength(16);
        builder.Property(x => x.Snapshot).HasMaxLength(65536);
        builder.HasIndex(x => new { x.DatacenterId, x.SavedAt });
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
