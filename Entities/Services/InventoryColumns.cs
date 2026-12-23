using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Column widths of the VM inventory (px). The table uses a fixed layout: the Name takes what is left. Without a minimum
///     table width, a narrow screen (sidebar open) left it nothing and the names disappeared ("By host"
///     view): at medium width, Tags, HA then Services are hidden (<see cref="Folding" />); the table only scrolls sideways
///     below <see cref="TableMinWidth" />.
/// </summary>
public static class InventoryColumns
{
    public const int Check = 44;
    public const int Ip = 160;

    /// <summary>CPU and RAM: the configured value and a fill according to usage (<see cref="ResourceMeterRules" />).</summary>
    public const int Cpu = 78;
    public const int Memory = 78;
    public const int Disk = 84;
    public const int Ha = 52;
    public const int Services = 84;
    public const int Os = 176;
    public const int Actions = 128;

    /// <summary>Room kept for the name: indent, badge, icon, a name of about twenty characters, Proxmox link.</summary>
    public const int NameMin = 270;

    /// <summary>Tags: the width that <see cref="InventoryTagFit" /> counts, plus the cell margins.</summary>
    public static int Tags => (int)InventoryTagFit.ColumnWidth + 20;

    /// <summary>Fixed-width columns, in table order.</summary>
    public static IReadOnlyList<int> Fixed => [Check, Ip, Cpu, Memory, Disk, Tags, Ha, Services, Os, Actions];

    /// <summary>
    ///     Columns hidden at medium width, in order: OS, Tags, HA, Services, then Disk (at 900 px, the whole screen, the row
    ///     buttons are no longer cut off on the right) (positions in the table, the checkbox
    ///     being the first); the name thus keeps <see cref="NameMin" /> without sideways scrolling (1200 px window, sidebar open).
    /// </summary>
    public static IReadOnlyList<FoldingColumn> Folding => [new(10, Os), new(7, Tags), new(8, Ha), new(9, Services), new(6, Disk)];

    /// <summary>List width under which each foldable column is hidden (container queries of VmInventory.razor.css).</summary>
    public static IReadOnlyList<(FoldingColumn Column, int HiddenBelow)> Thresholds => ColumnFit.Thresholds(Fixed.Sum(), NameMin, Folding);

    /// <summary>Minimum width of the table, foldable columns hidden: it only scrolls sideways below it (phone, tablet).</summary>
    public static int TableMinWidth => ColumnFit.MinWidth(Fixed.Sum(), NameMin, Folding);

    /// <summary>Header style of a column ("width:140px").</summary>
    public static string Width(int pixels) => $"width:{pixels.ToString(CultureInfo.InvariantCulture)}px";
}
