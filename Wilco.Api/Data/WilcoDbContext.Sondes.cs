using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Gatus probes: what wilco monitors at the clients', and where the alert of each client goes.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ProbeRow> Probes => Set<ProbeRow>();
    internal DbSet<ProbeClientAlertRow> ProbeClientAlerts => Set<ProbeClientAlertRow>();
}

internal sealed class ProbeRow
{
    public int Id { get; set; }
    public required string ClientCode { get; set; }
    public string? DatacenterId { get; set; }
    public int? VmId { get; set; }
    public required string Name { get; set; }
    public required string Type { get; set; }
    public required string Target { get; set; }

    /// <summary>Gatus conditions, in JSON (array of texts).</summary>
    public string Conditions { get; set; } = "[]";

    public int IntervalSeconds { get; set; } = 60;
    public int AlertAfterFailures { get; set; }

    /// <summary>Fields specific to the type (ProbeOptions), in JSON.</summary>
    public string Options { get; set; } = "{}";

    /// <summary>Paused: written "enabled: false" in wilco.yaml, the probe no longer runs and does not alert.</summary>
    public bool Paused { get; set; }
}

internal sealed class ProbeClientAlertRow
{
    public required string ClientCode { get; set; }
    public bool Teams { get; set; }
    public string? EmailTo { get; set; }
    public bool Webhook { get; set; }
}

internal sealed class ProbeRowConfiguration : IEntityTypeConfiguration<ProbeRow>
{
    public void Configure(EntityTypeBuilder<ProbeRow> builder)
    {
        builder.ToTable("probes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ClientCode).HasMaxLength(64);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(100);
        builder.Property(x => x.Type).HasMaxLength(32);
        builder.Property(x => x.Target).HasMaxLength(500);
        builder.HasIndex(x => new { x.ClientCode, x.Name }).IsUnique();
    }
}

internal sealed class ProbeClientAlertRowConfiguration : IEntityTypeConfiguration<ProbeClientAlertRow>
{
    public void Configure(EntityTypeBuilder<ProbeClientAlertRow> builder)
    {
        builder.ToTable("probe_client_alerts");
        builder.HasKey(x => x.ClientCode);
        builder.Property(x => x.ClientCode).HasMaxLength(64);
        builder.Property(x => x.EmailTo).HasMaxLength(320);
    }
}
