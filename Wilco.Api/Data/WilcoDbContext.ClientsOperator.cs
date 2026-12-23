using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Client page "operator view": availability over 24 hours of each service of a client (Uptime Kuma probe), kept once a
///     day by the re-reading of the checks; the Checks tab shows one bar per day.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClientServiceDayRow> ClientServiceDays => Set<ClientServiceDayRow>();

    /// <summary>Erased days of each service, kept as a sum per month.</summary>
    internal DbSet<ClientServiceMonthRow> ClientServiceMonths => Set<ClientServiceMonthRow>();
}

/// <summary>Erased days of a service for a month (first day of the month): sum of the availabilities and number of days.</summary>
internal sealed class ClientServiceMonthRow
{
    public string ClientCode { get; set; } = "";
    public int MonitorId { get; set; }
    public DateOnly Month { get; set; }
    public double Sum { get; set; }
    public int Count { get; set; }
}

internal sealed class ClientServiceMonthRowConfiguration : IEntityTypeConfiguration<ClientServiceMonthRow>
{
    public void Configure(EntityTypeBuilder<ClientServiceMonthRow> builder)
    {
        builder.ToTable("client_service_months");
        builder.HasKey(x => new { x.ClientCode, x.MonitorId, x.Month });
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.HasIndex(x => x.Month);
    }
}

/// <summary>Availability of a service of a client for a day (the last reading of the day wins).</summary>
internal sealed class ClientServiceDayRow
{
    public string ClientCode { get; set; } = "";
    public int MonitorId { get; set; }
    public DateOnly Day { get; set; }
    public double Uptime { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

internal sealed class ClientServiceDayRowConfiguration : IEntityTypeConfiguration<ClientServiceDayRow>
{
    public void Configure(EntityTypeBuilder<ClientServiceDayRow> builder)
    {
        builder.ToTable("client_service_days");
        builder.HasKey(x => new { x.ClientCode, x.MonitorId, x.Day });
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.HasIndex(x => x.Day);
    }
}
