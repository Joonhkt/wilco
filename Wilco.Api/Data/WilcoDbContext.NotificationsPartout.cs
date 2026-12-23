using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Every notification through every means: the notifications kept for the bell (one row per kind, object and audience,
///     filtered by the rights of whoever reads it) and the family × means choices of each person and the defaults of each profile.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<BellPostRow> BellPosts => Set<BellPostRow>();
    internal DbSet<NotificationChoiceRow> NotificationChoices => Set<NotificationChoiceRow>();
    internal DbSet<NotificationDestinationRow> NotificationDestinations => Set<NotificationDestinationRow>();
}

/// <summary>
///     Personal destination of a person: their Teams (direct message through Entra ID: object identifier of the person) or their webhook
///     (address stored in the vault, empty column; only the host is kept in clear text). Only one of each kind per person.
/// </summary>
internal sealed class NotificationDestinationRow
{
    public required string Id { get; set; }
    public required string OwnerId { get; set; }
    public NotificationRoute Route { get; set; }
    public string Format { get; set; } = "";
    public string Host { get; set; } = "";

    /// <summary>Webhook address: empty (in the vault), or encrypted in rollback.</summary>
    public string Url { get; set; } = "";

    /// <summary>Teams: object identifier of the person in Entra ID.</summary>
    public string? TeamsUserId { get; set; }

    public string? Label { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastTestAt { get; set; }
    public bool? LastTestSuccess { get; set; }
    public string? LastTestMessage { get; set; }
}

internal sealed class NotificationDestinationRowConfiguration : IEntityTypeConfiguration<NotificationDestinationRow>
{
    public void Configure(EntityTypeBuilder<NotificationDestinationRow> builder)
    {
        builder.ToTable("notification_destinations");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.OwnerId, x.Route }).IsUnique();
        builder.Property(x => x.Id).HasMaxLength(32);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Route).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Format).HasMaxLength(20);
        builder.Property(x => x.Host).HasMaxLength(253);
        builder.Property(x => x.Url).HasMaxLength(2000);
        builder.Property(x => x.TeamsUserId).HasMaxLength(100);
        builder.Property(x => x.Label).HasMaxLength(200);
        builder.Property(x => x.LastTestMessage).HasMaxLength(1000);
    }
}

/// <summary>
///     A notification kept for the bell: stable key (no duplicate), family, audience (datacenter, client, capability, person), texts in
///     each language (JSON "language → [title, detail]"), link, date. Erased after the retention of the read ones.
/// </summary>
internal sealed class BellPostRow
{
    public long Id { get; set; }
    public required string Key { get; set; }
    public BellFamily Family { get; set; }
    public required string Kind { get; set; }
    public BellPostScope Scope { get; set; }
    public required string ScopeId { get; set; }
    public string Texts { get; set; } = "{}";
    public string Link { get; set; } = "/";
    public BellTone Tone { get; set; } = BellTone.Info;
    public DateTimeOffset At { get; set; }
}

/// <summary>
///     A family × means choice: of a person (<see cref="IsProfile" /> false, sign-in identifier, their address for mail) or default of a
///     profile (profile identifier).
/// </summary>
internal sealed class NotificationChoiceRow
{
    public bool IsProfile { get; set; }
    public required string OwnerId { get; set; }
    public BellFamily Family { get; set; }
    public NotificationRoute Route { get; set; }
    public bool Enabled { get; set; }
    public string? Email { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class BellPostRowConfiguration : IEntityTypeConfiguration<BellPostRow>
{
    public void Configure(EntityTypeBuilder<BellPostRow> builder)
    {
        builder.ToTable("bell_posts");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.Key).IsUnique();
        builder.HasIndex(x => x.At);
        builder.Property(x => x.Key).HasMaxLength(100);
        builder.Property(x => x.Kind).HasMaxLength(60);
        builder.Property(x => x.ScopeId).HasMaxLength(320);
        builder.Property(x => x.Texts).HasMaxLength(4000);
        builder.Property(x => x.Link).HasMaxLength(1000);
        builder.Property(x => x.Family).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Tone).HasConversion<string>().HasMaxLength(20);
    }
}

internal sealed class NotificationChoiceRowConfiguration : IEntityTypeConfiguration<NotificationChoiceRow>
{
    public void Configure(EntityTypeBuilder<NotificationChoiceRow> builder)
    {
        builder.ToTable("notification_choices");
        builder.HasKey(x => new { x.IsProfile, x.OwnerId, x.Family, x.Route });
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(320);
        builder.Property(x => x.Family).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Route).HasConversion<string>().HasMaxLength(20);
    }
}
