namespace Entities.Services;

/// <summary>
///     Background re-read pace of a Load view (pure core, shared by API and page): the "Reports re-read" interval, at least the
///     step of the RRD history of its period (re-reading more often brings nothing new).
/// </summary>
public static class LoadRefreshRules
{
    /// <summary>Steps of the Proxmox RRD histories per period (one point per step).</summary>
    public static TimeSpan RrdStep(string? timeframe) => timeframe switch
    {
        "week" or "month" => TimeSpan.FromMinutes(30),
        "year" => TimeSpan.FromHours(3),
        _ => TimeSpan.FromMinutes(1)
    };

    /// <summary>Real pace of a view: at the oldest, the age it reaches before being re-read in the background.</summary>
    public static TimeSpan Rhythm(string? timeframe, TimeSpan interval) => RrdStep(timeframe) > interval ? RrdStep(timeframe) : interval;

    /// <summary>
    ///     Age under which the background pass skips a view: the pace minus half an interval, so that a view read in the previous pass
    ///     (its reading time falls after the start of that pass) is re-read in this pass and not in the next one (otherwise two paces of age).
    /// </summary>
    public static TimeSpan WarmSkipAge(string? timeframe, TimeSpan interval) => Rhythm(timeframe, interval) - interval / 2;
}
