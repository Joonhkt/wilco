using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>What a step does on a VM: read its facts again, run a fixed command in the VM, set its balloon.</summary>
public interface IRamReclaimGuest
{
    /// <summary>Facts read again from the source (config, status/current, agent).</summary>
    Task<RamReclaimFacts> ReadAsync(CancellationToken ct);

    /// <summary>Fixed command from the catalogue (<see cref="RamReclaimRules.IsFixedCommand" />) in the VM: its output (code 0), otherwise an exception.</summary>
    Task<string> RunFixedAsync(string command, CancellationToken ct);

    /// <summary>Balloon set right away (inflated to the target, or given back: assigned RAM).</summary>
    Task BalloonAsync(long targetMb, bool restore, CancellationToken ct);

    /// <summary>Balloon noted as inflated in the database BEFORE the order: after an API restart, Health offers to "Give the balloons back".</summary>
    Task MarkInflatedAsync(long memoryMb, CancellationToken ct);

    /// <summary>Balloon given back: the note is erased (never an exception: a leftover note only makes one Health item too many).</summary>
    Task MarkRestoredAsync(CancellationToken ct);
}

/// <summary>Settings of a launch, read once at the start of the job (agent: attempts and pause before saying "agent missing or silent").</summary>
internal sealed record RamReclaimRunOptions(int CacheLevel, RamReclaimMargins Margins, TimeSpan Wait, TimeSpan Poll, int DonePercent, int AgentTries = 1,
    TimeSpan AgentPause = default);

