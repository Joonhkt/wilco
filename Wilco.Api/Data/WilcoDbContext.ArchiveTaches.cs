using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Archive of the Proxmox tasks: the finished tasks of each node (and of each PBS server), kept beyond what Proxmox keeps,
///     and how far the collection of each node has got.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ArchivedTaskRow> ArchivedTasks => Set<ArchivedTaskRow>();
    internal DbSet<TaskArchiveCursorRow> TaskArchiveCursors => Set<TaskArchiveCursorRow>();
}

/// <summary>Finished task, as Proxmox listed it; name of the targeted VM at the time of collection.</summary>
internal sealed class ArchivedTaskRow
{
    public long Id { get; set; }

    /// <summary>Datacenter or PBS server.</summary>
    public required string EndpointId { get; set; }

    public required string Upid { get; set; }
    public required string Node { get; set; }
    public required string Type { get; set; }
    public string? TargetId { get; set; }

    /// <summary>Targeted VMID (numeric target of a PVE datacenter), for the Tasks tab of a VM.</summary>
    public int? VmId { get; set; }

    public string? TargetName { get; set; }
    public string ProxmoxUser { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public TaskState State { get; set; }
    public string? ExitStatus { get; set; }
}

/// <summary>Collection of a node (PBS: "localhost"): where to read the new tasks from, how far back it has gone.</summary>
internal sealed class TaskArchiveCursorRow
{
    public required string EndpointId { get; set; }
    public required string Node { get; set; }
    public long? Since { get; set; }
    public long? Oldest { get; set; }
    public bool BackfillDone { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class ArchivedTaskRowConfiguration : IEntityTypeConfiguration<ArchivedTaskRow>
{
    public void Configure(EntityTypeBuilder<ArchivedTaskRow> builder)
    {
        builder.ToTable("archived_tasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.EndpointId).HasMaxLength(64);
        // Order of the UPIDs of a same second: that of C# (ordinal), whatever the database collation.
        builder.Property(x => x.Upid).HasMaxLength(512).UseCollation("C");
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.Property(x => x.Type).HasMaxLength(64);
        builder.Property(x => x.TargetId).HasMaxLength(256);
        builder.Property(x => x.TargetName).HasMaxLength(256);
        builder.Property(x => x.ProxmoxUser).HasMaxLength(256);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ExitStatus).HasMaxLength(1024);
        builder.HasIndex(x => new { x.EndpointId, x.Upid }).IsUnique();
        builder.HasIndex(x => new { x.EndpointId, x.StartedAt });
        builder.HasIndex(x => new { x.EndpointId, x.VmId, x.StartedAt });
        builder.HasIndex(x => x.StartedAt);
        // Datacenter or PBS removed from wilco: its history goes with it.
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TaskArchiveCursorRowConfiguration : IEntityTypeConfiguration<TaskArchiveCursorRow>
{
    public void Configure(EntityTypeBuilder<TaskArchiveCursorRow> builder)
    {
        builder.ToTable("task_archive_cursors");
        builder.HasKey(x => new { x.EndpointId, x.Node });
        builder.Property(x => x.EndpointId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(128);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}
