namespace Entities.Services;

/// <summary>
///     Columns of the other large tables that tighten (like <see cref="TaskColumns" />): widths in px, hiding order
///     (1 = hidden first), name column at rank 0, button column locked. In the order of the displayed headers.
/// </summary>
public static class TableColumns
{
    /// <summary>
    ///     Hosts of a datacenter: the name takes what is left; Script, Version, Uptime, VM, CPU, RAM, Reboot, Update then State get hidden;
    ///     the maintenance buttons stay.
    /// </summary>
    public static IReadOnlyList<FitColumn> Nodes { get; } =
    [
        new("Nœud", 210, 0),
        new("État", 110, 9),
        new("CPU", 120, 5),
        new("RAM", 150, 6),
        new("Uptime", 100, 3),
        new("VM", 76, 4),
        new("Version", 90, 2),
        new("Redém.", 96, 7),
        new("Script", 124, 1),
        new("MAJ", 120, 8),
        new("", 176, 0, Locked: true)
    ];

    /// <summary>VMs and containers of a node: the name takes what is left; Tags, Type, HA, Uptime, VMID, RAM, CPU then State get hidden; the power buttons stay.</summary>
    public static IReadOnlyList<FitColumn> Guests { get; } =
    [
        new("État", 130, 8),
        new("Nom", 240, 0),
        new("VMID", 76, 5),
        new("Type", 64, 2),
        new("CPU", 160, 7),
        new("RAM", 180, 6),
        new("Uptime", 100, 4),
        new("HA", 96, 3),
        new("Tags", 150, 1),
        new("", 160, 0, Locked: true)
    ];

    /// <summary>
    ///     Reports › Availability: the name takes what is left; Type, Datacenter, 90 d, Duration, 12 months then Outages get hidden;
    ///     30 d stays.
    /// </summary>
    public static IReadOnlyList<FitColumn> Availability { get; } =
    [
        new("Nom", 220, 0),
        new("Type", 90, 1),
        new("Datacenter", 160, 2),
        new("30 j", 100, 7),
        new("90 j", 100, 3),
        new("12 mois", 100, 5),
        new("Coupures", 120, 6),
        new("Durée", 100, 4)
    ];

    /// <summary>
    ///     Reports › Services › Reading: the name takes what is left; Last reading, Agent, Reading then To do get hidden;
    ///     the Read again button stays.
    /// </summary>
    public static IReadOnlyList<FitColumn> Reading { get; } =
    [
        new("VM", 220, 0),
        new("Agent", 110, 2),
        new("Lecture", 240, 3),
        new("Dernière lecture", 130, 1),
        new("À faire", 280, 4),
        new("", 110, 0, Locked: true)
    ];
}
