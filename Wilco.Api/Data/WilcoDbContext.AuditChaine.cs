using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Append-only, chained audit: the outcome of a Proxmox task is no longer carried over onto the row that started it,
///     it is added into <c>audit_issues_taches</c>; the log is read through the <see cref="AuditLogView" /> view, which joins the outcome.
/// </summary>
public sealed partial class WilcoDbContext
{
    /// <summary>Read view of the log: each row with the outcome of its task (success, state, duration), like the former in-place carry-over.</summary>
    internal const string AuditLogView = "audit_log_lu";

    /// <summary>Key of the transaction lock that queues the appends to the log (order of the identifiers = order of the chain).</summary>
    internal const long AuditChainLock = 0x5743_4155_4449_5401;

    internal DbSet<AuditTaskOutcomeRow> AuditTaskOutcomes => Set<AuditTaskOutcomeRow>();
}

/// <summary>Outcome of a Proxmox task started by a log entry (one row per carry-over; the most recent gives the state and duration).</summary>
internal sealed class AuditTaskOutcomeRow
{
    public long Id { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public required string Upid { get; set; }
    public bool Success { get; set; }
    public required string TaskStatus { get; set; }
    public long? DurationMs { get; set; }
    public byte[]? PreviousHash { get; set; }
    public byte[]? Hash { get; set; }

    /// <summary>Canonical row (format 1): everything that is written, except the identifier given by the database and the hashes.</summary>
    public byte[] Canonical() => new AuditCanonical(1)
        .Time(RecordedAt).Text(Upid).Flag(Success).Text(TaskStatus).Number(DurationMs)
        .ToArray();
}

internal sealed class AuditTaskOutcomeRowConfiguration : IEntityTypeConfiguration<AuditTaskOutcomeRow>
{
    public void Configure(EntityTypeBuilder<AuditTaskOutcomeRow> builder)
    {
        builder.ToTable("audit_issues_taches");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.HasIndex(x => x.Upid);
    }
}

/// <summary>Canonical row of a log entry.</summary>
internal static class AuditEntryCanonical
{
    /// <summary>Format 1: everything written on append, except the identifier given by the database, the computed short form and the hashes.</summary>
    public static byte[] Canonical(this AuditEntryRow row) => new AuditCanonical(1)
        .Time(row.Timestamp).Text(row.UserId).Text(row.UserEmail).Text(row.Action).Text(row.EntityType).Text(row.EntityId).Text(row.EntityName)
        .Text(row.DatacenterId).Text(row.DatacenterName).Text(row.Details).Text(row.DetailParts).Flag(row.Success).Number(row.DurationMs)
        .Text(row.IpAddress).Text(row.CorrelationId).Text(row.Upid).Text(row.TaskStatus).Text(row.OperationNumber).Text(row.Origin)
        .ToArray();
}
