using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>A startup group: the VMs of one order, started together, and the pause after it before the next group (in seconds).</summary>
/// <param name="Order">Order of the group ("startup" order); null: the VMs without order.</param>
/// <param name="Guests">VMs of the group, by number.</param>
/// <param name="PauseAfter">Pause before the next group: the longest "up" of the group; 0 for the last one.</param>
public sealed record StartupGroup<T>(int? Order, IReadOnlyList<T> Guests, int PauseAfter);

/// <summary>Bulk startup in Proxmox order: node delay first, then the groups one after the other.</summary>
/// <param name="InitialDelay">Delay before the first VM (node "startall-onboot-delay", "all the VMs of the node" action only).</param>
/// <param name="Groups">Groups in startup order.</param>
public sealed record StartupPlan<T>(int InitialDelay, IReadOnlyList<StartupGroup<T>> Groups)
{
    /// <summary>A single group and no delay: nothing to order or wait for, all together as before.</summary>
    public bool Plain => InitialDelay == 0 && Groups.Count <= 1;
}

/// <summary>
///     Bulk startup and shutdown like Proxmox "startall" / "stopall" (pure core, tested): groups by increasing "order" (without order
///     last, by number on a tie), VMs of a group together, "up" pause before the next group, node "startall-onboot-delay" delay
///     first; at shutdown, reversed order and "down" as clean shutdown timeout.
/// </summary>
public static class StartupOrderRules
{
    /// <summary>Proxmox "startall-onboot-delay": from 0 to 300 s.</summary>
    public const int MaxNodeDelay = 300;

    /// <summary>Key of the startup delay in the node configuration (GET nodes/{nœud}/config).</summary>
    public const string NodeDelayKey = "startall-onboot-delay";

    public static StartupPlan<T> Start<T>(IEnumerable<T> guests, Func<T, int> vmId, Func<T, GuestStartup> startup, int nodeDelay = 0)
    {
        var groups = Groups(guests, vmId, startup);
        var list = groups.Select((g, i) => new StartupGroup<T>(g.Key, g.Items, i == groups.Count - 1 ? 0 : g.Items.Max(x => Bound(startup(x).Up, StartupRules.MaxDelay))))
            .ToList();
        return new StartupPlan<T>(Math.Clamp(nodeDelay, 0, MaxNodeDelay), list);
    }

    /// <summary>Shutdown groups: the startup order reversed (without order first, then from largest to smallest), without pause.</summary>
    public static IReadOnlyList<StartupGroup<T>> Shutdown<T>(IEnumerable<T> guests, Func<T, int> vmId, Func<T, GuestStartup> startup) =>
        [.. Enumerable.Reverse(Groups(guests, vmId, startup)).Select(g => new StartupGroup<T>(g.Key, g.Items, 0))];

    /// <summary>Node startup delay read from its configuration; 0 without the key or unreadable, bounded to 300 s.</summary>
    public static int NodeDelay(IReadOnlyDictionary<string, string> nodeConfig)
    {
        ArgumentNullException.ThrowIfNull(nodeConfig);
        return nodeConfig.TryGetValue(NodeDelayKey, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? Math.Min(n, MaxNodeDelay)
            : 0;
    }

    /// <summary>Clean shutdown timeout of a VM: its "down" if given (bounded to 3 600 s), otherwise <paramref name="fallback" /> (wilco setting).</summary>
    public static int ShutdownSeconds(GuestStartup startup, int fallback)
    {
        ArgumentNullException.ThrowIfNull(startup);
        return startup.Down is { } down ? Bound(down, StartupRules.MaxDelay) : fallback;
    }

    private static List<(int? Key, IReadOnlyList<T> Items)> Groups<T>(IEnumerable<T> guests, Func<T, int> vmId, Func<T, GuestStartup> startup)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(vmId);
        ArgumentNullException.ThrowIfNull(startup);
        return
        [
            .. guests.GroupBy(g => startup(g).Order is { } o and >= 0 ? o : (int?)null)
                .OrderBy(g => g.Key is null)
                .ThenBy(g => g.Key)
                .Select(g => (g.Key, (IReadOnlyList<T>)[.. g.OrderBy(vmId)]))
        ];
    }

    private static int Bound(int? value, int max) => Math.Clamp(value ?? 0, 0, max);
}
