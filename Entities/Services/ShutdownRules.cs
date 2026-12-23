using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Shut down" with its choices: delay left to the OS and forced power-off when it expires. Pure core: the form sent to
///     <c>status/shutdown</c>, the log sentence, the bounds of the delay (those of the "Clean VM shutdown: timeout" setting).
/// </summary>
public static class ShutdownRules
{
    /// <summary>Shortest accepted delay, in seconds.</summary>
    public const int MinSeconds = 10;

    /// <summary>Longest accepted delay, in seconds.</summary>
    public const int MaxSeconds = 3600;

    /// <summary>
    ///     <c>status/shutdown</c> form: <c>timeout</c> always (the choice, otherwise the one in Settings), <c>forceStop=1</c> if requested.
    /// </summary>
    public static Dictionary<string, string?> Form(ShutdownOptions? options, int defaultSeconds)
    {
        var form = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["timeout"] = (options?.TimeoutSeconds ?? defaultSeconds).ToString(CultureInfo.InvariantCulture)
        };
        if (options?.ForceStop == true)
            form["forceStop"] = "1";
        return form;
    }

    /// <summary>Sentence of the audit detail ("délai 60 s, coupée de force à l'échéance"); null when nothing is chosen.</summary>
    public static string? Detail(ShutdownOptions? options)
    {
        if (options is null || options.IsDefault)
            return null;
        var parts = new List<string>();
        if (options.TimeoutSeconds is { } seconds)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Messages.Shutdown_Detail_Timeout, seconds));
        if (options.ForceStop)
            parts.Add(Messages.Shutdown_Detail_Force);
        return string.Join(", ", parts);
    }

    /// <summary>The choice of a request (single VM or in bulk): null when nothing is chosen.</summary>
    public static ShutdownOptions? Of(int? timeoutSeconds, bool forceStop) =>
        timeoutSeconds is null && !forceStop ? null : new ShutdownOptions(timeoutSeconds, forceStop);

    /// <summary>Refusal of a choice: delay out of bounds, or choice on something other than "Shut down"; null if it is valid.</summary>
    public static string? Refusal(PowerAction action, ShutdownOptions? options)
    {
        if (options is null || options.IsDefault)
            return null;
        if (action != PowerAction.Shutdown)
            return Messages.Validation_ShutdownOnly;
        return options.TimeoutSeconds is { } seconds and (< MinSeconds or > MaxSeconds)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_ShutdownTimeout, MinSeconds, MaxSeconds)
            : null;
    }
}
