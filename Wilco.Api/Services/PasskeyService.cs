using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Localization;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Passkeys as seen by the core (My account › Passkeys, arming by passkey).</summary>
public interface IPasskeyService
{
    Task<PasskeysDto> ListAsync(AppUser user, CancellationToken ct);
    Task<PasskeyChallengeDto> RegisterChallengeAsync(AppUser user, PasskeyNameRequest request, CancellationToken ct);
    Task<PasskeyDto> RegisterAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct);
    Task<PasskeyDto> RenameAsync(AppUser user, string id, PasskeyNameRequest request, CancellationToken ct);
    Task RemoveAsync(AppUser user, string id, CancellationToken ct);
    Task RemoveForAsync(AppUser admin, string owner, string id, CancellationToken ct);
    Task<PasskeyChallengeDto> CountersignChallengeAsync(AppUser user, string id, CancellationToken ct);
    Task<PasskeyDto> CountersignAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct);
    Task<PasskeyChallengeDto> ArmChallengeAsync(AppUser user, string datacenterId, PasskeyScopeRequest request, CancellationToken ct);
    Task<ArmingStatusDto> ArmAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct);

    /// <summary>
    ///     Challenge of a persisted scope (scheduled job, recurrence, API token) of nature <paramref name="kind" /> ("plan", "maintenance",
    ///     "jeton"): its reference is drawn here (never chosen by the browser), end <paramref name="until" /> (at most the
    ///     "Passkey scope of a schedule" setting), number = executions of the series.
    /// </summary>
    Task<PasskeyChallengeDto> JobChallengeAsync(AppUser user, string datacenterId, string kind, PasskeyScopeRequest request, DateTimeOffset? until,
        CancellationToken ct) => throw new NotSupportedException();

    /// <summary>
    ///     Challenge of the scope of an API token on a production: action families drawn here from its rights <paramref name="scope" />
    ///     (never from the browser), on the whole datacenter, not counted, until its expiry (<paramref name="days" />, at most the
    ///     "Passkey scope of a schedule" setting). Refusal for a read-only token.
    /// </summary>
    Task<PasskeyChallengeDto> TokenChallengeAsync(AppUser user, string datacenterId, string? scope, int days, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>
    ///     Signature of a persisted scope, verified by the connector (person, datacenter <paramref name="datacenterId" />) and audited;
    ///     nothing is armed or kept: the caller keeps it with its job (<see cref="KeepJobAsync" />) once the job is written.
    /// </summary>
    Task<PreuvePortee> SignJobAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Keeps the signed proof with its job (<paramref name="owner" />: "plan:12", "maintenance:4", "jeton:7").</summary>
    Task KeepJobAsync(string owner, PreuvePortee preuve, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Forgets the kept scope of a job (schedule deleted, token revoked).</summary>
    Task ForgetJobAsync(string owner, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    ///     Launch of job <paramref name="owner" /> by <paramref name="userId" /> (its signatory): the connector checks its kept proof again, counts
    ///     the execution itself and arms this
    ///     launch only (<paramref name="jobId" />) until <paramref name="finJob" />; null if armed, otherwise the refusal code.
    /// </summary>
    Task<string?> RearmJobAsync(string owner, string userId, string jobId, DateTimeOffset finJob, CancellationToken ct) => Task.FromResult<string?>(CodesVeto.NonArme);

    /// <summary>Run of a schedule refused: audited, with the reference and the reason.</summary>
    Task AuditJobRefusedAsync(AppUser user, DatacenterRecord datacenter, string owner, string reason, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
///     Passkeys as seen by the core: My account › Passkeys and arming of production by a signed scope. The core only passes things on:
///     the connector (<see cref="ServicePasskeys" />) draws the challenges, verifies the signatures and keeps the scopes.
/// </summary>
internal sealed class PasskeyService(
    ServicePasskeys passkeys,
    RegistrePortees portees,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IArmingService arming,
    IAuditService audit,
    IHubNotifier notifier,
    ISettingsService settings,
    TimeProvider time,
    IPasskeyJobScopeStore? jobScopes = null,
    Wilco.Api.Tunnel.ServiceEnrolement? enrolements = null) : IPasskeyService
{
    /// <summary>Actions of a VM console (passkey of the day).</summary>
    private static readonly string[] _Console = ["1191"];

    public async Task<PasskeysDto> ListAsync(AppUser user, CancellationToken ct)
    {
        var admin = IsAdmin(user);
        return new PasskeysDto
        {
            Items = [.. (await passkeys.DeAsync(user.Id, ct)).Select(Dto)],
            Available = passkeys.Simule || (settings.GetText(ZoneSettings.PasskeyOrigin) is { Length: > 0 } origin && PasskeyOriginRules.Error(origin) is null),
            Origin = settings.GetText(ZoneSettings.PasskeyOrigin) is { Length: > 0 } configured ? configured : null,
            Simulated = passkeys.Simule,
            CanCountersign = admin,
            ToCountersign = admin ? [.. (await passkeys.EnAttenteAsync(ct)).Where(p => p.Oid != user.Id).Select(Dto)] : []
        };
    }

    public async Task<PasskeyChallengeDto> RegisterChallengeAsync(AppUser user, PasskeyNameRequest request, CancellationToken ct) =>
        Challenge(await passkeys.DefiEnregistrementAsync(user.Id, user.Email, request.Name ?? "", IsAdmin(user), ct));

    public async Task<PasskeyDto> RegisterAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct)
    {
        var passkey = Value(await passkeys.EnregistrerAsync(request.ChallengeId, request.Response, user.Id, ct));
        await audit.LogAsync(user, AuditActions.Create, AuditEntityTypes.Security, passkey.Id,
            new AuditContext { EntityName = passkey.Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Added), passkey.Nom) });
        return Dto(passkey);
    }

    public async Task<PasskeyDto> RenameAsync(AppUser user, string id, PasskeyNameRequest request, CancellationToken ct) =>
        Dto(Value(await passkeys.NommerAsync(user.Id, id, request.Name ?? "", ct)));

    public async Task RemoveAsync(AppUser user, string id, CancellationToken ct)
    {
        if (await passkeys.RetirerAsync(user.Id, id, ct) is { } refus)
            throw Error(refus);
        await DisarmEverywhereAsync(user.Id, ct);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Security, id,
            new AuditContext { EntityName = id, Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Removed), id) });
    }

    /// <summary>Removal by an admin of another person's passkey, audited as a removal.</summary>
    public async Task RemoveForAsync(AppUser admin, string owner, string id, CancellationToken ct)
    {
        if (!IsAdmin(admin))
            throw Error(CodesPasskey.SignatureRefusee);
        if (await passkeys.RetirerParAdminAsync(admin.Id, owner, id, ct) is { } refus)
            throw Error(refus);
        await DisarmEverywhereAsync(owner, ct);
        await audit.LogAsync(admin, AuditActions.Delete, AuditEntityTypes.Security, id,
            new AuditContext { EntityName = owner, Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Removed), id) });
    }

    public async Task<PasskeyChallengeDto> CountersignChallengeAsync(AppUser user, string id, CancellationToken ct) =>
        IsAdmin(user) ? Challenge(await passkeys.DefiContresignatureAsync(user.Id, id, ct)) : throw Error(CodesPasskey.ContresignatureRefusee);

    public async Task<PasskeyDto> CountersignAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct)
    {
        if (!IsAdmin(user))
            throw Error(CodesPasskey.ContresignatureRefusee);
        var passkey = Value(await passkeys.ContresignerAsync(request.ChallengeId, request.Response, user.Id, ct));
        await audit.LogAsync(user, AuditActions.Update, AuditEntityTypes.Security, passkey.Id,
            new AuditContext { EntityName = passkey.Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Countersigned), passkey.Upn ?? passkey.Oid) });
        return Dto(passkey);
    }

    /// <summary>
    ///     Arming challenge: the scope is built here (person, datacenter, 30 min or end of day for the console) and the connector
    ///     verifies and keeps it; the passkey signs SHA-256(d ‖ octets(P)).
    /// </summary>
    public async Task<PasskeyChallengeDto> ArmChallengeAsync(AppUser user, string datacenterId, PasskeyScopeRequest request, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        // Only actions from the number catalog can be signed: the connector only checks their form.
        if (!request.Console && !request.Gestures.All(OperationCodes.IsKnown))
            throw Error(CodesPasskey.PorteeRefusee);
        var (gestes, fin, max) = request.Console
            ? (_Console, FinDuJour(), TimeSpan.FromHours(24))
            : (request.Gestures, time.GetUtcNow() + Duree(), Duree());
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, [.. gestes.Distinct(StringComparer.Ordinal)],
            [.. request.Targets.Distinct(StringComparer.Ordinal)], request.Console ? PorteePasskey.NombreLimite : request.Count, fin, null);
        return Challenge(await passkeys.DefiArmementAsync(portee, max, ct, Distant(record))) with { Until = fin };
    }

    /// <summary>Signature: the scope is saved by the connector, the person armed (banner, jobs), the arming audited.</summary>
    public async Task<ArmingStatusDto> ArmAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        var signee = Value(await passkeys.SignerAsync(request.ChallengeId, request.Response, user.Id, ct));
        if (signee.Portee.Datacenter != record.Id)
        {
            portees.Annuler(user.Id, signee.Portee.Datacenter);
            throw Error(CodesPasskey.PorteeRefusee);
        }

        var status = arming.Arm(user.ArmingId, record);
        await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, record.Id, new AuditContext
        {
            EntityName = record.Name, Datacenter = record,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Signed), string.Join(", ", signee.Portee.Gestes),
                signee.Portee.NombreMax.ToString(CultureInfo.InvariantCulture), signee.Portee.Fin.ToString("O", CultureInfo.InvariantCulture))
        });
        await notifier.ArmingChangedAsync(user.Id, record.Id);
        return status;
    }

    /// <summary>Job natures whose scope can be signed in advance.</summary>
    internal static readonly IReadOnlySet<string> JobKinds = new HashSet<string>(StringComparer.Ordinal) { "plan", "maintenance", "jeton" };

    public async Task<PasskeyChallengeDto> JobChallengeAsync(AppUser user, string datacenterId, string kind, PasskeyScopeRequest request,
        DateTimeOffset? until, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        if (!JobKinds.Contains(kind) || request.Gestures.Count == 0 || !request.Gestures.All(OperationCodes.IsKnown))
            throw Error(CodesPasskey.PorteeRefusee);
        var max = TimeSpan.FromDays(Math.Clamp(settings.GetInteger(ZoneSettings.PasskeyScheduleDays), 1, 365));
        var fin = until ?? time.GetUtcNow() + max;
        // Reference drawn here: a proof only serves the job that keeps it, the connector counter follows it.
        var reference = kind + ":" + Guid.NewGuid().ToString("N");
        // Production served by a connector outside the stack: the scope names it, it checks it again at each launch.
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, [.. request.Gestures.Distinct(StringComparer.Ordinal)],
            [.. request.Targets.Distinct(StringComparer.Ordinal)], request.Count, fin, reference);
        return Challenge(await passkeys.DefiArmementAsync(portee, max, ct, Distant(record))) with { Until = fin };
    }

    public async Task<PasskeyChallengeDto> TokenChallengeAsync(AppUser user, string datacenterId, string? scope, int days, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        var familles = ApiTokenGestures.Families(scope);
        if (familles.Count == 0 || days < 1)
            throw Error(CodesPasskey.PorteeRefusee);
        var max = TimeSpan.FromDays(Math.Clamp(settings.GetInteger(ZoneSettings.PasskeyScheduleDays), 1, 365));
        var fin = time.GetUtcNow() + TimeSpan.FromDays(Math.Min(days, max.TotalDays));
        var reference = PasskeyTokenScopes.Kind + ":" + Guid.NewGuid().ToString("N");
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, familles, [], PorteePasskey.NombreLimite, fin, reference);
        return Challenge(await passkeys.DefiArmementAsync(portee, max, ct, Distant(record))) with { Until = fin };
    }

    /// <summary>Connector outside the stack that serves this datacenter ("Add a production"), null in all-in-one.</summary>
    private string? Distant(DatacenterRecord record) => enrolements?.ConnecteurDe(record.Id);

    /// <summary>Connector that the scope names: the remote one that will check it again, otherwise the all-in-one one.</summary>
    private string ConnecteurDe(DatacenterRecord record) => Distant(record) ?? passkeys.Connecteur;

    public async Task<PreuvePortee> SignJobAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        var preuve = Value(await passkeys.SignerPreuveAsync(request.ChallengeId, request.Response, user.Id, ct));
        if (preuve.Portee.Datacenter != record.Id || jobScopes is null)
            throw Error(CodesPasskey.PorteeRefusee);
        await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, record.Id, new AuditContext
        {
            EntityName = record.Name, Datacenter = record,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Signed), string.Join(", ", preuve.Portee.Gestes),
                preuve.Portee.NombreMax.ToString(CultureInfo.InvariantCulture), preuve.Portee.Fin.ToString("O", CultureInfo.InvariantCulture))
        });
        return preuve;
    }

    public Task KeepJobAsync(string owner, PreuvePortee preuve, CancellationToken ct) =>
        (jobScopes ?? throw Error(CodesPasskey.PorteeRefusee)).SaveAsync(owner, preuve, ct);

    public Task ForgetJobAsync(string owner, CancellationToken ct) => jobScopes?.DeleteAsync(owner, null, ct) ?? Task.CompletedTask;

    public async Task<string?> RearmJobAsync(string owner, string userId, string jobId, DateTimeOffset finJob, CancellationToken ct)
    {
        if (jobScopes is null)
            return CodesVeto.NonArme;
        // Person deactivated or deleted, proof revoked: refused before any order, nothing is counted.
        if (await jobScopes.PersonGoneAsync(userId, ct))
            return CodesPasskey.PersonneInactive;
        if (await jobScopes.GetAsync(owner, ct) is not { Preuve.Portee.Job: { } reference } garde)
            return await jobScopes.RevokedAsync(owner, ct) ? CodesPasskey.PorteeRevoquee : CodesVeto.NonArme;
        // Signed by another person (schedule taken over by someone else): to be signed again.
        if (garde.Preuve.Portee.Oid != userId)
            return CodesPasskey.PorteeRefusee;
        // Connector outside the stack of the signed datacenter: read again here, never taken from the proof alone.
        var distant = garde.Preuve.Portee.Connecteur == passkeys.Connecteur
            ? null
            : Distant(await RecordAsync(garde.Preuve.Portee.Datacenter, ct));
        if (await passkeys.RearmerAsync(garde.Preuve, reference, jobId, finJob, ct, distant) is { } refus)
            return refus;
        // Count only displayed: the number is bounded by the connector (ICompteurPortees).
        await jobScopes.CountRunAsync(owner, ct);
        return null;
    }

    public Task AuditJobRefusedAsync(AppUser user, DatacenterRecord datacenter, string owner, string reason, CancellationToken ct) =>
        audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_RunRefused), owner, reason)
        });

    /// <summary>Proxmox datacenter or PBS server (a production PBS is armed by passkey too).</summary>
    private async Task<DatacenterRecord> RecordAsync(string id, CancellationToken ct) =>
        await datacenters.GetAsync(id, ct) ?? await pbsServers.GetAsync(id, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, id));

    /// <summary>
    ///     Passkey removed: the connector has cancelled its scopes; the person is also disarmed everywhere (banner, jobs),
    ///     so that no scope signed by a lost or stolen key is still used.
    /// </summary>
    private async Task DisarmEverywhereAsync(string owner, CancellationToken ct)
    {
        foreach (var record in (await datacenters.GetAllAsync(ct)).Concat(await pbsServers.GetAllAsync(ct)))
        {
            arming.Disarm(owner, record);
            await notifier.ArmingChangedAsync(owner, record.Id);
        }
    }

    private TimeSpan Duree() => TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(SecuritySettings.ArmingMinutes), 1, 24 * 60));

    private DateTimeOffset FinDuJour()
    {
        var zone = TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        var minuit = local.Date.AddDays(1);
        return new DateTimeOffset(minuit, zone.GetUtcOffset(minuit));
    }

    /// <summary>Known admin: full access (DevOps, IT).</summary>
    /// <summary>Passkey admin (countersign, link a production): role read again at each action, never the one frozen in the passkey.</summary>
    internal static bool IsAdmin(AppUser user) => user.Roles.Contains(UserRoles.DevOps) || user.Roles.Contains(UserRoles.IT);

    private PasskeyChallengeDto Challenge(ResultatPasskey<DefiEmis> resultat)
    {
        var defi = Value(resultat);
        return new PasskeyChallengeDto { ChallengeId = defi.Id, Options = defi.Options, Simulated = passkeys.Simule };
    }

    private static T Value<T>(ResultatPasskey<T> resultat) where T : class => resultat.Valeur ?? throw Error(resultat.Refus);

    private static PasskeyDto Dto(PasskeyConnue passkey) => new()
    {
        Id = passkey.Id, Name = passkey.Nom, Pending = passkey.Etat == EtatPasskey.EnAttente, AddedAt = passkey.Ajoutee,
        LastUsedAt = passkey.Utilisee, Person = passkey.Upn ?? passkey.Oid
    };

    private static ApiException Error(string? code) => code switch
    {
        CodesPasskey.AucunePasskey => ApiException.Forbidden(Messages.Error_Passkey_None),
        CodesPasskey.DefiInvalide => ApiException.Validation(Messages.Error_Passkey_Challenge),
        CodesPasskey.PorteeRefusee => ApiException.Validation(Messages.Error_Passkey_Scope),
        CodesPasskey.DernierePasskey => ApiException.Validation(Messages.Error_Passkey_Last),
        CodesPasskey.TropEnAttente => ApiException.Validation(Messages.Error_Passkey_TooManyPending),
        CodesPasskey.ContresignatureRefusee => ApiException.Forbidden(Messages.Error_Passkey_Countersign),
        CodesPasskey.Indisponible => ApiException.Validation(Messages.Error_Passkey_Unavailable),
        _ => ApiException.Forbidden(Messages.Error_Passkey_Signature)
    };
}
