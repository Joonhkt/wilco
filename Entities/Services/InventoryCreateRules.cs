using System.Globalization;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>"Create" of the inventory: no button, window opened right away, or small "on which datacenter?" menu.</summary>
public enum CreateMode
{
    /// <summary>No datacenter to create on: no button.</summary>
    Hidden,

    /// <summary>A single possible datacenter (or a displayed datacenter): the window opens without a question.</summary>
    Direct,

    /// <summary>"All" and several possible datacenters: the menu under the button.</summary>
    Menu
}

/// <summary>State of a datacenter in the menu, written to the right of its name.</summary>
public enum CreateTargetState
{
    /// <summary>Possible, armed until a certain time.</summary>
    ArmedUntil,

    /// <summary>Possible, armed by default (test datacenter).</summary>
    ArmedByDefault,

    /// <summary>Possible, to be armed in the window.</summary>
    NotArmed,

    /// <summary>Possible, arming not read yet (overview being read).</summary>
    Unknown,

    /// <summary>Grayed out: datacenter unreachable.</summary>
    Unreachable,

    /// <summary>Grayed out: no "VM creation" function on this datacenter.</summary>
    NoRight
}

/// <summary>A datacenter of the "Create on which datacenter?" menu.</summary>
public sealed record CreateTarget(string DatacenterId, string Name, string Color, CreateTargetState State, DateTimeOffset? ArmedUntil)
{
    public bool Enabled => State is not (CreateTargetState.Unreachable or CreateTargetState.NoRight);
}

/// <summary>
///     Pure core of "Create" on "All": only the reachable datacenters where the person has "VM
///     creation" can be chosen, the others stay grayed out with their reason; a single possible one opens the window directly, none removes the
///     button.
/// </summary>
public static class InventoryCreateRules
{
    /// <summary>Datacenters of the menu, in the order of the tabs.</summary>
    /// <param name="datacenters">Datacenters of the page (order of the tabs).</param>
    /// <param name="canCreate">True when the person has "VM creation" on this datacenter.</param>
    /// <param name="armingOf">Arming read from the datacenter (null: not read yet).</param>
    public static IReadOnlyList<CreateTarget> Targets(IEnumerable<DatacenterHealth> datacenters, Func<string, bool> canCreate,
        Func<string, ArmingStatusDto?> armingOf)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        ArgumentNullException.ThrowIfNull(canCreate);
        ArgumentNullException.ThrowIfNull(armingOf);
        return [.. datacenters.Select(d => Target(d, canCreate(d.Datacenter.Id), armingOf(d.Datacenter.Id)))];
    }

    /// <summary>What the button does: on a displayed datacenter, the window (if there is the permission); on "All", according to the possible datacenters.</summary>
    /// <param name="isAll">"All" tab displayed.</param>
    /// <param name="canCreateHere">Creation permission on the displayed datacenter (outside "All").</param>
    /// <param name="targets">Datacenters of the menu (on "All").</param>
    public static CreateMode Mode(bool isAll, bool canCreateHere, IReadOnlyList<CreateTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (!isAll)
            return canCreateHere ? CreateMode.Direct : CreateMode.Hidden;
        return targets.Count(t => t.Enabled) switch
        {
            0 => CreateMode.Hidden,
            1 => CreateMode.Direct,
            _ => CreateMode.Menu
        };
    }

    /// <summary>The only possible datacenter (Direct mode on "All"), otherwise null.</summary>
    public static string? Single(IReadOnlyList<CreateTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var enabled = targets.Where(t => t.Enabled).Take(2).ToList();
        return enabled.Count == 1 ? enabled[0].DatacenterId : null;
    }

    /// <summary>State written to the right of the name ("Create" menu and badge of the window): arming, or reason for graying out; empty if not read.</summary>
    public static string StateText(CreateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.State switch
        {
            CreateTargetState.ArmedUntil => Text.T("armé jusqu'à {0}", target.ArmedUntil!.Value.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)),
            CreateTargetState.ArmedByDefault => Text.T("armé d'office"),
            CreateTargetState.NotArmed => Text.T("non armé"),
            CreateTargetState.Unreachable => Text.T("injoignable"),
            CreateTargetState.NoRight => Text.T("sans droit de création"),
            _ => ""
        };
    }

    private static CreateTarget Target(DatacenterHealth health, bool canCreate, ArmingStatusDto? arming)
    {
        var state = !health.Reachable ? CreateTargetState.Unreachable
            : !canCreate ? CreateTargetState.NoRight
            : arming is null ? CreateTargetState.Unknown
            : arming.ArmedByDefault ? CreateTargetState.ArmedByDefault
            : arming is { IsArmed: true, ArmedUntil: not null } ? CreateTargetState.ArmedUntil
            : CreateTargetState.NotArmed;
        return new CreateTarget(health.Datacenter.Id, health.Datacenter.Name, health.Color, state,
            state == CreateTargetState.ArmedUntil ? arming!.ArmedUntil : null);
    }
}
