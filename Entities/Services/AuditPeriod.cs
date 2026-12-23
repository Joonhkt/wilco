namespace Entities.Services;

/// <summary>Audit log: "24 h" and "7 d" are the last hours up to now, to the hour, never since midnight.</summary>
public static class AuditPeriod
{
    /// <summary>Start of the "last <paramref name="days" /> days" period: now minus that many times 24 h.</summary>
    public static DateTimeOffset LastDays(DateTimeOffset now, int days) => now.AddDays(-Math.Max(0, days));
}
