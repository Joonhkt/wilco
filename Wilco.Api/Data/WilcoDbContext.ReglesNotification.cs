using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Rules of Settings › Notifications: one row per changed event; without a row, the default rule of the catalogue.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NotificationRuleRow> NotificationRules => Set<NotificationRuleRow>();

    internal DbSet<NotificationStateRow> NotificationStates => Set<NotificationStateRow>();
}

internal sealed class NotificationRuleRow
{
    public required string EventId { get; set; }
    public bool Health { get; set; }
    public bool Report { get; set; }
    public bool Immediate { get; set; }

    /// <summary>Chosen systems, separated by commas ("Smtp,Teams").</summary>
    public string Systems { get; set; } = "";

    /// <summary>Chosen outgoing webhooks, identifiers separated by commas.</summary>
    public string Webhooks { get; set; } = "";

    public int? Threshold { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>
///     Ongoing event seen by the notification engine: since when, and whether it has already been sent (a single send as long as it lasts);
///     the row disappears when the event stops.
/// </summary>
internal sealed class NotificationStateRow
{
    /// <summary>"événement|datacenter|sujet".</summary>
    public required string Key { get; set; }

    public required string EventId { get; set; }
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

internal sealed class NotificationRuleRowConfiguration : IEntityTypeConfiguration<NotificationRuleRow>
{
    public void Configure(EntityTypeBuilder<NotificationRuleRow> builder)
    {
        builder.ToTable("notification_rules");
        builder.HasKey(x => x.EventId);
        builder.Property(x => x.EventId).HasMaxLength(64);
        builder.Property(x => x.Systems).HasMaxLength(200);
        builder.Property(x => x.Webhooks).HasMaxLength(2000).HasDefaultValue("");
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class NotificationStateRowConfiguration : IEntityTypeConfiguration<NotificationStateRow>
{
    public void Configure(EntityTypeBuilder<NotificationStateRow> builder)
    {
        builder.ToTable("notification_states");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(400);
        builder.Property(x => x.EventId).HasMaxLength(64);
    }
}
