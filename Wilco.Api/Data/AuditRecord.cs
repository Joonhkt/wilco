namespace Wilco.Api.Data;

/// <summary>Entree d'audit a ecrire.</summary>
public sealed record AuditRecord
{
    public DateTimeOffset Timestamp { get; init; }
    public required string UserId { get; init; }
    public required string UserEmail { get; init; }
    public required string Action { get; init; }
    public required string EntityType { get; init; }
    public required string EntityId { get; init; }
    public string? EntityName { get; init; }
    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public string? Details { get; init; }

    /// <summary>Detail in neutral form (Messages key and values, JSON); null: row whose detail is only the written text.</summary>
    public string? DetailParts { get; init; }

    public bool Success { get; init; }
    public long DurationMs { get; init; }
    public string? IpAddress { get; init; }
    public string? CorrelationId { get; init; }
    public string? Upid { get; init; }
    public string? TaskStatus { get; init; }

    /// <summary>Code of the operation to number (null: entry without a number).</summary>
    public Entities.Services.OperationCode? Code { get; init; }

    /// <summary>Datacenter number (0 outside a datacenter).</summary>
    public int DatacenterNumber { get; init; }

    /// <summary>Local start time: the year and month of the number.</summary>
    public DateTimeOffset LocalTime { get; init; }

    /// <summary>Number already given (entry of an already numbered operation: end of a job, manual action); taken as is.</summary>
    public string? OperationNumber { get; init; }

    /// <summary>Origin of the action (<see cref="Entities.Models.AuditOrigins" />).</summary>
    public string? Origin { get; init; }
}
