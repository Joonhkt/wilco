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

    /// <summary>
    ///     Removes the passkey of another person. <paramref name="signature" />: answer of an administrator passkey of the caller, required for an active
    ///     administrator passkey while "Production arming by passkey" is on.
    /// </summary>
    Task RemoveForAsync(AppUser admin, string owner, string id, CancellationToken ct, PasskeyResponseRequest? signature = null);

    /// <summary>Challenge to remove the passkey of another administrator: signs this removal only, once.</summary>
    Task<PasskeyChallengeDto> RemoveForChallengeAsync(AppUser admin, string owner, string id, CancellationToken ct);

    Task<PasskeyChallengeDto> CountersignChallengeAsync(AppUser user, string id, CancellationToken ct);
    Task<PasskeyDto> CountersignAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct);
    Task<PasskeyChallengeDto> ArmChallengeAsync(AppUser user, string datacenterId, PasskeyScopeRequest request, CancellationToken ct);
    Task<ArmingStatusDto> ArmAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct);

    /// <summary>Challenge to open the screen or the terminal of a VM: signs these only, for "Signed consoles and files: duration". Null: they open without signing, or are signed already.</summary>
    Task<PasskeyChallengeDto?> ConsoleChallengeAsync(AppUser user, GuestContext guest, IReadOnlyList<ConsoleMode> modes, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>Challenge to download files of a backup: signs these only, for the same time; null as for <see cref="ConsoleChallengeAsync" />.</summary>
    /// <param name="user">Caller.</param>
    /// <param name="guest">VM of the backup.</param>
    /// <param name="volume">Backup.</param>
    /// <param name="paths">Files and folders, as sent to Proxmox (base64).</param>
    /// <param name="ct">Cancellation.</param>
    Task<PasskeyChallengeDto?> FilesChallengeAsync(AppUser user, GuestContext guest, string volume, IReadOnlyList<string> paths, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>
    ///     Answer to <see cref="ConsoleChallengeAsync" /> or <see cref="FilesChallengeAsync" /> (<paramref name="files" />) for this VM. Nothing is armed:
    ///     only what was signed opens.
    /// </summary>
    Task<PasskeyOpeningDto> OpenAsync(AppUser user, GuestContext guest, bool files, PasskeyResponseRequest request, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>Challenge to switch off "Production arming by passkey": an administrator passkey of this person signs this gesture only, once.</summary>
    Task<PasskeyChallengeDto> SwitchOffChallengeAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Challenge to take a datacenter or a PBS server out of production: an active passkey of this person signs this change only, once.
    ///     Refused without a passkey.
    /// </summary>
    Task<PasskeyChallengeDto> ProtectionChallengeAsync(AppUser user, string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Challenge to allow the request of an API key on a production armed by passkey: an active passkey of this person signs this request and what it shows
    ///     (<paramref name="sentence" />), once. Refused without a passkey.
    /// </summary>
    Task<PasskeyChallengeDto> ApprovalChallengeAsync(AppUser user, string datacenterId, long requestId, string sentence, CancellationToken ct);

    /// <summary>Checks the signature of an approval (<see cref="ApprovalChallengeAsync" />); refused if it is missing, already used or signs another request.</summary>
    Task CheckApprovalAsync(AppUser user, string datacenterId, long requestId, string sentence, PasskeyResponseRequest signature, CancellationToken ct);

    /// <summary>
    ///     Challenge of a persisted scope (scheduled job, recurrence, API token) of nature <paramref name="kind" /> ("plan", "maintenance",
    ///     "jeton"): its reference is drawn here (never chosen by the browser). A schedule on a datacenter that the core judges itself has neither an end nor a
    ///     number of executions; behind a connector outside the stack, end <paramref name="until" /> (at most the "Passkey scope of a schedule" setting),
    ///     number = executions of the series. <paramref name="pbsId" />: backup server that the schedule acts on, named by the same signature.
    /// </summary>
    Task<PasskeyChallengeDto> JobChallengeAsync(AppUser user, string datacenterId, string kind, PasskeyScopeRequest request, DateTimeOffset? until,
        CancellationToken ct, string? pbsId = null) => throw new NotSupportedException();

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

    /// <summary>
    ///     Launch of a schedule approved when it was saved, before productions were armed by passkey: the core opens this run itself (<paramref name="jobId" />,
    ///     <paramref name="gestures" /> on <paramref name="targets" />, all of them if empty). Null if open, otherwise the refusal code: a connector outside the
    ///     stack only takes a signature. <paramref name="operations" />: how many it may do without a job of its own.
    /// </summary>
    Task<string?> OpenApprovedAsync(string userId, IReadOnlyList<DatacenterRecord> servers, IReadOnlyList<string> gestures, IReadOnlyList<string> targets, string jobId,
        DateTimeOffset finJob, CancellationToken ct, int operations = 1) => Task.FromResult<string?>(CodesVeto.NonArme);

    /// <summary>True if the signature kept with this job was revoked (passkey removed, person gone, right removed).</summary>
    Task<bool> IsJobRevokedAsync(string owner, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Does the core judge this server itself, without a connector outside the stack?</summary>
    bool IsJudgedHere(DatacenterRecord server) => true;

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
    public async Task<PasskeysDto> ListAsync(AppUser user, CancellationToken ct)
    {
        var admin = IsAdmin(user);
        return new PasskeysDto
        {
            Items = [.. (await passkeys.DeAsync(user.Id, ct)).Select(Dto)],
            Available = passkeys.Simule || (settings.GetText(ZoneSettings.PasskeyOrigin) is { Length: > 0 } origin && PasskeyOriginRules.Error(origin) is null),
            Origin = settings.GetText(ZoneSettings.PasskeyOrigin) is { Length: > 0 } configured ? configured : null,
            Simulated = passkeys.Simule,
            LastRemovable = !settings.GetBoolean(ZoneSettings.ProductionPasskey),
            NeedsAnchor = admin && !await passkeys.AdminActiveAsync(ct),
            CanCountersign = admin,
            ToCountersign = admin ? [.. (await passkeys.EnAttenteAsync(ct)).Where(p => p.Oid != user.Id).Select(Dto)] : []
        };
    }

    public async Task<PasskeyChallengeDto> RegisterChallengeAsync(AppUser user, PasskeyNameRequest request, CancellationToken ct) =>
        Challenge(await passkeys.DefiEnregistrementAsync(user.Id, user.Email, request.Name ?? "", IsAdmin(user), ct));

    public async Task<PasskeyDto> RegisterAsync(AppUser user, PasskeyResponseRequest request, CancellationToken ct)
    {
        var passkey = Value(await passkeys.EnregistrerAsync(request.ChallengeId, request.Response, user.Id, ct, IsAdmin(user)));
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
    public async Task RemoveForAsync(AppUser admin, string owner, string id, CancellationToken ct, PasskeyResponseRequest? signature = null)
    {
        if (!IsAdmin(admin))
            throw Error(CodesPasskey.SignatureRefusee);
        // Otherwise a session alone removes every administrator passkey, then adds its own, active at once.
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey) && await passkeys.EstAdminActiveAsync(owner, id, ct)
            && !await passkeys.SignerRetraitAsync(signature?.ChallengeId, signature?.Response, admin.Id, true, owner, id, ct))
            throw ApiException.Forbidden(Messages.Error_Passkey_RemoveUnsigned);
        if (await passkeys.RetirerParAdminAsync(admin.Id, owner, id, ct) is { } refus)
            throw Error(refus);
        await DisarmEverywhereAsync(owner, ct);
        await audit.LogAsync(admin, AuditActions.Delete, AuditEntityTypes.Security, id,
            new AuditContext { EntityName = owner, Detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Removed), id) });
    }

    public async Task<PasskeyChallengeDto> RemoveForChallengeAsync(AppUser admin, string owner, string id, CancellationToken ct) =>
        Challenge(await passkeys.DefiRetraitAsync(admin.Id, IsAdmin(admin), owner, id, ct));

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
    ///     Arming challenge: the scope is built here (person, datacenter, arming duration) and the connector
    ///     verifies and keeps it; the passkey signs SHA-256(d ‖ octets(P)).
    /// </summary>
    public async Task<PasskeyChallengeDto> ArmChallengeAsync(AppUser user, string datacenterId, PasskeyScopeRequest request, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        // Only actions from the number catalog can be signed: the connector only checks their form.
        var duree = Duree();
        var fin = time.GetUtcNow() + duree;
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, [.. request.Gestures.Distinct(StringComparer.Ordinal)],
            [.. request.Targets.Distinct(StringComparer.Ordinal)], request.Count, fin, null);
        if (!request.Gestures.All(OperationCodes.IsKnown) || portee.SigneOuverture)
            throw Error(CodesPasskey.PorteeRefusee);
        return Challenge(await passkeys.DefiArmementAsync(portee, duree, ct, Distant(record))) with { Until = fin };
    }

    /// <summary>Signature: the scope is saved by the connector, the person armed (banner, jobs), the arming audited.</summary>
    public async Task<ArmingStatusDto> ArmAsync(AppUser user, string datacenterId, PasskeyResponseRequest request, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        var signee = Value(await passkeys.SignerAsync(request.ChallengeId, request.Response, user.Id, ct, p => p.Datacenter == record.Id && !p.SigneOuverture));
        var status = arming.Arm(user.ArmingId, record);
        await AuditSignedAsync(user, record, signee.Portee, signee.Portee.Gestes);
        await notifier.ArmingChangedAsync(user.Id, record.Id);
        return status;
    }

    public Task<PasskeyChallengeDto?> ConsoleChallengeAsync(AppUser user, GuestContext guest, IReadOnlyList<ConsoleMode> modes, CancellationToken ct) =>
        OpeningChallengeAsync(user, guest, "91", modes.Distinct().Select(m => m == ConsoleMode.Terminal ? OuvertureSignee.Terminal : OuvertureSignee.Ecran), ct);

    public Task<PasskeyChallengeDto?> FilesChallengeAsync(AppUser user, GuestContext guest, string volume, IReadOnlyList<string> paths, CancellationToken ct) =>
        OpeningChallengeAsync(user, guest, "30",
            paths.Distinct(StringComparer.Ordinal).Select(p => OuvertureSignee.CibleFichier(volume, p) ?? throw Error(CodesPasskey.PorteeRefusee)), ct);

    private async Task<PasskeyChallengeDto?> OpeningChallengeAsync(AppUser user, GuestContext guest, string function, IEnumerable<string> targets, CancellationToken ct)
    {
        var record = guest.Datacenter;
        var duree = TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(SecuritySettings.ConsolePasskeyMinutes), 1, 480));
        var fin = time.GetUtcNow() + duree;
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, [(guest.Guest.Type == GuestType.Lxc ? "12" : "11") + function],
            [Target(guest), .. targets], PorteePasskey.NombreLimite, fin, null);
        if (!portee.SigneOuverture)
            throw Error(CodesPasskey.PorteeRefusee);
        // The guest takes one of the targets.
        if (portee.Cibles.Count > PorteePasskey.NombreLimite)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Passkey_TooManyFiles, PorteePasskey.NombreLimite - 1));
        return record.Protection != DatacenterProtection.Production || !settings.GetBoolean(ZoneSettings.ProductionPasskey) || !settings.GetBoolean(ZoneSettings.ConsolePasskey)
               || portees.Actives(user.Id, record.Id).Any(a => a.Faites < a.Portee.NombreMax && a.Portee.SigneOuverture
                   && a.Portee.Gestes.SequenceEqual(portee.Gestes) && !portee.Cibles.Except(a.Portee.Cibles, StringComparer.Ordinal).Any())
            ? null
            : Challenge(await passkeys.DefiArmementAsync(portee, duree, ct, Distant(record))) with { Until = fin };
    }

    public async Task<PasskeyOpeningDto> OpenAsync(AppUser user, GuestContext guest, bool files, PasskeyResponseRequest request, CancellationToken ct)
    {
        var record = guest.Datacenter;
        var signee = Value(await passkeys.SignerAsync(request.ChallengeId, request.Response, user.Id, ct, p => p.Datacenter == record.Id && p.SigneOuverture
            && p.Cibles.Contains(Target(guest), StringComparer.Ordinal) && p.Gestes.All(g => g.EndsWith("91", StringComparison.Ordinal)) != files));
        await AuditSignedAsync(user, record, signee.Portee, [$"{signee.Portee.Gestes[0]} ({Target(guest)})"]);
        return new PasskeyOpeningDto(signee.Portee.Fin);
    }

    private static string Target(GuestContext guest) => PasskeyPlan.GuestTarget(guest.Guest.Type, guest.Guest.VmId);

    private Task AuditSignedAsync(AppUser user, DatacenterRecord record, PorteePasskey portee, IEnumerable<string> signed) =>
        audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, record.Id, new AuditContext
        {
            EntityName = record.Name, Datacenter = record,
            Detail = portee.EstSansFin
                ? AuditDetail.Of(nameof(Messages.AuditText_Passkey_SignedSchedule), ObjectList.Block(signed))
                : AuditDetail.Of(nameof(Messages.AuditText_Passkey_Signed), string.Join(", ", signed), portee.NombreMax.ToString(CultureInfo.InvariantCulture),
                    portee.Fin.ToString("O", CultureInfo.InvariantCulture))
        });

    public async Task<PasskeyChallengeDto> ProtectionChallengeAsync(AppUser user, string datacenterId, CancellationToken ct)
    {
        var record = await RecordAsync(datacenterId, ct);
        var defi = await passkeys.DefiProtectionAsync(user.Id, record.Id, ProductionPasskeyGuard.OutOfProduction, ct);
        return defi.Refus == CodesPasskey.AucunePasskey ? throw ApiException.Forbidden(F(Messages.Error_Datacenter_LeaveProductionUnsigned, record.Name)) : Challenge(defi);
    }

    public async Task<PasskeyChallengeDto> ApprovalChallengeAsync(AppUser user, string datacenterId, long requestId, string sentence, CancellationToken ct)
    {
        var defi = await passkeys.DefiMandatAsync(user.Id, Approval(datacenterId, requestId), sentence, ct);
        return defi.Refus == CodesPasskey.AucunePasskey ? throw ApiException.Forbidden(Messages.Error_TokenArming_NoPasskey) : Challenge(defi);
    }

    public async Task CheckApprovalAsync(AppUser user, string datacenterId, long requestId, string sentence, PasskeyResponseRequest signature, CancellationToken ct)
    {
        if (!await passkeys.SignerMandatAsync(signature.ChallengeId, signature.Response, user.Id, Approval(datacenterId, requestId), sentence, ct))
            throw ApiException.Forbidden(Messages.Error_TokenArming_Unsigned);
    }

    /// <summary>What the passkey signs with the sentence: this request only.</summary>
    private static string Approval(string datacenterId, long requestId) => $"approval|{datacenterId}|{requestId.ToString(CultureInfo.InvariantCulture)}";

    public async Task<PasskeyChallengeDto> SwitchOffChallengeAsync(AppUser user, CancellationToken ct)
    {
        var defi = await passkeys.DefiReglageAsync(user.Id, IsAdmin(user), ZoneSettings.ProductionPasskey.Key, ProductionPasskeyGuard.Off, ct);
        // Without an administrator passkey: the message says how to get one, there is no other way out.
        return defi.Refus == CodesPasskey.AucunePasskey ? throw ApiException.Forbidden(Messages.Error_Setting_ProductionPasskeyOffUnsigned) : Challenge(defi);
    }

    /// <summary>Job natures whose scope can be signed in advance.</summary>
    internal static readonly IReadOnlySet<string> JobKinds = new HashSet<string>(StringComparer.Ordinal) { "plan", "maintenance", "jeton" };

    public async Task<PasskeyChallengeDto> JobChallengeAsync(AppUser user, string datacenterId, string kind, PasskeyScopeRequest request,
        DateTimeOffset? until, CancellationToken ct, string? pbsId = null)
    {
        var record = await RecordAsync(datacenterId, ct);
        if (!JobKinds.Contains(kind) || request.Gestures.Count == 0 || !request.Gestures.All(OperationCodes.IsKnown))
            throw Error(CodesPasskey.PorteeRefusee);
        var max = TimeSpan.FromDays(Math.Clamp(settings.GetInteger(ZoneSettings.PasskeyScheduleDays), 1, 365));
        // Reference drawn here: a proof only serves the job that keeps it, the connector counter follows it.
        var reference = kind + ":" + Guid.NewGuid().ToString("N");
        if (pbsId is not null)
        {
            // Both are judged here, or the server is not named: a connector outside the stack knows its own datacenter only.
            if (kind != "plan" || !IsJudgedHere(record) || await pbsServers.GetAsync(pbsId, ct) is not { } pbs || !IsJudgedHere(pbs))
                throw Error(CodesPasskey.PorteeRefusee);
            reference += PbsMark + pbs.Id;
        }

        var isSchedule = kind is "plan" or "maintenance";
        var fin = until ?? (isSchedule && IsJudgedHere(record) ? PorteePasskey.SansFin : time.GetUtcNow() + max);
        // Production served by a connector outside the stack: the scope names it, it checks it again at each launch.
        var portee = new PorteePasskey(ConnecteurDe(record), record.Id, user.Id, [.. request.Gestures.Distinct(StringComparer.Ordinal)],
            [.. request.Targets.Distinct(StringComparer.Ordinal)], request.Count, fin, reference);
        return Challenge(await passkeys.DefiArmementAsync(portee, max, ct, Distant(record))) with { Until = portee.EstSansFin ? null : fin };
    }

    /// <summary>In the signed reference, before the backup server that it names.</summary>
    private const string PbsMark = ":pbs:";

    /// <summary>Backup server that the signature of a schedule names, null if none.</summary>
    internal static string? PbsOf(PorteePasskey portee) =>
        portee.Job?.IndexOf(PbsMark, StringComparison.Ordinal) is { } at and >= 0 ? portee.Job[(at + PbsMark.Length)..] : null;

    public bool IsJudgedHere(DatacenterRecord server) => Distant(server) is null;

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
        await AuditSignedAsync(user, record, preuve.Portee, preuve.Portee.Gestes);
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
        // Connector outside the stack of the signed datacenter: read again here, never taken from the proof alone. Signed for another one: to be signed again.
        var distant = Distant(await RecordAsync(garde.Preuve.Portee.Datacenter, ct));
        if (garde.Preuve.Portee.Connecteur != (distant ?? passkeys.Connecteur))
            return CodesPasskey.PorteeRefusee;
        var pbs = PbsOf(garde.Preuve.Portee) is { } named ? await pbsServers.GetAsync(named, ct) : null;
        if (pbs is not null && !IsJudgedHere(pbs))
            return CodesPasskey.PorteeRefusee;
        if (await passkeys.RearmerAsync(garde.Preuve, reference, jobId, finJob, ct, distant) is { } refus)
            return refus;
        if (pbs is not null)
            portees.EnregistrerPourJob(garde.Preuve.Portee with { Datacenter = pbs.Id }, jobId, finJob);
        // Count only displayed: the number is bounded by the connector (ICompteurPortees). No row left to count: revoked since it was read.
        if (await jobScopes.CountRunAsync(owner, ct))
            return null;
        portees.AnnulerJob(jobId);
        return CodesPasskey.PorteeRevoquee;
    }

    public async Task<string?> OpenApprovedAsync(string userId, IReadOnlyList<DatacenterRecord> servers, IReadOnlyList<string> gestures, IReadOnlyList<string> targets,
        string jobId, DateTimeOffset finJob, CancellationToken ct, int operations = 1)
    {
        if (jobScopes is not null && await jobScopes.PersonGoneAsync(userId, ct))
            return CodesPasskey.PersonneInactive;
        var scopes = servers.Select(s => new PorteePasskey(passkeys.Connecteur, s.Id, userId, gestures, targets, operations, finJob, jobId)).ToList();
        if (!servers.All(IsJudgedHere) || !scopes.TrueForAll(s => s.EstBienFormee()))
            return CodesPasskey.PorteeRefusee;
        foreach (var scope in scopes)
            portees.EnregistrerPourJob(scope, jobId, finJob, nombre: operations);
        return null;
    }

    public Task<bool> IsJobRevokedAsync(string owner, CancellationToken ct) => jobScopes?.RevokedAsync(owner, ct) ?? Task.FromResult(false);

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
