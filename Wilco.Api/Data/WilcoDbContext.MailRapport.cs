using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Report mail: layout and keywords (one row), scheduled sends (one per time slot, figures kept).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ReportLayoutRow> ReportLayouts => Set<ReportLayoutRow>();

    internal DbSet<ReportMailSendRow> ReportMailSends => Set<ReportMailSendRow>();
}

/// <summary>Layout of the report mail (JSON of <c>ReportLayoutDto</c>); without a row, the default one.</summary>
internal sealed class ReportLayoutRow
{
    public int Id { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>
///     Scheduled send of the report mail: one per time slot (unique index, reserved before sending: never two mails), outcome, and the figures
///     sent (keyword → value, JSON) for "What changed" in the next report.
/// </summary>
internal sealed class ReportMailSendRow
{
    public long Id { get; set; }

    /// <summary>Time slot: "2026-10-19T08" (planned local date and time).</summary>
    public required string Slot { get; set; }

    public DateTimeOffset SentAt { get; set; }
    public string Outcome { get; set; } = "";
    public string Figures { get; set; } = "{}";
}

internal sealed class ReportLayoutRowConfiguration : IEntityTypeConfiguration<ReportLayoutRow>
{
    public void Configure(EntityTypeBuilder<ReportLayoutRow> builder)
    {
        builder.ToTable("report_layouts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class ReportMailSendRowConfiguration : IEntityTypeConfiguration<ReportMailSendRow>
{
    public void Configure(EntityTypeBuilder<ReportMailSendRow> builder)
    {
        builder.ToTable("report_mail_sends");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Slot).HasMaxLength(32);
        builder.Property(x => x.Outcome).HasMaxLength(500);
        builder.HasIndex(x => x.Slot).IsUnique();
    }
}
