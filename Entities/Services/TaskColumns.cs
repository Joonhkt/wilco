namespace Entities.Services;

/// <summary>
///     Columns of the Tasks page: widths in px and hiding order, in the order of the headers (<c>sort.Header</c>) of each
///     table. A width is enough for a usual value (date on one line, "Bulk action"); the names (Job, Task, Target) and the
///     Steps wrap within their cell, never cut. See <see cref="ColumnFit.Layout" /> for the fallback.
/// </summary>
public static class TaskColumns
{
    /// <summary>Jobs: Job takes what is left; at medium width Requested by, Tool, Datacenter, Duration, Steps, Start, No., then State get hidden.</summary>
    public static IReadOnlyList<FitColumn> Jobs { get; } =
    [
        new("N°", 116, 7),
        new("Début", 168, 6),
        new("Job", 520, 0),
        new("Outil", 150, 2),
        new("Datacenter", 140, 3),
        new("Demandeur", 150, 1),
        new("Durée", 112, 4),
        new("Étapes", 180, 5),
        new("État", 230, 8)
    ];

    /// <summary>
    ///     Proxmox tasks (Tasks page, object pages): Task takes what is left; User, Node, Duration, Target (the targeted VM stays the longest), Start, No., then State get hidden.
    ///     The datacenter is in the node cell, the "Target" column does not exist on a VM page.
    /// </summary>
    public static IReadOnlyList<FitColumn> Proxmox(bool showTarget) =>
    [
        new("N°", 116, 6),
        new("État", 48, 7),
        new("Début", 124, 5),
        new("Tâche", 400, 0),
        new("Nœud", 150, 2),
        .. showTarget ? [new FitColumn("Cible", 300, 4)] : Array.Empty<FitColumn>(),
        new("Utilisateur", 130, 1),
        new("Durée", 112, 3)
    ];
}
