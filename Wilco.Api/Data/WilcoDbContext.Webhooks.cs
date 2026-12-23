using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Outgoing webhooks (Integrations): each one is a system for sending notifications.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<WebhookRow> Webhooks => Set<WebhookRow>();
}

/// <summary>
///     Outgoing webhook: <see cref="Url" /> (which often carries a token) and <see cref="Secret" /> (key of the HMAC signature) encrypted
///     (AES-256-GCM); only <see cref="Host" /> is in clear text, for display.
/// </summary>
internal sealed class WebhookRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }

    /// <summary>Name of <see cref="Entities.Models.WebhookFormat" />.</summary>
    public required string Format { get; set; }

    /// <summary>Full address, encrypted.</summary>
    public required string Url { get; set; }

    public string Host { get; set; } = "";

    /// <summary>Signature secret, encrypted; null: no signature.</summary>
    public string? Secret { get; set; }

    public bool Enabled { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset? LastTestAt { get; set; }
    public bool? LastTestSuccess { get; set; }
    public string? LastTestMessage { get; set; }
}

internal sealed class WebhookRowConfiguration : IEntityTypeConfiguration<WebhookRow>
{
    public void Configure(EntityTypeBuilder<WebhookRow> builder)
    {
        builder.ToTable("webhooks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Format).HasMaxLength(16);
        builder.Property(x => x.Url).HasMaxLength(4000);
        builder.Property(x => x.Host).HasMaxLength(255);
        builder.Property(x => x.Secret).HasMaxLength(4000);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.Property(x => x.LastTestMessage).HasMaxLength(1000);
    }
}
