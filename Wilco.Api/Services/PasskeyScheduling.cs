using System.Globalization;
using Entities.Localization;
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
    ///     <paramref name="pbs" />: backup server that the schedule acts on, which the signature must name if it is a production.
    /// </summary>
    public static async Task<PreuvePortee?> SignAsync(IPasskeyService passkeys, ISettingsService settings, DatacenterRecord datacenter, AppUser user,
        PasskeyResponseRequest? proof, string kind, CancellationToken ct, DatacenterRecord? pbs = null, IReadOnlyList<string>? gestures = null)
    {
        var isPbsSigned = pbs is not null && Required(pbs, settings);
        if ((!Required(datacenter, settings) && !isPbsSigned) || proof is not { ChallengeId.Length: > 0 })
            return null;
        var preuve = await passkeys.SignJobAsync(user, datacenter.Id, proof, ct);
        // A scope signed for another nature (API token, maintenance), another server or fewer actions does not apply to this one.
        return preuve.Portee.Job?.StartsWith(kind + ":", StringComparison.Ordinal) == true
               && (!isPbsSigned || PasskeyService.PbsOf(preuve.Portee) == pbs!.Id)
               && gestures?.Except(preuve.Portee.Gestes, StringComparer.Ordinal).Any() != true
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
            throw ApiException.Locked(F(Messages.Error_Passkey_JobRefused, datacenter.Name, PasskeyRefusalTexts.Of(refus)), datacenter.Name);
        }

        arming.HoldForScheduledJob(flow, user.ArmingId, datacenter);
    }

    /// <summary>
    ///     Would <see cref="OpenAsync" /> refuse the next run of this schedule until somebody saves it: signed with a passkey removed since, or approved by code
    ///     where a connector outside the stack asks for a signature.
    /// </summary>
    public static async Task<bool> WillRefuseAsync(IPasskeyService passkeys, ISettingsService settings, string owner, ScheduleArmedBy approvedBy, DatacenterRecord datacenter,
        DatacenterRecord? pbs, CancellationToken ct)
    {
        if (approvedBy == ScheduleArmedBy.Passkey)
            return await passkeys.IsJobRevokedAsync(owner, ct);
        var signedPbs = pbs is not null && Required(pbs, settings) ? pbs : null;
        return (signedPbs is not null || Required(datacenter, settings))
               && (!passkeys.IsJudgedHere(datacenter) || (signedPbs is not null && !passkeys.IsJudgedHere(signedPbs)));
    }

    /// <summary>
    ///     Run at its time of a schedule approved when it was saved, on servers armed by passkey (<paramref name="servers" />, its datacenter first): signed, its
    ///     proof is checked again; approved before, the core opens the run where it judges itself (on <paramref name="targets" />, all of them without any). False: refused and audited, somebody has to save it again.
    /// </summary>
    public static async Task<bool> OpenAsync(IPasskeyService passkeys, IArmingService arming, string owner, ScheduleArmedBy approvedBy, AppUser user,
        IReadOnlyList<DatacenterRecord> servers, IReadOnlyList<string> gestures, string flow, DateTimeOffset until, CancellationToken ct,
        IReadOnlyList<string>? targets = null)
    {
        var refusal = approvedBy == ScheduleArmedBy.Code
            ? await passkeys.OpenApprovedAsync(user.Id, servers, gestures, targets ?? [], flow, until, ct)
            : await passkeys.RearmJobAsync(owner, user.Id, flow, until, ct);
        if (refusal is { Length: > 0 })
        {
            await passkeys.AuditJobRefusedAsync(user, servers[0], owner, refusal, ct);
            return false;
        }

        arming.HoldForScheduledJob(flow, user.ArmingId, servers[0]);
        return true;
    }
}
