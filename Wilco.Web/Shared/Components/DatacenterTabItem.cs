namespace Wilco.Shared.Components;

/// <summary>
///     A datacenter of the <see cref="DatacenterTabs" /> bar: identifier, name, badge color, optional counter.
/// </summary>
/// <param name="Id">Datacenter identifier (value received by <c>OnSelect</c>).</param>
/// <param name="Name">Displayed name.</param>
/// <param name="Color">CSS color of the badge; empty: no badge.</param>
/// <param name="Count">Number shown to the right of the name; null: none.</param>
/// <param name="Warning">Tooltip of an unreachable or slow datacenter; null: reachable.</param>
public sealed record DatacenterTabItem(string Id, string Name, string Color = "", int? Count = null, string? Warning = null);
