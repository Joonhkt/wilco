using System.Globalization;
using Entities.Models;
using Entities.Settings;

namespace Entities.Services;

/// <summary>Datacenters page and node page, interface side (pure core, tested): alerts per datacenter, VM counts, refresh.</summary>
public static class NodeRules
{
    /// <summary>
    ///     Items of the Health page that concern this datacenter, by severity: those of its block, read by its identifier like the
    ///     datacenter page (by name, a PBS server with the same name added its own to them).
    /// </summary>
    public static (int Critical, int Warning, int Info) Alerts(IEnumerable<HealthSectionDto> sections, string datacenterId)
    {
        var mine = sections.Where(s => s.Kind == HealthSectionKind.Datacenter && string.Equals(s.Id, datacenterId, StringComparison.Ordinal))
            .SelectMany(s => s.Findings).ToList();
        return (mine.Count(f => f.Severity == HealthSeverity.Critical), mine.Count(f => f.Severity == HealthSeverity.Warning),
            mine.Count(f => f.Severity == HealthSeverity.Info));
    }

    /// <summary>VMs and containers of the node excluding templates (a template never runs; already out of the inventory count): running, total.</summary>
    public static (int Running, int Total) Guests(NodeOverviewDto node) => (node.Summary.RunningGuestCount, node.Summary.GuestCount);

    /// <summary>
    ///     What needs a look on a node, most serious first: offline (critical), reboot required or HA agent in maintenance (warning),
    ///     pending updates (information); null if nothing.
    /// </summary>
    public static HealthSeverity? Attention(NodeOverviewDto node) => node switch
    {
        { Summary.Online: false } => HealthSeverity.Critical,
        { RebootRequired: true } or { LrmState: "maintenance" } => HealthSeverity.Warning,
        { PendingUpdates: > 0 } => HealthSeverity.Info,
        _ => null
    };

    /// <summary>
    ///     Blocks of a node's map read with its page: on the map, on arrival or with the Refresh button; never after a failed reading
    ///     (timer, Retry), nor for someone who does not read the whole datacenter (the API would refuse each block, as many refusals in
    ///     the audit).
    /// </summary>
    public static bool PrefetchesPlan(bool onPlan, bool first, bool manual, bool failed, bool readsWholeDatacenter) =>
        onPlan && (first || manual) && !failed && readsWholeDatacenter;

    /// <summary>
    ///     Periodic reload interval of the Datacenters and node pages (public parameter <see cref="NoeudsSettings.ListRefreshSeconds" />);
    ///     null if disabled (0). Missing or unreadable value: the parameter's default value.
    /// </summary>
    public static TimeSpan? RefreshInterval(IReadOnlyDictionary<string, string>? publicSettings)
    {
        var setting = NoeudsSettings.ListRefreshSeconds;
        var text = publicSettings is not null && publicSettings.TryGetValue(setting.Key, out var value) ? value : setting.Default;
        var seconds = long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : long.Parse(setting.Default, CultureInfo.InvariantCulture);
        return seconds <= 0 ? null : TimeSpan.FromSeconds(Math.Min(seconds, (long)(setting.Max ?? seconds)));
    }
}
