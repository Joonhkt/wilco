namespace Entities.Services;

/// <summary>
///     PBS date in Unix seconds (pure core): PBS gives <c>long.MaxValue</c> for "never" in "estimated-full-date", outside what
///     <see cref="DateTimeOffset.FromUnixTimeSeconds" /> accepts. An absent, zero or out-of-range date means "no date".
/// </summary>
public static class PbsUnixTime
{
    /// <summary>Date, or null if the value is absent, negative or zero, or outside representable dates.</summary>
    public static DateTimeOffset? FromSecondsOrNull(long? seconds) =>
        seconds is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value) : null;
}
