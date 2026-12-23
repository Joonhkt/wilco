using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Dashboards: layouts (personal and default of a role) and daily usage snapshots (steering).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<DashboardLayoutRow> DashboardLayouts => Set<DashboardLayoutRow>();
    internal DbSet<UsageSnapshotRow> UsageSnapshots => Set<UsageSnapshotRow>();
}

/// <summary>Who a layout belongs to.</summary>
internal enum DashboardOwnerKind
{
    /// <summary>A person (sign-in identifier: "user:…", Entra identity…).</summary>
    Person,

    /// <summary>A role (DevOps, Proxmox, Support, Wilco.Pilotage): its default layout, saved by an admin.</summary>
    Role
}

/// <summary>Layout of a dashboard: widgets (order, size, settings) in JSON. Absent: the default layout applies.</summary>
internal sealed class DashboardLayoutRow
{
    public DashboardOwnerKind OwnerKind { get; set; }
    public required string OwnerId { get; set; }
    public required string Board { get; set; }

    /// <summary>Serialised list of <c>WidgetPlacement</c>.</summary>
    public string WidgetsJson { get; set; } = "[]";

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Daily usage snapshot (RAM of the datacenters, lab per team and per profile), for the steering trends.</summary>
internal sealed class UsageSnapshotRow
{
    /// <summary>Day (server local time): one snapshot per day.</summary>
    public DateOnly Day { get; set; }

    public DateTimeOffset TakenAt { get; set; }

    /// <summary>Serialised <c>UsageSnapshotData</c>.</summary>
    public string DataJson { get; set; } = "{}";
}

internal sealed class DashboardLayoutRowConfiguration : IEntityTypeConfiguration<DashboardLayoutRow>
{
    public void Configure(EntityTypeBuilder<DashboardLayoutRow> builder)
    {
        builder.ToTable("dashboard_layouts");
        builder.HasKey(x => new { x.OwnerKind, x.OwnerId, x.Board });
        builder.Property(x => x.OwnerKind).HasConversion<string>().HasMaxLength(8);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Board).HasMaxLength(40);
        builder.Property(x => x.WidgetsJson).HasColumnType("jsonb");
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class UsageSnapshotRowConfiguration : IEntityTypeConfiguration<UsageSnapshotRow>
{
    public void Configure(EntityTypeBuilder<UsageSnapshotRow> builder)
    {
        builder.ToTable("usage_snapshots");
        builder.HasKey(x => x.Day);
        builder.Property(x => x.DataJson).HasColumnType("jsonb");
    }
}
