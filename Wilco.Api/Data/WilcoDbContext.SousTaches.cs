using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Subtasks of the jobs (maintenance of a node…) and technical output of the steps (log of an update, of a Semaphore task).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<JobPhaseRow> JobPhases => Set<JobPhaseRow>();
    internal DbSet<JobStepOutputRow> JobStepOutputs => Set<JobStepOutputRow>();
}

/// <summary>Subtask of a job (deleted with it). Its state follows from its steps; it is copied here for history.</summary>
internal sealed class JobPhaseRow
{
    public required string JobId { get; set; }
    public int Index { get; set; }
    public required string Label { get; set; }
    public string? Description { get; set; }

    /// <summary>Displayed group: the server of a cluster maintenance; null: no group.</summary>
    public string? Group { get; set; }

    public JobState State { get; set; }
    public int Parallelism { get; set; } = 1;
    public bool Blocking { get; set; } = true;
    public bool Planned { get; set; }
    public bool AwaitingDecision { get; set; }
    public string? ContinuedBy { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Label, description and result in each language (JSON per field, like the steps); null: none.</summary>
    public string? Texts { get; set; }
}

/// <summary>
///     Technical output of a step, kept apart so as not to weigh down the reading of jobs: lines separated by "\n", truncated to the
///     last lines ("jobs.sortie.lignes-max" setting).
/// </summary>
internal sealed class JobStepOutputRow
{
    public required string JobId { get; set; }
    public int Index { get; set; }
    public string Text { get; set; } = "";
}

internal sealed class JobPhaseRowConfiguration : IEntityTypeConfiguration<JobPhaseRow>
{
    public void Configure(EntityTypeBuilder<JobPhaseRow> builder)
    {
        builder.ToTable("job_phases");
        builder.HasKey(x => new { x.JobId, x.Index });
        builder.Property(x => x.JobId).HasMaxLength(40);
        builder.Property(x => x.Label).HasMaxLength(JobRows.LabelMaxLength);
        builder.Property(x => x.Description).HasMaxLength(JobRows.MessageMaxLength);
        builder.Property(x => x.Group).HasMaxLength(JobRows.LabelMaxLength);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ContinuedBy).HasMaxLength(JobRows.UserMaxLength);
        builder.Property(x => x.Message).HasMaxLength(JobRows.MessageMaxLength);
        builder.HasOne<JobRow>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class JobStepOutputRowConfiguration : IEntityTypeConfiguration<JobStepOutputRow>
{
    public void Configure(EntityTypeBuilder<JobStepOutputRow> builder)
    {
        builder.ToTable("job_step_outputs");
        builder.HasKey(x => new { x.JobId, x.Index });
        builder.Property(x => x.JobId).HasMaxLength(40);
        builder.HasOne<JobRow>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
    }
}
