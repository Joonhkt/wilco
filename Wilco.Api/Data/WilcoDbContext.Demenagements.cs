using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Relocations: one row per relocated VM, for the follow-up, the end, the kept original and its reminder.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<RelocationRow> Relocations => Set<RelocationRow>();
}

/// <summary>
///     The relocation of a VM: departure, arrival, path, state, new address, VM kept stopped (the original, or the copy after a
///     way back) and its reminder; the person who relocated it (reminder in their language).
/// </summary>
internal sealed class RelocationRow
{
    public long Id { get; set; }
    public string? JobId { get; set; }
    public required string UserId { get; set; }
    public string? UserEmail { get; set; }
    public required string SourceId { get; set; }
    public required string SourceName { get; set; }
    public int VmId { get; set; }

    /// <summary>Number on arrival when it differs (its own was taken there); null: the same.</summary>
    public int? TargetVmId { get; set; }

    public required string Name { get; set; }
    public GuestType Type { get; set; }
    public required string DestinationId { get; set; }
    public required string DestinationName { get; set; }
    public string? DestinationNode { get; set; }
    public RelocationMode Mode { get; set; }
    public RelocationState State { get; set; }
    public string? NewIp { get; set; }
    public string? NewNetwork { get; set; }
    public string? NewGateway { get; set; }
    public bool ManualIp { get; set; }
    public bool Interrupted { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }
    public DateTimeOffset? ReminderSentAt { get; set; }
    public bool KeptOnSource { get; set; } = true;
    public long KeptBytes { get; set; }
    public string? KeptStorage { get; set; }

    /// <summary>Number of the copy on arrival.</summary>
    public int ArrivalVmId => TargetVmId ?? VmId;

    /// <summary>Number of the kept VM: the original at departure, the copy at arrival after a way back.</summary>
    public int KeptVmId => KeptOnSource ? VmId : ArrivalVmId;

    public RelocationDto ToDto() => new()
    {
        Id = Id, JobId = JobId, SourceId = SourceId, SourceName = SourceName, VmId = VmId, TargetVmId = ArrivalVmId, Name = Name, Type = Type, DestinationId = DestinationId,
        DestinationName = DestinationName, DestinationNode = DestinationNode, Mode = Mode, State = State, NewIp = NewIp, NewNetwork = NewNetwork,
        NewGateway = NewGateway, ManualIp = ManualIp, Interrupted = Interrupted, Reason = Reason, StartedAt = StartedAt, FinishedAt = FinishedAt,
        ReminderAt = ReminderAt, KeptOnSource = KeptOnSource, KeptBytes = KeptBytes, KeptStorage = KeptStorage
    };
}

internal sealed class RelocationRowConfiguration : IEntityTypeConfiguration<RelocationRow>
{
    public void Configure(EntityTypeBuilder<RelocationRow> builder)
    {
        builder.ToTable("relocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.JobId).HasMaxLength(64);
        builder.Property(x => x.UserId).HasMaxLength(100);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.Property(x => x.SourceId).HasMaxLength(64);
        builder.Property(x => x.SourceName).HasMaxLength(200);
        builder.Property(x => x.Name).HasMaxLength(200);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(8);
        builder.Property(x => x.DestinationId).HasMaxLength(64);
        builder.Property(x => x.DestinationName).HasMaxLength(200);
        builder.Property(x => x.DestinationNode).HasMaxLength(63);
        builder.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.NewIp).HasMaxLength(64);
        builder.Property(x => x.NewNetwork).HasMaxLength(64);
        builder.Property(x => x.NewGateway).HasMaxLength(64);
        builder.Property(x => x.Reason).HasMaxLength(2000);
        builder.Property(x => x.KeptStorage).HasMaxLength(100);
        builder.Ignore(x => x.ArrivalVmId);
        builder.Ignore(x => x.KeptVmId);
        // End of a job (Relocate window), kept VMs (inventory, reminders).
        builder.HasIndex(x => x.JobId);
        builder.HasIndex(x => new { x.State, x.ReminderAt });
    }
}
