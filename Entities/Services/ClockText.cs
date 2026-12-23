using System.Globalization;

namespace Entities.Services;

/// <summary>Local time written in the invariant culture (job tracking, log of an action): "14:05", "14:05:30".</summary>
public static class ClockText
{
    /// <summary>Local hour and minutes: "14:05".</summary>
    public static string Minutes(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Local hour, minutes and seconds: "14:05:30".</summary>
    public static string Seconds(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}
