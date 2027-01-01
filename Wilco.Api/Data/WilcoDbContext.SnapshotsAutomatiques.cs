using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Automatic deletion of the snapshot taken before a package update: one row per VM and per job, kept in the database to
///     survive an API restart, started at the due time in the name of the person who started the update.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<SnapshotExpiryRow> SnapshotExpiries => Set<SnapshotExpiryRow>();
}

/// <summary>
///     A snapshot to delete on its own: the VM, the job that took it, the chosen delay, the planned time and how far the deletion has got; plus
///     the identity of who started the update (rights recalculated at the due time, arming given at start: like a scheduled maintenance).
/// </summary>
internal sealed class SnapshotExpiryRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string VmName { get; set; }
    public GuestType VmType { get; set; }
    public required string JobId { get; set; }
    public required string Snapshot { get; set; }
    public SnapshotAutoDelete Mode { get; set; }

    /// <summary>Free delay in hours (<see cref="SnapshotAutoDelete.Custom" />), null otherwise.</summary>
    public int? Hours { get; set; }

    /// <summary>Planned time; null for "0 min" (decided at the end of the update).</summary>
    public DateTimeOffset? DueAt { get; set; }

    public SnapshotAutoState State { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Protection of the datacenter at start: started on a test datacenter, the deletion never arms a production one.</summary>
    public DatacenterProtection Protection { get; set; }

    public required string UserId { get; set; }
    public required string UserEmail { get; set; }
    public required string UserRolesJson { get; set; }
    public required string AccessJson { get; set; }

    /// <summary>Its own arming, sealed with what was approved (<c>ScheduleSeals</c>); null: on production, the snapshot is kept.</summary>
    public string? Arming { get; set; }
}

internal sealed class SnapshotExpiryRowConfiguration : IEntityTypeConfiguration<SnapshotExpiryRow>
{
    public void Configure(EntityTypeBuilder<SnapshotExpiryRow> builder)
    {
        builder.ToTable("snapshot_expiries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.VmName).HasMaxLength(256);
        builder.Property(x => x.VmType).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.Snapshot).HasMaxLength(64);
        builder.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Detail).HasMaxLength(2000);
        builder.Property(x => x.Protection).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.UserId).HasMaxLength(256);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.Property(x => x.UserRolesJson).HasMaxLength(4000);
        builder.Property(x => x.AccessJson).HasMaxLength(8000);
        builder.HasIndex(x => new { x.State, x.DueAt });
        builder.HasIndex(x => x.JobId);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
