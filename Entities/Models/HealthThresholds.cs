namespace Entities.Models;

/// <summary>
///     RAM thresholds specific to a datacenter (datacenter form): warning and critical for Health; the warning is also the
///     placement threshold (maintenance, evacuation, migration, rebalancing). Null: the threshold from Settings.
/// </summary>
public sealed record HealthThresholdsDto
{
    /// <summary>RAM usage of a node that makes Health warn and that placements do not exceed (%).</summary>
    public int? RamWarningPercent { get; init; }

    /// <summary>RAM usage of a node that is critical for Health (%), at least the warning value.</summary>
    public int? RamCriticalPercent { get; init; }

    public bool IsEmpty => RamWarningPercent is null && RamCriticalPercent is null;
}