/// <summary>
///     One VM of "Free host RAM": read again, cache dropped (Linux), balloon inflated down to the used amount plus the margin, wait, then balloon
///     ALWAYS given back once an inflation has been requested, even on failure, stop or cancellation (invariant). An agent or a balloon that
///     fails before the inflation: nothing is touched.
/// </summary>
internal static class RamReclaimRun
{
    public static async Task<RamReclaimVmProgressDto> RunAsync(IRamReclaimGuest guest, RamReclaimVmDto plan, RamReclaimRunOptions options,
        Func<RamReclaimVmProgressDto, Task> report, CancellationToken interrupted)
    {
        var progress = new RamReclaimVmProgressDto(plan.VmId, plan.Name, plan.Node, plan.Windows, plan.Method, RamReclaimPhase.Waiting, plan.RecoverableBytes, 0,
            RamReclaimOutcome.Pending, null);
        RamReclaimFacts facts;
        try
        {
            facts = await guest.ReadAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TimeoutException)
        {
            // VM deleted or node unreachable since the analysis: ends as failed (never "Standby" forever), nothing is touched.
            return await FinishedAsync(progress with { Outcome = RamReclaimOutcome.Failed, Reason = ex.Message }, report);
        }

        // Agent silent right after the analysis (slow Windows, hiccup): queried again before giving up.
        for (var attempt = 1; RamReclaimRules.Skip(facts) == RamReclaimSkip.NoAgent && attempt < options.AgentTries; attempt++)
        {
            try
            {
                await Task.Delay(options.AgentPause, interrupted);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                facts = await guest.ReadAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TimeoutException)
            {
                return await FinishedAsync(progress with { Outcome = RamReclaimOutcome.Failed, Reason = ex.Message }, report);
            }
        }

        // Stopped before acting (VM left in a node's queue): nothing is touched.
        if (interrupted.IsCancellationRequested)
            return await FinishedAsync(progress with { Outcome = RamReclaimOutcome.Failed, Reason = Messages.RamReclaim_Interrupted }, report);

        if (RamReclaimRules.Skip(facts) is { } skip)
        {
            // No longer to be processed (stopped, locked, silent agent): nothing is touched.
            progress = progress with { Phase = RamReclaimPhase.Finished, Outcome = RamReclaimOutcome.Failed, Reason = SkipText(skip) };
            await report(progress);
            return progress;
        }

        var before = RamReclaimRules.ProxmoxUsedBytes(facts);
        var used = RamReclaimRules.GuestUsedBytes(facts);
        if (plan.Method == RamReclaimMethod.CacheThenBalloon)
        {
            progress = progress with { Phase = RamReclaimPhase.Cache };
            await report(progress);
            string output;
            try
            {
                output = await guest.RunFixedAsync(RamReclaimRules.DropCommand(options.CacheLevel), CancellationToken.None);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TimeoutException or OperationCanceledException)
            {
                // Agent failing before the balloon: the VM is not touched any further.
                progress = progress with { Phase = RamReclaimPhase.Finished, Outcome = RamReclaimOutcome.Failed, Reason = ex.Message };
                await report(progress);
                return progress;
            }

            used = RamReclaimRules.MeminfoUsedBytes(output) ?? used;
        }

        var target = RamReclaimRules.TargetMb(used, facts.MemoryMb, plan.Windows, options.Margins);
        var planned = RamReclaimRules.RecoverableBytes(before, target);
        if (planned <= 0)
        {
            progress = progress with { Phase = RamReclaimPhase.Finished, PlannedBytes = 0, Outcome = RamReclaimOutcome.Done, Reason = Messages.RamReclaim_NothingLeft };
            await report(progress);
            return progress;
        }

        progress = progress with { PlannedBytes = planned };
        if (interrupted.IsCancellationRequested)
            return await FinishedAsync(progress with { Outcome = RamReclaimOutcome.Failed, Reason = Messages.RamReclaim_Interrupted }, report);
        var inflated = false;
        var restored = false;
        string? failure = null;
        var after = before;
        try
        {
            progress = progress with { Phase = RamReclaimPhase.Inflate };
            await report(progress);
            // Noted in the database before the order: if the note is impossible, nothing is sent.
            await guest.MarkInflatedAsync(facts.MemoryMb, CancellationToken.None);
            // Marked BEFORE the call: an order that went out then errored (timeout, cut) may have inflated the balloon.
            inflated = true;
            await guest.BalloonAsync(target, false, CancellationToken.None);
            var started = DateTimeOffset.UtcNow;
            var reached = false;
            while (true)
            {
                var now = await guest.ReadAsync(CancellationToken.None);
                after = Math.Min(after, RamReclaimRules.ProxmoxUsedBytes(now));
                reached = RamReclaimRules.Reached(now.ActualBytes, target);
                if (reached || DateTimeOffset.UtcNow - started >= options.Wait || interrupted.IsCancellationRequested)
                    break;
                try
                {
                    await Task.Delay(options.Poll, interrupted);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            if (!reached && before - after <= 0)
                failure = F(Messages.RamReclaim_NoMove, (int)options.Wait.TotalSeconds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex.Message;
        }
        finally
        {
            if (inflated)
            {
                progress = progress with { Phase = RamReclaimPhase.Restore };
                try
                {
                    await report(progress);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Progress that cannot be written: the balloon is given back all the same.
                }

                // Give-back retried (same attempts and pause as the agent): a transient error does not leave the balloon inflated.
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await guest.BalloonAsync(facts.MemoryMb, true, CancellationToken.None);
                        restored = true;
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        if (attempt >= Math.Max(2, options.AgentTries))
                        {
                            failure = F(Messages.RamReclaim_RestoreFailed, ex.Message);
                            break;
                        }
                    }

                    await Task.Delay(options.AgentPause, CancellationToken.None);
                }
            }
        }

        // Give-back done: the note is erased; a refused give-back (arming lost) keeps it for Health.
        if (restored)
            await guest.MarkRestoredAsync(CancellationToken.None);

        var recovered = Math.Max(0, before - after);
        var outcome = failure is not null ? RamReclaimOutcome.Failed : RamReclaimRules.Outcome(planned, recovered, options.DonePercent);
        progress = progress with { Phase = RamReclaimPhase.Finished, RecoveredBytes = recovered, Outcome = outcome, Reason = failure };
        await report(progress);
        return progress;
    }

    public static string SkipText(RamReclaimSkip skip) => skip switch
    {
        RamReclaimSkip.BalloonDisabled => Messages.RamReclaim_Skip_BalloonDisabled,
        RamReclaimSkip.NoAgent => Messages.RamReclaim_Skip_NoAgent,
        RamReclaimSkip.NoBalloonDriver => Messages.RamReclaim_Skip_NoBalloonDriver,
        RamReclaimSkip.Stopped => Messages.RamReclaim_Skip_Stopped,
        _ => Messages.RamReclaim_Skip_TemplateOrLocked
    };

    /// <summary>
    ///     Refusal of a launch where nothing remains to free on the new read (otherwise "Nothing to change." with no reason):
    ///     each chosen VM with its reason, the same the next analysis shows ("vm-windows: balloon driver missing or silent").
    /// </summary>
    public static string NothingToApplyText(IEnumerable<RamReclaimVmDto> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        var reasons = chosen.Select(v => $"{v.Name} : {(v.Skip is { } skip ? SkipText(skip) : Messages.RamReclaim_NothingLeft)}").ToList();
        return reasons.Count == 0 ? Messages.Validation_NothingToChange : F(Messages.RamReclaim_NothingToApply, string.Join(Words.Semicolon, reasons));
    }

    /// <summary>Volume in GB, one decimal, in the current culture.</summary>
    public static string Gb(long bytes) => F(Messages.RamReclaim_Gb, bytes / (double)ByteUnits.Gib);

    private static async Task<RamReclaimVmProgressDto> FinishedAsync(RamReclaimVmProgressDto progress, Func<RamReclaimVmProgressDto, Task> report)
    {
        progress = progress with { Phase = RamReclaimPhase.Finished };
        await report(progress);
        return progress;
    }
}
