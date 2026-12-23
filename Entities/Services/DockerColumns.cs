using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Column widths of the Docker page (px), like <see cref="InventoryColumns" />: the Name takes what is left; at medium width,
///     Image then Ports are hidden (<see cref="Folding" />); the table only scrolls sideways below <see cref="TableMinWidth" />.
/// </summary>
public static class DockerColumns
{
    public const int Check = 44;
    public const int Stack = 120;
    public const int Image = 220;
    public const int Ports = 110;
    public const int Cpu = 72;
    public const int Memory = 84;
    // "Logs", "Terminal" and the "…" circle: without this space, they overflowed onto the RAM.
    public const int Actions = 210;

    /// <summary>Space kept for the name: badge, icon, name and "for 6 h".</summary>
    public const int NameMin = 200;

    /// <summary>Fixed-width columns, in table order.</summary>
    public static IReadOnlyList<int> Fixed => [Check, Stack, Image, Ports, Cpu, Memory, Actions];

    /// <summary>Columns hidden at medium width, in order: Image (4th column), then Ports (5th).</summary>
    public static IReadOnlyList<FoldingColumn> Folding => [new(4, Image), new(5, Ports)];

    /// <summary>List width below which each foldable column is hidden (container queries of DockerPage.razor.css).</summary>
    public static IReadOnlyList<(FoldingColumn Column, int HiddenBelow)> Thresholds => ColumnFit.Thresholds(Fixed.Sum(), NameMin, Folding);

    public static int TableMinWidth => ColumnFit.MinWidth(Fixed.Sum(), NameMin, Folding);

    /// <summary>Header style of a column ("width:120px").</summary>
    public static string Width(int pixels) => $"width:{pixels.ToString(CultureInfo.InvariantCulture)}px";
}
