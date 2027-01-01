using System.Collections.Concurrent;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Approvals given to the API keys of a person: a right removed, a passkey removed, an account disabled or deleted ends them, everywhere, whether
///     productions are armed by passkey or not. They do not come back with the right: the key asks again.
/// </summary>
internal sealed class KeyApprovalRevocations(
    IDbContextFactory<WilcoDbContext> contexts,
    RegistrePortees scopes,
    TimeProvider time,
    ILogger<KeyApprovalRevocations> logger) : IHostedService, IDisposable
{
    private static readonly TimeSpan _FirstWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _LongestWait = TimeSpan.FromMinutes(1);

    private readonly CancellationTokenSource _Stopping = new();
    private readonly ConcurrentDictionary<Task, bool> _Ending = new();
    private readonly Lock _Gate = new();
    private Task? _Stop;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        scopes.PersonneRetiree += PersonGone;
        return Task.CompletedTask;
    }

    /// <summary>Safe to call twice, even at the same time: the second call waits for the first.</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_Gate)
            return _Stop ??= StopOnceAsync(cancellationToken);
    }

    /// <summary>No new try, but the write under way goes to its end, as long as the stop of the program allows.</summary>
    private async Task StopOnceAsync(CancellationToken ct)
    {
        scopes.PersonneRetiree -= PersonGone;
        await _Stopping.CancelAsync();
        try
        {
            await Task.WhenAll(_Ending.Keys).WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Approvals of API keys still being ended when the program stopped: the next start ends them");
        }
    }

    public void Dispose() => _Stopping.Dispose();

    private void PersonGone(string userId)
    {
        var ending = EndAsync(userId, time.GetUtcNow(), _Stopping.Token);
        _Ending[ending] = true;
        _ = ending.ContinueWith(done => _Ending.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>
    ///     Ends the approvals of the keys of <paramref name="userId" /> decided up to <paramref name="asked" />: one given since then stays. Tried until
    ///     the database takes it; <paramref name="stopping" /> lets the try under way finish and starts no other: the next start ends every approval left.
    ///     Never fails.
    /// </summary>
    internal async Task EndAsync(string userId, DateTimeOffset asked, CancellationToken stopping)
    {
        for (var wait = _FirstWait;; wait = wait * 2 < _LongestWait ? wait * 2 : _LongestWait)
            try
            {
                await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
                var ended = await db.TokenArmingRequests
                    .Where(r => r.OwnerId == userId && r.State == TokenArmingState.Granted && r.GrantedUntil > asked && r.DecidedAt <= asked)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.GrantedUntil, asked), CancellationToken.None);
                if (ended > 0)
                    logger.LogWarning("Audit: {Count} approval(s) of API keys ended for {Person}", ended, userId);
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError(ex, "Approvals of the API keys of {Person} not ended in the database, tried again", userId);
                try
                {
                    await Task.Delay(wait, stopping);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
    }
}
