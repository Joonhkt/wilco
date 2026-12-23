using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>wilco log of the steps: what a step said and decided along the way, for the "Log" window.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<JobStepEventRow> JobStepEvents => Set<JobStepEventRow>();
}

/// <summary>
///     Event of a step (message, waiting measurement, retry…), deleted with its job (cascading foreign key: the purge of the jobs by the
///     existing retention takes it too). The text is masked of secrets before being written.
/// </summary>
internal sealed class JobStepEventRow
{
    public long Id { get; set; }
    public required string JobId { get; set; }
    public int Index { get; set; }
    public DateTimeOffset At { get; set; }
    public JobJournalKind Kind { get; set; }
    public required string Text { get; set; }
    public string? Upid { get; set; }
}

internal sealed class JobStepEventRowConfiguration : IEntityTypeConfiguration<JobStepEventRow>
{
    public void Configure(EntityTypeBuilder<JobStepEventRow> builder)
    {
        builder.ToTable("job_step_events");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.Property(x => x.JobId).HasMaxLength(40);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Text).HasMaxLength(JobRows.MessageMaxLength);
        builder.Property(x => x.Upid).HasMaxLength(JobRows.UpidMaxLength);
        builder.HasIndex(x => new { x.JobId, x.Index, x.At });
        builder.HasOne<JobRow>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
    }
}
