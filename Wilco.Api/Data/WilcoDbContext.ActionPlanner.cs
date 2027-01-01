using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Action planner: one row per schedule (series of actions on VMs of a datacenter, once or repeated).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ActionScheduleRow> ActionSchedules => Set<ActionScheduleRow>();

    internal DbSet<ActionScheduleRunRow> ActionScheduleRuns => Set<ActionScheduleRunRow>();
}

/// <summary>An actual run of a schedule (started or refused): the calendar shows the past from these rows, never from the computed times.</summary>
internal sealed class ActionScheduleRunRow
{
    public int Id { get; set; }
    public int ScheduleId { get; set; }

    /// <summary>Planned time of the run.</summary>
    public DateTimeOffset DueAt { get; set; }

    /// <summary>Time at which it was actually processed.</summary>
    public DateTimeOffset RanAt { get; set; }

    public ActionRunOutcome Outcome { get; set; }
    public string? Message { get; set; }

    /// <summary>Started job (its result is that of the job), null if refused.</summary>
    public string? JobId { get; set; }
}

internal sealed class ActionScheduleRunRowConfiguration : IEntityTypeConfiguration<ActionScheduleRunRow>
{
    public void Configure(EntityTypeBuilder<ActionScheduleRunRow> builder)
    {
        builder.ToTable("action_schedule_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Message).HasMaxLength(2000);
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.HasIndex(x => new { x.ScheduleId, x.DueAt });
        builder.HasIndex(x => x.RanAt);
        builder.HasOne<ActionScheduleRow>().WithMany().HasForeignKey(x => x.ScheduleId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
///     A schedule: VMs, actions and "when" in JSON, next execution (moved forward before each start: never started twice),
///     result of the last run, and the identity of who scheduled it (rights recalculated at the due time, arming checked at the due time).
/// </summary>
internal sealed class ActionScheduleRow
{
    public int Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string Name { get; set; }
    public required string VmIdsJson { get; set; }

    /// <summary>
    ///     When a person chose the ticked VMs or the Docker host (creation, edit: each was then in the inventory). A VM born
    ///     later under the same number is not the chosen one: never targeted (number taken again). Null: older row, <see cref="CreatedAt" /> applies.
    /// </summary>
    public DateTimeOffset? TargetsSetAt { get; set; }

    /// <summary>Target type; older schedules target VMs.</summary>
    public PlanTargetKind TargetKind { get; set; }

    /// <summary>Ticked nodes (Node type), in JSON.</summary>
    public string NodeNamesJson { get; set; } = "[]";

    /// <summary>Targeted cluster, datacenter, PBS or Docker.</summary>
    public string? TargetId { get; set; }

    /// <summary>
    ///     PBS server armed at scheduling (along with the datacenter): the arming asked at creation holds for the due time. False for
    ///     older schedules and for any other target: they keep the previous behaviour.
    /// </summary>
    public bool PbsArmed { get; set; }

    /// <summary>Its own arming (<see cref="Services.ScheduleSeals" />); null or unreadable: it waits to be saved again before it starts anything on production.</summary>
    public string? Arming { get; set; }

    public required string StepsJson { get; set; }
    public required string WhenJson { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public ActionRunOutcome? LastOutcome { get; set; }
    public string? LastMessage { get; set; }

    /// <summary>
    ///     Address of the former author when the schedule was stopped by their departure (Proxmox identities); null otherwise. Resuming the
    ///     schedule (Planner) erases it and makes the resumer the author.
    /// </summary>
    public string? StoppedByDeparture { get; set; }
    public string? LastJobId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Protection of the datacenter at scheduling: scheduled on a test datacenter, it never runs on a production one.</summary>
    public DatacenterProtection Protection { get; set; }

    public required string UserId { get; set; }
    public required string UserEmail { get; set; }
    public required string UserRolesJson { get; set; }
    public required string AccessJson { get; set; }

    /// <summary>
    ///     Paused by wilco, not by a person: refused, or left by its author. A person who switches it off clears both (<see cref="ForgetRefusal" />), so that a
    ///     save never switches it on again.
    /// </summary>
    public bool IsStoppedByWilco() => !Active && (LastOutcome == ActionRunOutcome.Refused || StoppedByDeparture is not null);

    /// <summary>The refusal shown on its line no longer applies: resumed, or switched off by a person.</summary>
    public void ForgetRefusal()
    {
        if (LastOutcome == ActionRunOutcome.Refused)
            (LastOutcome, LastMessage) = (null, null);
    }
}

internal sealed class ActionScheduleRowConfiguration : IEntityTypeConfiguration<ActionScheduleRow>
{
    public void Configure(EntityTypeBuilder<ActionScheduleRow> builder)
    {
        builder.ToTable("action_schedules");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.VmIdsJson).HasMaxLength(8000);
        builder.Property(x => x.TargetKind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.NodeNamesJson).HasMaxLength(4000);
        builder.Property(x => x.TargetId).HasMaxLength(128);
        builder.Property(x => x.Arming).HasColumnType("text");
        builder.Property(x => x.StepsJson).HasMaxLength(8000);
        builder.Property(x => x.WhenJson).HasMaxLength(1000);
        builder.Property(x => x.LastOutcome).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.LastMessage).HasMaxLength(2000);
        builder.Property(x => x.StoppedByDeparture).HasMaxLength(256);
        builder.Property(x => x.LastJobId).HasMaxLength(64);
        builder.Property(x => x.Protection).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.UserId).HasMaxLength(256);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.Property(x => x.UserRolesJson).HasMaxLength(4000);
        builder.Property(x => x.AccessJson).HasMaxLength(8000);
        builder.HasIndex(x => new { x.Active, x.NextRunAt });
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
