using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Muted notifications of a datacenter (datacenter page): mail, Teams and webhooks skipped until the muting ends; Health
///     and on-screen alerts remain.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NotificationSilenceRow> NotificationSilences => Set<NotificationSilenceRow>();
}

/// <summary>Muting of the notifications of a datacenter: one row per datacenter, the last one wins; "Restore" removes it.</summary>
internal sealed class NotificationSilenceRow
{
    public string DatacenterId { get; set; } = "";
    public DateTimeOffset Until { get; set; }
    public string SetBy { get; set; } = "";
    public DateTimeOffset SetAt { get; set; }

    /// <summary>Critical events go out despite the mute.</summary>
    public bool AllowCritical { get; set; } = true;
}

internal sealed class NotificationSilenceRowConfiguration : IEntityTypeConfiguration<NotificationSilenceRow>
{
    public void Configure(EntityTypeBuilder<NotificationSilenceRow> builder)
    {
        builder.ToTable("notification_silences");
        builder.HasKey(x => x.DatacenterId);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.SetBy).HasMaxLength(200);
        builder.Property(x => x.AllowCritical).HasDefaultValue(true);
    }
}
