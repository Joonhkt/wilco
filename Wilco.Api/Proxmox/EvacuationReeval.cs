using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Verdict for a VM the plan did not place, when its turn comes.</summary>
internal enum ReevalVerdict
{
    /// <summary>A node holds it under the question's ceiling, RAM read again: migrated by wilco.</summary>
    Migrate,

    /// <summary>No node under that ceiling, but one under the safety limit: we ask, "Try anyway" offered.</summary>
    Ask,

    /// <summary>No node under the safety limit: nothing leaves, we ask without "Try anyway".</summary>
    Refused
}

/// <summary>Decision for a VM the plan did not place.</summary>
/// <param name="Verdict">Migrate, ask, or refused by the safety limit.</param>
/// <param name="Target">Migrate: the freest node after its arrival, under the ceiling.</param>
/// <param name="Forced">Ask: the freest node that holds it under the safety limit ("Try anyway"); null: none.</param>
/// <param name="Node">The least loaded node after its arrival (that of <paramref name="Target" /> or <paramref name="Forced" />; refused: the one that would exceed the least); null: no possible node.</param>
/// <param name="Percent">RAM of <paramref name="Node" /> after its arrival, in %.</param>
internal sealed record ReevalDecision(ReevalVerdict Verdict, string? Target = null, string? Forced = null, string? Node = null, double Percent = 0);

/// <summary>
///     Re-evaluation of the evacuation at each migration (above the threshold of X % used RAM, the person
///     chooses: migrate anyway or leave it to HA). Pure core, tested: the plan is only an estimate, the RAM of the
///     nodes is read again just before each migration; <c>arriving</c> counts the migrations started and not finished (their RAM is not
///     yet read on their destination node). Safety limit (at 99 %: the evacuation stops before
///     saturating the node): under X → migrated; between X and the safety limit → we ask; above → refused, even on "Try anyway".
/// </summary>
internal static class EvacuationReeval
{
    /// <summary>Leave the VM under HA to HA maintenance, which moves it (default choice for a VM under HA).</summary>
    public const string LeaveToHa = "leave-ha";

    /// <summary>"Try anyway": to the freest node, beyond the question's ceiling, never beyond the safety limit.</summary>
    public const string MoveAnyway = "move-anyway";

    /// <summary>Shut down during maintenance, started again on return (default choice for a VM outside HA: the request said "shut them down").</summary>
    public const string ShutDown = "shutdown";

    /// <summary>
    ///     Target of a planned migration, read again: the plan's target if it still holds it under the reserve, otherwise the freest node after
    ///     its arrival that holds it; null: none (the plan's target is attempted, its refusal leads to the next node then to the question, as before).
    /// </summary>
    public static string? Retarget(IEnumerable<MigrationCandidate> candidates, string source, string planned, IReadOnlyCollection<string> unavailable,
        IReadOnlyDictionary<string, long> arriving, long need, int reservePercent)
    {
        var fitting = Fitting(candidates, source, unavailable, arriving, need, reservePercent).ToList();
        return fitting.Any(c => c.Node == planned) ? planned : fitting.FirstOrDefault()?.Node;
    }

    /// <summary>
    ///     VM the plan did not place, at its turn, on the RAM read again: the least loaded node after its arrival receives it if it stays under
    ///     <paramref name="ceilingPercent" /> %; between that ceiling and <paramref name="guardPercent" /> % (the safety limit), the question, with
    ///     that node for "Try anyway"; above the safety limit on all nodes, refused: the question without "Try anyway".
    /// </summary>
    public static ReevalDecision Decide(IEnumerable<MigrationCandidate> candidates, string source, IReadOnlyCollection<string> unavailable,
        IReadOnlyDictionary<string, long> arriving, long need, int ceilingPercent, int guardPercent)
    {
        var guard = Math.Clamp(guardPercent, 0, 100);
        // The safety limit always wins: a ceiling set above it is brought down to it.
        var ceiling = Math.Min(Math.Clamp(ceilingPercent, 0, 100), guard);
        // No reserve here: all possible nodes, the least loaded after its arrival first (even beyond its physical RAM).
        if (Fitting(candidates, source, unavailable, arriving, need, int.MinValue).FirstOrDefault() is not { } freest)
            return new ReevalDecision(ReevalVerdict.Refused);
        var after = Used(freest, arriving) + need;
        var percent = after * 100.0 / freest.MemTotal;
        if (after <= MemoryBudget.Usable(freest.MemTotal, 100 - ceiling))
            return new ReevalDecision(ReevalVerdict.Migrate, Target: freest.Node, Node: freest.Node, Percent: percent);
        return after <= MemoryBudget.Usable(freest.MemTotal, GuardReserve(guard))
            ? new ReevalDecision(ReevalVerdict.Ask, Forced: freest.Node, Node: freest.Node, Percent: percent)
            : new ReevalDecision(ReevalVerdict.Refused, Node: freest.Node, Percent: percent);
    }

