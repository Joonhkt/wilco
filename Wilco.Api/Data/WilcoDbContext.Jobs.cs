using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Job history (tools and lab): the job at its start, each step change, then its end.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<JobRow> Jobs => Set<JobRow>();
    internal DbSet<JobStepRow> JobSteps => Set<JobStepRow>();
}

/// <summary>Job of a tool or of the lab (the real-time state stays in memory, in the JobRunner).</summary>
internal sealed class JobRow
{
    public required string Id { get; set; }
    public required string Tool { get; set; }
    public required string Title { get; set; }
    public required string DatacenterId { get; set; }
    public string DatacenterName { get; set; } = "";
    public string RequestedBy { get; set; } = "";
    public string? RequestedById { get; set; }
    public string? CorrelationId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public JobState State { get; set; }
    public int Parallelism { get; set; } = 1;
    public List<JobStepRow> Steps { get; set; } = [];

    /// <summary>Page that started the job (relative path), null if unknown.</summary>
    public string? Origin { get; set; }

    /// <summary>Operation number ("21971.26A-12"), given at start; null for a job from before the numbering.</summary>
    public string? OperationNumber { get; set; }

    /// <summary>Short form of the number ("26A-42"), column computed by the database (indexed search).</summary>
    public string? OperationShort { get; set; }

    /// <summary>Person who resumed the job (maintenance stopped before the end), and when; null otherwise.</summary>
    public string? ResumedBy { get; set; }

    public DateTimeOffset? ResumedAt { get; set; }

    /// <summary>End of the arming held by the job, null once it holds none (never held, or its person disarmed).</summary>
    public DateTimeOffset? ArmedUntil { get; set; }

    /// <summary>What is needed to resume the job (maintenance of a node: node and request, JSON); null for a job that cannot be resumed.</summary>
    public string? ResumeData { get; set; }

    /// <summary>Title in each language (JSON { "title": { "fr": …, "en": … } }); null: older job, or title without another language.</summary>
    public string? Texts { get; set; }
}

/// <summary>Step of a job (deleted with it).</summary>
internal sealed class JobStepRow
{
    public required string JobId { get; set; }
    public int Index { get; set; }
    public required string Label { get; set; }
    public JobState State { get; set; }
    public string? Upid { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Subtask of the step (0: job without subtasks).</summary>
    public int Phase { get; set; }

    /// <summary>Manual action (JSON of JobManualActionDto), null for an ordinary step.</summary>
    public string? Manual { get; set; }

    /// <summary>A technical output is kept (table job_step_outputs).</summary>
    public bool HasOutput { get; set; }

    /// <summary>Label and message in each language (JSON { "label": { "fr": …, "en": … }, "message": … }); null: none.</summary>
    public string? Texts { get; set; }
}

internal sealed class JobRowConfiguration : IEntityTypeConfiguration<JobRow>
{
    public void Configure(EntityTypeBuilder<JobRow> builder)
    {
        builder.ToTable("jobs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(40);
        builder.Property(x => x.Tool).HasMaxLength(40);
        builder.Property(x => x.Title).HasMaxLength(JobRows.TitleMaxLength);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.DatacenterName).HasMaxLength(JobRows.NameMaxLength);
        builder.Property(x => x.RequestedBy).HasMaxLength(JobRows.UserMaxLength);
        builder.Property(x => x.RequestedById).HasMaxLength(JobRows.UserMaxLength);
        builder.Property(x => x.CorrelationId).HasMaxLength(JobRows.CorrelationMaxLength);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Origin).HasMaxLength(JobRows.OriginMaxLength);
        builder.Property(x => x.ResumedBy).HasMaxLength(JobRows.UserMaxLength);
        builder.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.JobId).OnDelete(DeleteBehavior.Cascade);
        // History (most recent first) and purge: everything goes by the start date.
        builder.HasIndex(x => x.StartedAt);
        builder.Property(x => x.OperationNumber).HasMaxLength(Entities.Services.OperationNumber.MaxLength);
        builder.HasIndex(x => x.OperationNumber).HasFilter("operation_number IS NOT NULL");
        // Short form ("26A-42"), computed by PostgreSQL: searching by short form goes through its index.
        builder.Property(x => x.OperationShort).HasMaxLength(Entities.Services.OperationNumber.MaxLength)
            .HasComputedColumnSql("split_part(operation_number, '.', 2)", stored: true);
        builder.HasIndex(x => x.OperationShort).HasFilter("operation_short IS NOT NULL");
    }
}

internal sealed class JobStepRowConfiguration : IEntityTypeConfiguration<JobStepRow>
{
    public void Configure(EntityTypeBuilder<JobStepRow> builder)
    {
        builder.ToTable("job_steps");
        builder.HasKey(x => new { x.JobId, x.Index });
        builder.Property(x => x.JobId).HasMaxLength(40);
        builder.Property(x => x.Label).HasMaxLength(JobRows.LabelMaxLength);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Upid).HasMaxLength(JobRows.UpidMaxLength);
        builder.Property(x => x.Message).HasMaxLength(JobRows.MessageMaxLength);
        // Proxmox task → job (tasks banner, Tasks tab of a VM): search by UPID.
        builder.HasIndex(x => x.Upid);
    }
}
