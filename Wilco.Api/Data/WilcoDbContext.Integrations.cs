using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Integrations (mail, Teams, Odoo…) and notification log.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<IntegrationRow> Integrations => Set<IntegrationRow>();
    internal DbSet<NotificationRow> Notifications => Set<NotificationRow>();
}

/// <summary>Settings of an integration: one row per type. <see cref="Secret" /> is encrypted (AES-256-GCM) by the repository.</summary>
internal sealed class IntegrationRow
{
    public IntegrationType Type { get; set; }
    public bool Enabled { get; set; }

    /// <summary>Mail: server; Odoo: base URL; Teams: webhook host (display only).</summary>
    public string Url { get; set; } = "";

    public int? Port { get; set; }
    public string Username { get; set; } = "";

    /// <summary>SMTP password, Teams webhook URL or Odoo API key, encrypted; null if none.</summary>
    public string? Secret { get; set; }

    /// <summary>Options specific to the type (<see cref="IntegrationOptions" /> in JSON).</summary>
    public string Options { get; set; } = "{}";

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset? LastTestAt { get; set; }
    public bool? LastTestSuccess { get; set; }
    public string? LastTestMessage { get; set; }
}

/// <summary>Notification attempt (mail, Teams message, Odoo ticket), sent or not: append-only.</summary>
internal sealed class NotificationRow
{
    public long Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public NotificationChannel Channel { get; set; }
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public NotificationStatus Status { get; set; }
    public string? Error { get; set; }

    /// <summary>Odoo: number of the ticket created.</summary>
    public string? Reference { get; set; }

    public string? ReferenceUrl { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? Link { get; set; }
    public string AuthorId { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public long DurationMs { get; set; }
}

internal sealed class IntegrationRowConfiguration : IEntityTypeConfiguration<IntegrationRow>
{
    public void Configure(EntityTypeBuilder<IntegrationRow> builder)
    {
        builder.ToTable("integrations");
        builder.HasKey(x => x.Type);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Url).HasMaxLength(500);
        builder.Property(x => x.Username).HasMaxLength(200);
        builder.Property(x => x.Secret).HasMaxLength(4000);
        builder.Property(x => x.Options).HasColumnType("jsonb");
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
        builder.Property(x => x.LastTestMessage).HasMaxLength(1000);
    }
}

internal sealed class NotificationRowConfiguration : IEntityTypeConfiguration<NotificationRow>
{
    public void Configure(EntityTypeBuilder<NotificationRow> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Recipient).HasMaxLength(1000);
        builder.Property(x => x.Subject).HasMaxLength(300);
        builder.Property(x => x.Error).HasMaxLength(2000);
        builder.Property(x => x.Reference).HasMaxLength(100);
        builder.Property(x => x.ReferenceUrl).HasMaxLength(1000);
        builder.Property(x => x.EntityType).HasMaxLength(40);
        builder.Property(x => x.EntityId).HasMaxLength(100);
        builder.Property(x => x.Link).HasMaxLength(1000);
        builder.Property(x => x.AuthorId).HasMaxLength(200);
        builder.Property(x => x.AuthorName).HasMaxLength(200);
        builder.HasIndex(x => x.CreatedAt);
        // Notifications of an object (e.g. "have the administrators already been warned about this environment?").
        builder.HasIndex(x => new { x.EntityType, x.EntityId }).HasFilter("entity_id IS NOT NULL");
    }
}
