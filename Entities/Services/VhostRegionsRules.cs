using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     "vhost max_mem_regions" advice: pure core. Module value read by the "vhost-facts" command of the maintenance script, value
///     advised from the RAM and the number of running VMs and containers (computation: RAM/2 + 4 per VM + 2 per container
///     + 50, plus 30%, rounded to 64, 128, 256, 512, 1024 or 2048). Nothing is applied: only the command is given.
/// </summary>
public static partial class VhostRegionsRules
{
    private static readonly int[] _Steps = [64, 128, 256, 512, 1024];

    /// <summary>Ceiling of the advised value: beyond it, the advice once applied does not show again.</summary>
    private const int MaxRecommended = 2048;

    [GeneratedRegex(@"^max-mem-regions=(\d{1,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex MaxRegions();

    /// <summary>Raw need, before rounding to the tiers: integer arithmetic, RAM in truncated GiB. Without VMs, the base need (65) already exceeds the module's 64.</summary>
    public static int Needed(long ramBytes, int runningVms, int runningCts)
    {
        var ramGb = (int)(Math.Max(0, ramBytes) / (1024L * 1024 * 1024));
        return (ramGb / 2 + runningVms * 4 + runningCts * 2 + 50) * 130 / 100;
    }

    /// <summary>Advised value: the raw need rounded up to the next tier.</summary>
    public static int Recommended(long ramBytes, int runningVms, int runningCts)
    {
        var needed = Needed(ramBytes, runningVms, runningCts);
        foreach (var step in _Steps)
            if (step >= needed)
                return step;
        return MaxRecommended;
    }

    /// <summary>
    ///     The advice is only given to a node that runs VMs (vhost serves their network cards) and whose current value is below the raw
    ///     need: otherwise, every node left at the module's 64 would get the dot, because of the floor of 128 that rounding gives the base need.
    /// </summary>
    public static bool Advise(int current, long ramBytes, int runningVms, int runningCts) => runningVms > 0 && current < Math.Min(Needed(ramBytes, runningVms, runningCts), MaxRecommended);

    /// <summary>Current value (null when the module is not loaded: no advice) and persistent setting present; null if the output has neither line.</summary>
    public static (int? Current, bool Configured)? Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;
        int? current = null;
        var configured = false;
        var known = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (MaxRegions().Match(line) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                current = value;
                known = true;
            }
            else if (line == "vhost-loaded=0")
            {
                // Module not loaded: no value, so no dot (nothing to set on an absent module).
                current = null;
                known = true;
            }
            else if (line is "configured=1" or "configured=0")
            {
                configured = line == "configured=1";
                known = true;
            }
        }

        return known ? (current, configured) : null;
    }
}
