using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Return of a VM that the RAM reserve refuses on its node (pure core, tested): the same question as "Migrate anyway", never a
///     silent failure: "Bring back anyway" (reserve ignored, physical RAM respected) or "Leave it where it is".
/// </summary>
public static class MaintenanceReturnRules
{
    /// <summary>Bring the VM back anyway.</summary>
    public const string BringBack = "bring-back";

    /// <summary>Leave it where it is (noted as returned, never touched).</summary>
    public const string Leave = "leave";

    /// <summary>Reason without final punctuation, to slip it into a sentence that adds its own full stop ("… (free: 376 MB). Bringing it back…").</summary>
    public static string Clause(string? reason) => (reason ?? "").Trim().TrimEnd('.', '!', '?', ' ');

    /// <summary>VMs that will really come back: those left where they are ("Leave it where it is") are not counted anywhere.</summary>
    public static IReadOnlyList<ToolItemDto> Coming(IEnumerable<ToolItemDto> items, IReadOnlyCollection<int> staying)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(staying);
        return [.. items.Where(i => !staying.Contains(i.VmId))];
    }

    /// <summary>The two choices, the first with the RAM of the node on arrival in %.</summary>
    public static IReadOnlyList<JobManualChoiceDto> AnywayChoices(int percent) =>
    [
        new JobManualChoiceDto(BringBack, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_ReturnAnyway_Move, percent), "bi-arrow-left-circle"),
        new JobManualChoiceDto(Leave, Messages.Maintenance_ReturnAnyway_Leave, "bi-skip-end-fill")
    ];

    /// <summary>
    ///     Title of the "return of a VM refused by the reserve" step according to what it does: a question only while
    ///     it is waiting for the answer; otherwise what it does, or what was decided (<paramref name="asking" /> true: the question;
    ///     <paramref name="answer" /> = <see cref="Leave" />: "Leave… where it is"; otherwise "Bring back…").
    /// </summary>
    public static string StepLabel(string name, int vmId, bool asking, string? answer = null) =>
        string.Format(CultureInfo.CurrentCulture,
            asking ? Messages.Maintenance_Step_ReturnAnyway : answer == Leave ? Messages.Maintenance_Step_ReturnLeft : Messages.Maintenance_Step_ReturnLast, name, vmId);
}
