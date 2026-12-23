using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>Readings and write of a put-back under HA, each under the token given by <see cref="HaPutBackFlow" /> (always None).</summary>
internal sealed record HaPutBackSteps(
    Func<CancellationToken, Task<bool?>> StillKnown,
    Func<CancellationToken, Task<bool>> IsBack,
    Func<CancellationToken, Task> Add,
    Func<CancellationToken, Task<string?>> CrmState,
    Func<TimeSpan, CancellationToken, Task> Delay);

internal enum HaPutBackState
{
    Repaired,
    StillInError,
    Failed
}

/// <summary>Outcome of a put-back: repaired, put back but still in error (or not read again), or failed (reason).</summary>
internal sealed record HaPutBackOutcome(HaPutBackState State, string? CrmState = null, string? Error = null);

/// <summary>
///     Put-back under HA after a removal (points 2, 4, 5): nothing depends on the request token (a closed tab never
///     leaves the VM out of HA); wait for the manager to forget the service (unreadable reading: retried until the timeout); every
///     exception of the put-back is returned as a failure, never thrown; service read again: repaired only if it is no longer in error.
/// </summary>
internal static class HaPutBackFlow
{
    private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(2);

    public static async Task<HaPutBackOutcome> RunAsync(HaPutBackSteps steps, TimeSpan limit, TimeSpan? pause = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var none = CancellationToken.None;
        var wait = pause ?? _Pause;
        var time = clock ?? TimeProvider.System;
        var start = time.GetTimestamp();
        while (time.GetElapsedTime(start) < limit && await TryAsync(steps.StillKnown) is not false)
            await steps.Delay(wait, none);

        try
        {
            if (!await steps.IsBack(none))
                await steps.Add(none);
        }
        catch (Exception ex)
        {
            // Response lost while the put-back is done: read again before concluding it failed.
            if (await TryAsync(steps.IsBack) is not true)
                return new HaPutBackOutcome(HaPutBackState.Failed, Error: ex.Message);
        }

        start = time.GetTimestamp();
        string? crm;
        while (true)
        {
            crm = await TryAsync(steps.CrmState);
            if (HaRepairRules.Repaired(crm))
                return new HaPutBackOutcome(HaPutBackState.Repaired, crm);
            if (time.GetElapsedTime(start) >= limit)
                return new HaPutBackOutcome(HaPutBackState.StillInError, crm);
            await steps.Delay(wait, none);
        }
    }

    /// <summary>
    ///     Before putting back a VM taken out of HA to migrate: end of the migration task, then no more lock nor
    ///     migration in progress, under a timeout of its own, never under the job token (a job stopped during the migration still waits);
    ///     timeout passed or reading failed: said by <paramref name="report" />, and the put-back still goes (refused if the VM is locked).
    /// </summary>
    public static async Task SettleAsync(Func<CancellationToken, Task> taskEnded, Func<CancellationToken, Task<bool>> unlocked, Func<string, Task> report,
        string timeout, TimeSpan limit, Func<TimeSpan, CancellationToken, Task> delay, TimeSpan? pause = null)
    {
        ArgumentNullException.ThrowIfNull(taskEnded);
        ArgumentNullException.ThrowIfNull(unlocked);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(delay);
        using var deadline = new CancellationTokenSource(limit);
        try
        {
            await taskEnded(deadline.Token);
            while (!await unlocked(deadline.Token))
                await delay(pause ?? _Pause, deadline.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await report(ex is OperationCanceledException && deadline.IsCancellationRequested ? timeout : ex.Message);
        }
    }

    private static async Task<T?> TryAsync<T>(Func<CancellationToken, Task<T>> read)
    {
        try
        {
            return await read(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return default;
        }
    }
}
