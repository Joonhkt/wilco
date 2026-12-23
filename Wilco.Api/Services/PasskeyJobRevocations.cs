using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Kept proofs of schedules: a requested disarm revokes those of the person on this datacenter; passkey removed,
///     person deactivated or deleted, right removed, all of theirs (API tokens included). Revoked in the database (no more runs) and
///     at the remote connector through the scope path. "Production arming by passkey" setting off: nothing.
/// </summary>
internal sealed class PasskeyJobRevocations(
    IPasskeyJobScopeStore store,
    RegistrePortees portees,
    IArmingService arming,
    ISettingsService settings,
    ILogger<PasskeyJobRevocations> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        portees.PersonneRetiree += PersonGone;
        if (arming is ArmingService service)
            service.Disarmed += Disarmed;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        portees.PersonneRetiree -= PersonGone;
        if (arming is ArmingService service)
            service.Disarmed -= Disarmed;
        return Task.CompletedTask;
    }

    private void PersonGone(string userId) => _ = RevokeAsync(userId, null, CancellationToken.None);

    private void Disarmed(string userId, string datacenterId) => _ = RevokeAsync(userId, datacenterId, CancellationToken.None);

    /// <summary>
    ///     Revokes the kept proofs of <paramref name="userId" /> (on <paramref name="datacenterId" /> only, or everywhere); never fails.
    /// </summary>
    internal async Task RevokeAsync(string userId, string? datacenterId, CancellationToken ct)
    {
        if (!settings.GetBoolean(ZoneSettings.ProductionPasskey))
            return;
        try
        {
            var revoked = await store.RevokeAsync(userId, datacenterId, ct);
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
}
