using Entities.Models;

namespace Entities.Services;

/// <summary>Tiles of the key figures of Tasks › Operations: which states each one counts.</summary>
public static class JobTileRules
{
    /// <summary>
    ///     States of the "Errors" tile: in error or interrupted. "With warnings" operations are not part of it (they succeeded):
    ///     they remain filterable through the list of states.
    /// </summary>
    public static IReadOnlyList<JobState> ErrorStates { get; } = [JobState.Error, JobState.Interrupted];

    /// <summary>States of the "Warnings" tile: the operations finished with warnings, apart from errors.</summary>
    public static IReadOnlyList<JobState> WarningStates { get; } = [JobState.Warning];
}
