using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Kept proofs of schedules: passkey removed, person deactivated or deleted, right removed, all of theirs are revoked (API tokens included), in the
///     database (no more runs) and at the remote connector through the scope path. A disarm leaves them: a schedule has an approval of its own.
///     Also while the setting "Production arming by passkey" is off: once it is on again, a proof withdrawn in between would be good again.
/// </summary>
internal sealed class PasskeyJobRevocations(
    IPasskeyJobScopeStore store,
    RegistrePortees portees,
    ILogger<PasskeyJobRevocations> logger) : IHostedService
{
    /// <summary>Waits before writing again a revocation that failed (database away for a moment).</summary>
    private static readonly TimeSpan[] _Retries = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        portees.PersonneRetiree += PersonGone;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        portees.PersonneRetiree -= PersonGone;
        return Task.CompletedTask;
    }

    private void PersonGone(string userId) => _ = RevokeAsync(userId, null, CancellationToken.None);

    /// <summary>
    ///     Revokes the kept proofs of <paramref name="userId" /> (on <paramref name="datacenterId" /> only, or everywhere); never fails.
    ///     Written first, tried again if it fails; then the runs started meanwhile are cancelled: they read the proof before it was revoked.
    /// </summary>
    internal async Task RevokeAsync(string userId, string? datacenterId, CancellationToken ct)
    {
        try
        {
            var revoked = await WriteAsync(userId, datacenterId, ct);
            portees.AnnulerLancements(userId, datacenterId);
            if (revoked.Count == 0)
                return;
            portees.RevoquerAuDistant(revoked.Select(p => p.Portee));
            logger.LogWarning("Audit : {Nombre} portée(s) passkey de programmation révoquée(s) pour {Personne} ({Datacenter})", revoked.Count, userId,
                datacenterId ?? "tous");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Portées passkey de programmation de {Personne} non révoquées en base", userId);
        }
    }

    private async Task<IReadOnlyList<PreuvePortee>> WriteAsync(string userId, string? datacenterId, CancellationToken ct)
    {
        foreach (var wait in _Retries)
            try
            {
                return await store.RevokeAsync(userId, datacenterId, ct);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                logger.LogWarning(ex, "Portées passkey de programmation de {Personne} non révoquées : nouvel essai", userId);
                await Task.Delay(wait, ct);
            }

        return await store.RevokeAsync(userId, datacenterId, ct);
    }
}
