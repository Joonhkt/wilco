using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Zone.Passkeys;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Schedules under "Production arming by passkey": a schedule (action sequence, maintenance) is signed with the
///     passkey when it is set up; the proof is kept with it and the connector checks it again at each run (<see cref="RearmAsync" />), and
///     counts the executions itself. Without a proof, the schedule is clearly refused.
/// </summary>
internal static class PasskeyScheduling
{
    /// <summary>True if this datacenter (or PBS server) is a production armed by passkey.</summary>
    public static bool Required(DatacenterRecord datacenter, ISettingsService settings) =>
        datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>
    ///     Validation refusal if this datacenter is a production armed by passkey and the schedule is not signed; true if the
    ///     signature stands in for arming (production under passkey, signed), false outside passkey mode (the usual arming applies).
    /// </summary>
    public static bool EnsureAllowed(DatacenterRecord datacenter, ISettingsService settings, bool signed = false)
    {
        if (!Required(datacenter, settings))
            return false;
        return signed ? true : throw ApiException.Validation(Messages.Error_Passkey_NoSchedule);
    }

    /// <summary>Key of a schedule in the kept scopes ("plan:12", "maintenance:4").</summary>
    public static string Owner(string kind, long id) => kind + ":" + id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    ///     Signature of the schedule (nature <paramref name="kind" />) in production under passkey: verified and audited, returned to be
    ///     kept once the row is written; null outside passkey mode or without a signature (<see cref="EnsureAllowed" /> then refuses).
    /// </summary>
    public static async Task<PreuvePortee?> SignAsync(IPasskeyService passkeys, ISettingsService settings, DatacenterRecord datacenter, AppUser user,
        PasskeyResponseRequest? proof, string kind, CancellationToken ct)
    {
        if (!Required(datacenter, settings) || proof is not { ChallengeId.Length: > 0 })
            return null;
        var preuve = await passkeys.SignJobAsync(user, datacenter.Id, proof, ct);
        // A scope signed for another nature (API token, maintenance) does not apply to this one.
        return preuve.Portee.Job?.StartsWith(kind + ":", StringComparison.Ordinal) == true
            ? preuve
            : throw ApiException.Validation(Messages.Error_Passkey_NoSchedule);
    }

    /// <summary>
    ///     Run of a signed schedule: the connector checks again the proof kept under <paramref name="owner" />, counts the execution and
    ///     arms this run only (<paramref name="flow" />, its child jobs within the signed actions) until <paramref name="until" />; refusal
    ///     (403 locked, clear reason) otherwise: nothing is written.
    /// </summary>
    public static async Task RearmAsync(IPasskeyService passkeys, IArmingService arming, string owner, AppUser user, DatacenterRecord datacenter,
        string flow, DateTimeOffset until, CancellationToken ct)
    {
        if (await passkeys.RearmJobAsync(owner, user.Id, flow, until, ct) is { } refus)
        {
            await passkeys.AuditJobRefusedAsync(user, datacenter, owner, refus, ct);
            throw ApiException.Locked(F(Messages.Error_Passkey_JobRefused, datacenter.Name, refus), datacenter.Name);
        }

        arming.HoldForScheduledJob(flow, user.ArmingId, datacenter);
    }
}
