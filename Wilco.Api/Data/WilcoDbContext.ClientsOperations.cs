using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Client operations: catalogue of operations (Semaphore templates presented to support) and Semaphore tasks started by
///     the application for a client (who, what, when, with which parameters, and their outcome).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClientOperationRow> ClientOperations => Set<ClientOperationRow>();
    internal DbSet<ClientRunRow> ClientRuns => Set<ClientRunRow>();
}

/// <summary>Operation of the catalogue. Never deleted (started tasks refer to it): disabled, it leaves the pages.</summary>
internal sealed class ClientOperationRow
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int Id { get; set; }
    public int ProjectId { get; set; }
    public int TemplateId { get; set; }
    public string TemplateName { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Description { get; set; }
    public ClientOperationCategory Category { get; set; }
    public string Capability { get; set; } = "";

    /// <summary>Parameters (list of <see cref="ClientOperationParameter" />), in JSON.</summary>
    public string ParametersJson { get; set; } = "[]";

    public ClientOperationConfirmation Confirmation { get; set; }
    public bool Active { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>xmin system column: concurrency token of the catalogue form.</summary>
    public uint Version { get; set; }

    public IReadOnlyList<ClientOperationParameter> Parameters
    {
        get => JsonSerializer.Deserialize<List<ClientOperationParameter>>(ParametersJson, Json) ?? [];
        set => ParametersJson = JsonSerializer.Serialize(value, Json);
    }

    /// <summary>A secret has neither a default nor choices; an old row may still hold some, never given back.</summary>
    private static ClientOperationParameter Shown(ClientOperationParameter parameter) =>
        parameter.Type == ClientParameterType.Secret ? parameter with { DefaultValue = null, Choices = [] } : parameter;

    public ClientOperationDto ToDto() => new()
    {
        Id = Id, ProjectId = ProjectId, TemplateId = TemplateId, TemplateName = TemplateName, Label = Label, Description = Description,
        Category = Category, Capability = Capability, Parameters = [.. Parameters.Select(Shown)], Confirmation = Confirmation,
        Active = Active, SortOrder = SortOrder, CreatedAt = CreatedAt, CreatedBy = CreatedBy, UpdatedAt = UpdatedAt, UpdatedBy = UpdatedBy,
        Version = Version
    };
}

/// <summary>
///     Semaphore task started by the application for a client: Semaphore only sees the service account, this row keeps the person.
///     Finished (<see cref="EndedAt" /> filled in) only once: whoever saves it logs the end in the audit.
/// </summary>
internal sealed class ClientRunRow
{
    public long Id { get; set; }
    public string ClientCode { get; set; } = "";
    public string ClientName { get; set; } = "";
    public string? DatacenterId { get; set; }
    public ClientRunKind Kind { get; set; }
    public int? OperationId { get; set; }
    public string Label { get; set; } = "";
    public ClientOperationCategory Category { get; set; }

    /// <summary>Function that allowed the start (and allows stopping).</summary>
    public string Capability { get; set; } = "";

    public int ProjectId { get; set; }
    public int TemplateId { get; set; }

    /// <summary>Task no. in Semaphore; negative: launched without a clear answer, number not known (yet).</summary>
    public int TaskId { get; set; }

    /// <summary>Launched without a clear answer: the task may be running, it is looked for in Semaphore.</summary>
    public bool LaunchUnknown => TaskId < 0;

    /// <summary>Task no. to show: 0 as long as it is not known.</summary>
    public int ShownTaskId => Math.Max(0, TaskId);

    public int? EnvironmentId { get; set; }
    public SemaphoreTaskStatus Status { get; set; } = SemaphoreTaskStatus.Waiting;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string UserId { get; set; } = "";
    public string UserEmail { get; set; } = "";

    /// <summary>Displayed parameters (secrets masked), list of <see cref="ClientRunValue" /> in JSON.</summary>
    public string ValuesJson { get; set; } = "[]";

    public string? Reason { get; set; }
    public string? Message { get; set; }

    /// <summary>Operation number given at start: the end of the task takes it again; null before.</summary>
    public string? OperationNumber { get; set; }

    public IReadOnlyList<ClientRunValue> Values
    {
        get => JsonSerializer.Deserialize<List<ClientRunValue>>(ValuesJson, ClientOperationRow.Json) ?? [];
        set => ValuesJson = JsonSerializer.Serialize(value, ClientOperationRow.Json);
    }

    public ClientRunDto ToDto(bool canStop = false) => new()
    {
        Id = Id, ClientCode = ClientCode, ClientName = ClientName, Kind = Kind, OperationId = OperationId, Label = Label, Category = Category,
        ProjectId = ProjectId, TemplateId = TemplateId, TaskId = ShownTaskId, Status = Status, StartedAt = StartedAt,
        EndedAt = EndedAt, User = PersonNames.Display(UserEmail), Values = Values, Reason = Reason, Message = Message, OperationNumber = OperationNumber,
        CanStop = canStop && EndedAt is null && !LaunchUnknown
    };
}

internal sealed class ClientOperationRowConfiguration : IEntityTypeConfiguration<ClientOperationRow>
{
    public void Configure(EntityTypeBuilder<ClientOperationRow> builder)
    {
        builder.ToTable("client_operations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.TemplateName).HasMaxLength(200);
        builder.Property(x => x.Label).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Capability).HasMaxLength(40);
        builder.Property(x => x.ParametersJson).HasColumnType("jsonb");
        builder.Property(x => x.Confirmation).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
        builder.Property(x => x.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        builder.Ignore(x => x.Parameters);
        builder.HasIndex(x => new { x.ProjectId, x.TemplateId });
    }
}

internal sealed class ClientRunRowConfiguration : IEntityTypeConfiguration<ClientRunRow>
{
    public void Configure(EntityTypeBuilder<ClientRunRow> builder)
    {
        builder.ToTable("client_runs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.Property(x => x.ClientName).HasMaxLength(200);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Label).HasMaxLength(100);
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Capability).HasMaxLength(40);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.UserId).HasMaxLength(200);
        builder.Property(x => x.UserEmail).HasMaxLength(200);
        builder.Property(x => x.ValuesJson).HasColumnType("jsonb");
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.Message).HasMaxLength(1000);
        builder.Property(x => x.OperationNumber).HasMaxLength(Entities.Services.OperationNumber.MaxLength);
        builder.Ignore(x => x.Values);
        builder.HasIndex(x => new { x.ClientCode, x.StartedAt });
        builder.HasIndex(x => new { x.ProjectId, x.TaskId }).IsUnique();
        // Tasks not finished yet: read again by the background follow-up.
        builder.HasIndex(x => x.EndedAt);
    }
}