    /// <summary>Share of a node's RAM that the safety limit keeps free (99 % → 1 %): the reserve of any "anyway" migration of a maintenance.</summary>
    public static int GuardReserve(int guardPercent) => 100 - Math.Clamp(guardPercent, 0, 100);

    /// <summary>Without an answer within the question's delay: HA for a VM it moves, otherwise the choice of the request ("shut them down").</summary>
    public static string Default(bool leftToHa) => leftToHa ? LeaveToHa : ShutDown;

    /// <summary>
    ///     Choices of the question about ONE VM ("so you offer it for each VM then, to be sure not to break everything"), the buttons of the
    ///     VM page, the explanation below: "Try anyway" (purple, only if a node holds it under the safety limit:
    ///     <paramref name="forced" />, with its RAM after the arrival), "Leave it to HA" (only if HA maintenance moves it; its default
    ///     choice), "Shut down" (red, started again on return; the default choice outside HA). A single choice: no question, it applies.
    /// </summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices(bool leftToHa, string? forced, double percent = 0) =>
    [
        .. forced is null
            ? []
            : new[]
            {
                new JobManualChoiceDto(MoveAnyway, Messages.Maintenance_Reeval_MoveAnyway, "bi-arrow-left-right", Tone: ActionTone.Violet,
                    Hint: F(Messages.Maintenance_Reeval_MoveAnyway_Hint, forced, Percent(percent)))
            },
        .. leftToHa
            ? new[]
            {
                new JobManualChoiceDto(LeaveToHa, Messages.Maintenance_Reeval_LeaveToHa, "bi-shield-check", Tone: ActionTone.Grey,
                    Hint: Messages.Maintenance_Reeval_LeaveToHa_Hint)
            }
            : [],
        new JobManualChoiceDto(ShutDown, Messages.Maintenance_Reeval_ShutDown, "bi-power", Danger: true, Tone: ActionTone.Red,
            Hint: leftToHa ? Messages.Maintenance_Reeval_ShutDown_Hint : Messages.Maintenance_Reeval_ShutDown_HintDefault)
    ];

    /// <summary>"96,3": RAM after the arrival, at most one decimal, rounded up (never "99" for a refused 99.04 %).</summary>
    public static string Percent(double percent) => (Math.Ceiling(percent * 10) / 10).ToString("0.#", CultureInfo.CurrentCulture);

    private static IEnumerable<MigrationCandidate> Fitting(IEnumerable<MigrationCandidate> candidates, string source, IReadOnlyCollection<string> unavailable,
        IReadOnlyDictionary<string, long> arriving, long need, int reservePercent) =>
        candidates
            .Where(c => c is { Online: true, Allowed: true, MemUnknown: false } && c.MemTotal > 0 && c.Node != source && !unavailable.Contains(c.Node))
            .Where(c => reservePercent == int.MinValue || Used(c, arriving) + need <= MemoryBudget.Usable(c.MemTotal, reservePercent))
            .OrderBy(c => (double)(Used(c, arriving) + need) / c.MemTotal)
            .ThenBy(c => c.Node, StringComparer.Ordinal);

    private static long Used(MigrationCandidate candidate, IReadOnlyDictionary<string, long> arriving) =>
        candidate.MemUsed + arriving.GetValueOrDefault(candidate.Node);
}
