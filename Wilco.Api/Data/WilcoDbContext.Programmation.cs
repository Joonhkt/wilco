using System.Text.Json.Nodes;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Scheduled maintenances and evacuations: started at the due time by the planner, in the name of whoever scheduled them.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ScheduledMaintenanceRow> ScheduledMaintenances => Set<ScheduledMaintenanceRow>();
}

/// <summary>
///     A scheduled maintenance: the assistant request (JSON), the time, and the identity of who scheduled it (to recalculate their
///     rights at the due time and arm it in their name: the arming given when scheduling holds for the planned time).
/// </summary>
internal sealed class ScheduledMaintenanceRow
{
    public int Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public required string Title { get; set; }

    /// <summary><see cref="MaintenanceRequest" /> in JSON; once started, with the id of its job beside it (<see cref="WithJob" />).</summary>
    public required string RequestJson { get; set; }

    public DateTimeOffset RunAt { get; set; }
    public ScheduledMaintenanceState State { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    ///     Protection of the datacenter when scheduling: a schedule made on a test datacenter (without arming) is never started
    ///     if it has moved to production since.
    /// </summary>
    public DatacenterProtection Protection { get; set; }

    /// <inheritdoc cref="ActionScheduleRow.Arming" />
    public string? Arming { get; set; }

    /// <summary>Identifier of the person (AppUser.Id: arming, audit, job) and their address.</summary>
    public required string UserId { get; set; }

    public required string UserEmail { get; set; }

    /// <summary>Roles of their request (AppUser.Roles) in JSON.</summary>
    public required string UserRolesJson { get; set; }

    /// <summary>What is needed to recalculate their rights at the due time (AccessInputs: principal, token roles, groups) in JSON.</summary>
    public required string AccessJson { get; set; }

    private const string JobKey = "launchedJobId";

    /// <summary>
    ///     The request kept, with the id of the job it started: written by the scheduler only, on a started row (its seal is no longer read). Whoever
    ///     reads the request does not see this key, an older version included.
    /// </summary>
    public static string WithJob(string requestJson, string jobId)
    {
        var kept = JsonNode.Parse(requestJson) as JsonObject ?? new JsonObject();
        kept[JobKey] = jobId;
        return kept.ToJsonString();
    }

    /// <summary>Id of the job that this row started; null before, or when an older version started it.</summary>
    public string? JobId() => State == ScheduledMaintenanceState.Done && JsonNode.Parse(RequestJson) is JsonObject kept ? kept[JobKey]?.GetValue<string>() : null;
}

internal sealed class ScheduledMaintenanceRowConfiguration : IEntityTypeConfiguration<ScheduledMaintenanceRow>
{
    public void Configure(EntityTypeBuilder<ScheduledMaintenanceRow> builder)
    {
        builder.ToTable("scheduled_maintenances");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.Title).HasMaxLength(256);
        // Carries the identity of the chosen machines: no length limit.
        builder.Property(x => x.RequestJson).HasColumnType("text");
        builder.Property(x => x.Arming).HasColumnType("text");
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        // Rows from before the column: "Test" (migration), the most cautious: refused if the datacenter is in production.
        builder.Property(x => x.Protection).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Message).HasMaxLength(2000);
        builder.Property(x => x.UserId).HasMaxLength(256);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.Property(x => x.UserRolesJson).HasMaxLength(4000);
        builder.Property(x => x.AccessJson).HasMaxLength(8000);
        builder.HasIndex(x => new { x.State, x.RunAt });
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
