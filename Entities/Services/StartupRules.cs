using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Startup order of a VM (pure core, tested): reading and writing of "startup" ("order=2,up=30,down=60", or "2" alone as
///     Proxmox accepts it), field checks (shared by the window and the API), order of the node's VMs and summary of the card.
/// </summary>
public static class StartupRules
{
    /// <summary>Startup pause and shutdown timeout: from 0 to 3 600 s.</summary>
    public const int MaxDelay = 3600;

    /// <summary>Proxmox shutdown timeout without "down": forced stop after 180 s.</summary>
    public const int DefaultDown = 180;

    public static GuestStartup Parse(string? startup)
    {
        if (string.IsNullOrWhiteSpace(startup))
            return GuestStartup.None;
        int? order = null, up = null, down = null;
        foreach (var part in startup.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            var (key, value) = eq < 0 ? ("order", part) : (part[..eq].Trim(), part[(eq + 1)..].Trim());
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                continue;
            switch (key)
            {
                case "order": order = n; break;
                case "up": up = n; break;
                case "down": down = n; break;
            }
        }

        return new GuestStartup(order, up, down);
    }

    /// <summary>Value of "startup"; empty when everything is at the Proxmox value (the key is then removed).</summary>
    public static string Format(GuestStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        var parts = new List<string>(3);
        if (startup.Order is { } order)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"order={order}"));
        if (startup.Up is { } up)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"up={up}"));
        if (startup.Down is { } down)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"down={down}"));
        return string.Join(',', parts);
    }

    /// <summary>Typed field: empty (null, Proxmox value), an integer, or unreadable (<paramref name="ok" /> false).</summary>
    public static int? ParseField(string? text, out bool ok)
    {
        ok = true;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            return n;
        ok = false;
        return null;
    }

    /// <summary>What is wrong in the typed order (under the field); null: empty or integer, 0 or more.</summary>
    public static string? OrderError(string? text)
    {
        ParseField(text, out var ok);
        return ok ? null : Messages.Startup_OrderInteger;
    }

    /// <summary>What is wrong in a typed pause or timeout (under the field); null: empty, or from 0 to 3 600 s.</summary>
    public static string? DelayError(string? text)
    {
        var n = ParseField(text, out var ok);
        return ok && n is null or <= MaxDelay ? null : Messages.Startup_DelayRange;
    }

    /// <summary>API check (it always checks again); null: valid.</summary>
    public static string? Validate(GuestStartupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Order is < 0)
            return Messages.Startup_OrderInteger;
        if (request.Up is < 0 or > MaxDelay || request.Down is < 0 or > MaxDelay)
            return Messages.Startup_DelayRange;
        return null;
    }

    /// <summary>The VMs in Proxmox startup order: from the lowest order to the highest, then without order; on a tie, by number.</summary>
    public static IReadOnlyList<StartupSequenceItem> Sequence(IEnumerable<StartupSequenceItem> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.OrderBy(g => g.Order is null).ThenBy(g => g.Order).ThenBy(g => g.VmId)];
    }

    /// <summary>
    ///     Sentence of the "Boot" card: "with the node, no order set", "with the node, order 2, delay 30 s", or "not with
    ///     the node" (the order is only used if the VM starts with its node).
    /// </summary>
    public static string Summary(bool onboot, GuestStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        if (!onboot)
            return Messages.Startup_Summary_Off;
        if (startup.Order is not { } order)
            return startup.Up is { } u and > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.Startup_Summary_NoOrderPause, u) : Messages.Startup_Summary_NoOrder;
        return startup.Up is { } up and > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Startup_Summary_OrderPause, order, up)
            : string.Format(CultureInfo.CurrentCulture, Messages.Startup_Summary_Order, order);
    }

    /// <summary>Operation detail (audit, toast): "order 3, delay 30 s, shutdown 300 s", each missing value at the Proxmox one.</summary>
    public static string Detail(GuestStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        return string.Format(CultureInfo.CurrentCulture, Messages.Startup_Detail,
            startup.Order is { } o ? o.ToString(CultureInfo.CurrentCulture) : "—", startup.Up ?? 0, startup.Down ?? DefaultDown);
    }
}
