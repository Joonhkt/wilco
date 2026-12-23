namespace Entities.Models;

/// <summary>
///     A value offered by a dropdown list of the interface (<c>MultiSelect</c> and <c>SingleSelect</c> components), with what
///     accompanies it in the menu.
/// </summary>
/// <param name="Value">Raw value, the one the page filters on or saves.</param>
/// <param name="Label">Label shown (the raw value may be empty or technical).</param>
public sealed record SelectOption<TValue>(TValue Value, string Label)
{
    /// <summary>Items that have this value, given the other filters; null when it is not known (no counter).</summary>
    public int? Count { get; init; }

    /// <summary>Detail shown in small print after the label (type and free space of a storage, RAM of a node…).</summary>
    public string? Hint { get; init; }

    /// <summary>Tooltip of the value in the menu (on hover), optional: what "Pending config" covers, for example.</summary>
    public string? Title { get; init; }

    /// <summary>Bootstrap Icons icon before the label ("bi-hdd-rack"), optional.</summary>
    public string? Icon { get; init; }

    /// <summary>Offered but cannot be chosen (greyed out, skipped by the keyboard).</summary>
    public bool Disabled { get; init; }

    /// <summary>
    ///     Set apart, at the top of the menu and followed by a line (<c>MultiSelect Choice</c> choice list): "Check all" does not check it (the global
    ///     scope of Infra admin, which is not "all datacenters").
    /// </summary>
    public bool Apart { get; init; }

    /// <summary>No item has this value any more (counter at zero): greyed out, but can still be checked and unchecked.</summary>
    public bool IsEmpty => Count == 0;
}
