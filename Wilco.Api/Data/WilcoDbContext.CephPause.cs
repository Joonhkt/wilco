using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Ceph "in maintenance": who set noout. At the end of the maintenance, wilco removes without asking the noout it set and asks the
///     question for one that was already there.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<CephPauseMarkRow> CephPauseMarks => Set<CephPauseMarkRow>();
}

/// <summary>Noout of a datacenter seen when Ceph was put in maintenance: set by wilco, or already set before it.</summary>
internal sealed class CephPauseMarkRow
{
    public string DatacenterId { get; set; } = "";

    /// <summary>True: noout was set by wilco (removed without asking at the end); false: it was already set (question before removing it).</summary>
    public bool NooutSetByWilco { get; set; }

    public DateTimeOffset SetAt { get; set; }
}

internal sealed class CephPauseMarkRowConfiguration : IEntityTypeConfiguration<CephPauseMarkRow>
{
    public void Configure(EntityTypeBuilder<CephPauseMarkRow> builder)
    {
        builder.ToTable("ceph_pause_marks");
        builder.HasKey(x => x.DatacenterId);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
    }
}
