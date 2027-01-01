using System.Collections.Concurrent;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Localization;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     "Proxmox identities" block of a datacenter page: reading the state, rollback at two levels
///     ("Stop only", "Stop and delete") and setting the creation token. Every action is armed and audited, never a secret.
/// </summary>
public interface IProxmoxIdentityAdmin
{
    /// <summary>State of the block; a read never starts a pass.</summary>
    Task<IdentitiesDto> GetAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Re-runs a background pass on THIS datacenter only (right checked on it by the controller), the request audited (otherwise
    ///     it would write to all datacenters).
    /// </summary>
    Task RunAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Stops the identities of the datacenter (armed), keeping the accounts or deleting them (datacenter name typed again).</summary>
    Task StopAsync(string datacenterId, IdentityStopRequest request, AppUser user, CancellationToken ct);

    /// <summary>Puts the creation token in the vault of the stack's connector (armed): Proxmox validates it before it is kept.</summary>
    Task SetTokenAsync(string datacenterId, IdentityTokenRequest request, AppUser user, CancellationToken ct);

    /// <summary>Portal client accounts on a datacenter, from the last pass (Health; nothing read from Proxmox).</summary>
    PortalAccountsState PortalAccounts(DatacenterRecord datacenter);
}

/// <summary>
///     Client accounts of a datacenter for Health: <see cref="Enabled" /> false if Proxmox identities are not active there (portal
///     actions are refused there); <see cref="Known" /> false before the first pass; <see cref="Ready" />: accounts ready.
/// </summary>
public sealed record PortalAccountsState(bool Enabled, bool Known, IReadOnlyCollection<string> Ready);

internal sealed partial class ProxmoxIdentityService : IDisposable
{
    /// <summary>What the last pass read from a datacenter (in memory: a restart re-reads it at the startup pass).</summary>
    private sealed record PassInfo(bool Active, DateTimeOffset At, ProvisioningReport? Report, string? Error,
        IReadOnlyDictionary<string, ProxmoxWishBuilder.PersonInfo> People, int Rotation, bool Stopped = false)
    {
        /// <summary>Principals of the people read at this pass: an absent person is new (their account has not been wanted yet).</summary>
        public IReadOnlySet<string> Principals { get; } =
            People.Values.Select(p => p.Principal).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private readonly SemaphoreSlim _Gate = new(1, 1);
    private readonly ConcurrentDictionary<string, PassInfo> _Passes = new(StringComparer.Ordinal);

    public void Dispose() => _Gate.Dispose();

    internal void Remember(string datacenterId, bool active, ProvisioningReport? report, string? error, IReadOnlyDictionary<string, ProxmoxWishBuilder.PersonInfo> people)
    {
        // A failed read keeps the accounts of the last successful pass: "people already ready keep working".
        _Passes.TryGetValue(datacenterId, out var before);
        var kept = report is null && before is not null ? before.Report : report;
        // "Stopped" (accounts kept) stays so until the creation token is pasted again (the pass without a token does not clear it).
        _Passes[datacenterId] = new PassInfo(active, time.GetUtcNow(), kept, error, people, (int)Math.Clamp(settings.GetInteger(ZoneSettings.IdentityRotationDays), 1, 3650),
            Stopped: !active && before is { Stopped: true });
    }

    /// <summary>
    ///     Preparation commands, based on the wilco roles (cached catalog: built-in and custom ones, modified permissions
    ///     included); without a catalog, the built-in roles.
    /// </summary>
    private async Task<IReadOnlyList<IdentityPrepLine>> PreparationAsync(CancellationToken ct) =>
        // Role of the client accounts: the privileges of only the actions allowed to the portal.
        IdentityPrep.Build(await PrepGroupsAsync(ct), IdentityPrep.PortalPrivileges(settings.GetText(PortailSettings.AllowedGestures)));

    /// <summary>Preparation groups and roles: the same source serves the commands and the ACLs of fine-grained scopes (a role that is set exists).</summary>
    private async Task<IReadOnlyList<IdentityPrepGroup>> PrepGroupsAsync(CancellationToken ct)
    {
        var catalog = roles is null ? null : await roles.GetAsync(ct);
        var list = catalog is null
            ? FunctionCatalog.BuiltInRoles.Select(r => new IdentityPrepRole(r.Id, r.Name, r.Functions))
            : catalog.Values.OrderBy(r => r.BuiltIn ? 0 : 1).ThenBy(r => Profiles.All.ToList().IndexOf(r.Id)).ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => new IdentityPrepRole(r.Id, r.BuiltIn ? FunctionCatalog.RoleName(r.Id, r.Name) : r.Name, r.Functions));
        return IdentityPrep.Groups(list, names: IdentityPrep.ParseRoleGroups(settings.GetText(ZoneSettings.IdentityRoleGroups)));
    }

    public async Task<IdentitiesDto> GetAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await PveAsync(datacenterId, ct);
        var remote = access.IsRemote(datacenter);
        var enabled = remote || coffre.Lire(CleSecret.DuProvisionnement(datacenter.Id)) is { Length: > 0 };
        _Passes.TryGetValue(datacenter.Id, out var pass);
        var next = LastPass is { } last ? last.AddMinutes(Math.Clamp(settings.GetInteger(ZoneSettings.IdentityResyncMinutes), 5, 1440)) : (DateTimeOffset?)null;
        var dto = new IdentitiesDto
        {
            Remote = remote, DatacenterName = datacenter.Name, RotationDays = (int)Math.Clamp(settings.GetInteger(ZoneSettings.IdentityRotationDays), 1, 3650),
            Preparation = await PreparationAsync(ct)
        };
        // After "Stop only": the kept accounts remain listed (their tokens are valid until they expire), read-only.
        if (pass is { Active: false, Stopped: true, Report.Accounts.Count: > 0 } stopped)
            return dto with
            {
                State = IdentityBlockState.Stopped, Accounts = IdentityBlockRules.Ordered(IdentityBlockRules.Kept(stopped.Report.Accounts.Select(a => ToDto(a, stopped.People)))),
                LastPass = stopped.At, RotationDays = stopped.Rotation
            };
        if (!remote && AdressesJetons.IdentitesEffacees(coffre, datacenter.Id))
            return dto with { State = IdentityBlockState.ReadFailed, Error = Messages.Identities_Error_TokenAgain, LastPass = pass?.At };
        if (!enabled || pass is { Active: false })
            return dto with { State = IdentityBlockState.Disabled };
        if (pass is null)
            return dto with { State = IdentityBlockState.FirstPass };

        var issues = (pass.Report?.Blocked ?? []).Select(i => new IdentityGroupIssueDto { Group = i.Group, Kind = i.Kind.ToString(), Detail = i.Detail }).ToList();
        var accounts = IdentityBlockRules.Ordered((pass.Report?.Accounts ?? []).Select(a => ToDto(a, pass.People)));
        var state = pass.Error is not null ? IdentityBlockState.ReadFailed
            : issues.Count > 0 ? IdentityBlockState.Blocked
            : pass.Report is null ? IdentityBlockState.FirstPass
            : IdentityBlockState.Active;
        return dto with
        {
            State = state, Accounts = accounts, Issues = issues, Error = pass.Error, LastPass = pass.At, NextPass = next,
            Created = pass.Report?.Created ?? 0, RotationDays = pass.Rotation
        };
    }

    public PortalAccountsState PortalAccounts(DatacenterRecord datacenter)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        _Passes.TryGetValue(datacenter.Id, out var pass);
        // Remote connector: only its vault knows; the last pass says it (unknown before it).
        var enabled = access.IsRemote(datacenter) ? pass?.Active ?? true : AdressesJetons.IdentitesActives(coffre, datacenter.Id);
        var ready = (pass?.Report?.Accounts ?? []).Where(a => a.State == "ready" && ProxmoxIdentityRules.IsClientUser(a.UserId)).Select(a => a.UserId).ToList();
        return new PortalAccountsState(enabled, pass?.Report is not null, ready);
    }

    private static IdentityAccountDto ToDto(ProvisionedAccount account, IReadOnlyDictionary<string, ProxmoxWishBuilder.PersonInfo> people)
    {
        var assumed = account.Owner?.StartsWith("assume:", StringComparison.Ordinal) == true;
        var info = account.Owner is not null && people.TryGetValue(account.Owner, out var found) ? found : null;
        return new IdentityAccountDto
        {
            Person = assumed ? account.UserId[..account.UserId.IndexOf('@', StringComparison.Ordinal)] : info?.Login ?? account.UserId,
            UserId = account.UserId, Group = account.Group, Scope = assumed ? null : info?.Scope, Assumed = assumed, State = account.State,
            TokenEnd = account.TokenExpire > 0 ? DateTimeOffset.FromUnixTimeSeconds(account.TokenExpire) : null
        };
    }

    public async Task RunAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await PveAsync(datacenterId, ct);
        await LogAsync(user, datacenter, AuditActions.ProxmoxIdentityRun, "Run", null);
        var author = new AppUser(user.Id, user.Id, [], null, null);
        _ = Task.Run(async () =>
        {
            try
            {
                await SynchronizeAsync(author, CancellationToken.None, datacenter.Id);
            }
            catch (Exception ex)
            {
                _Logger.LogWarning("Identités Proxmox {Datacenter} : passage demandé arrêté ({Error})", datacenter.Name, ex.Message);
            }
        }, CancellationToken.None);
    }

    public async Task SetTokenAsync(string datacenterId, IdentityTokenRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await PveAsync(datacenterId, ct);
        if (access.IsRemote(datacenter))
            throw ApiException.Validation(Messages.Identities_Error_RemoteToken);
        RequireArmed(datacenter, user);
        var secret = (request.Secret ?? "").Trim();
        if (secret.Length is 0 or > 256 || secret.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw ApiException.Validation(Messages.Identities_Error_TokenInvalid);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        try
        {
            // Reading the groups with this token: if it is refused, nothing is kept.
            await access.OpenProvisioning(datacenter, secret, timeout).ListGroupsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await LogAsync(user, datacenter, AuditActions.ProxmoxIdentityToken, "Token", ex.Message);
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_TokenRefused, Short(ex.Message)));
        }

        if (!AdressesJetons.Ranger(coffre, CleSecret.DuProvisionnement(datacenter.Id), secret, ProxmoxConnection.From(datacenter).EnteredUrls))
            throw ApiException.Conflict(Messages.Identities_Error_TokenAgain);
        _Passes.TryRemove(datacenter.Id, out _);
        await LogAsync(user, datacenter, AuditActions.ProxmoxIdentityToken, "Token", null);
        // The token is typed for the accounts: they are made, even where the automatic tasks still wait.
        await datacenters.KeepAccountsAsync(datacenter.Id, ct);
        Trigger(user.Id);
    }

    public async Task StopAsync(string datacenterId, IdentityStopRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var purge = request.Mode == "delete";
        if (!purge && request.Mode != "stop")
            throw ApiException.Validation(Messages.Identities_Error_Mode);
        var datacenter = await PveAsync(datacenterId, ct);
        RequireArmed(datacenter, user);
        if (purge && !ConfirmNameRules.Matches(request.ConfirmName, datacenter.Name))
            throw ApiException.Validation(Messages.Identities_Error_ConfirmName);
        await _Gate.WaitAsync(ct);
        try
        {
            // The turn may have been long to come (a pass in progress): the arming is judged again.
            RequireArmed(datacenter, user);
            var sink = new AuditSink(audit, user, datacenter);
            if (access.IsRemote(datacenter))
                await StopRemoteAsync(datacenter, purge, sink, ct);
            else
                await StopLocalAsync(datacenter, purge, sink, ct);
            _Passes.TryGetValue(datacenter.Id, out var before);
            // Stop only: the accounts read at the last pass stay shown ("Stopped"). Deletion: nothing left to show.
            _Passes[datacenter.Id] = purge || before?.Report is null
                ? new PassInfo(false, time.GetUtcNow(), null, null, new Dictionary<string, ProxmoxWishBuilder.PersonInfo>(), 1)
                : new PassInfo(false, time.GetUtcNow(), before.Report, null, before.People, before.Rotation, Stopped: true);
            await LogAsync(user, datacenter, purge ? AuditActions.ProxmoxIdentityPurge : AuditActions.ProxmoxIdentityStop, purge ? "Purge" : "Stop", null);
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task StopLocalAsync(DatacenterRecord datacenter, bool purge, AuditSink sink, CancellationToken ct)
    {
        var key = CleSecret.DuProvisionnement(datacenter.Id);
        if (coffre.Lire(key) is not { Length: > 0 } secret)
        {
            if (purge)
                throw ApiException.Validation(Messages.Identities_Error_NoToken);
            // Erased with a former address: stopped for good, the writes go out again with the shared token.
            AdressesJetons.OublierIdentites(coffre, datacenter.Id);
            return; // already stopped
        }

        if (purge)
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
            // Without "departure": the scheduled actions keep their author and resume with the datacenter's shared token.
            var report = await new ProxmoxIdentityProvisioner(coffre, sink, time, _Logger).RunAsync(datacenter.Id, access.OpenProvisioning(datacenter, secret, timeout), [],
                1, ct, purge: true);
            if (report is not { Ran: true, Failed: 0 })
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_PurgeFailed, report.Failed));
        }

        coffre.Effacer(key);
    }

    private async Task StopRemoteAsync(DatacenterRecord datacenter, bool purge, AuditSink sink, CancellationToken ct)
    {
        var rotation = (int)Math.Clamp(settings.GetInteger(ZoneSettings.IdentityRotationDays), 1, 3650);
        IReadOnlyList<ProxmoxIdentityWish> wishes = [];
        if (!purge)
        {
            // "Stop only" sends the real wishes: an old connector that ignores the mode would do an ordinary pass, never a removal.
            var (people, assignments, reach) = await LoadAsync(ct);
            wishes = Wishes(people, assignments, reach, await ClientsAsync(ct), datacenter.Id);
        }

        var bilan = await access.ProvisionRemoteAsync(datacenter, wishes, rotation, ct, purge ? ModeProvisionnement.Purge : ModeProvisionnement.Arret);
        foreach (var entry in bilan.Audit)
            await sink.RecordAsync(entry, ct);
        if (purge && !bilan.Actif)
            throw ApiException.Validation(Messages.Identities_Error_NoToken);
        if (bilan.Rapport is { Failed: > 0 } failed)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_PurgeFailed, failed.Failed));
        if (!bilan.Arrete)
            throw ApiException.Validation(Messages.Identities_Error_OldConnector);
    }

    private async Task<DatacenterRecord> PveAsync(string datacenterId, CancellationToken ct) =>
        await datacenters.GetAsync(datacenterId, ct) is { Kind: EndpointKind.Pve } datacenter
            ? datacenter
            : throw ApiException.NotFound(Messages.Identities_Error_NotFound);

    private void RequireArmed(DatacenterRecord datacenter, AppUser user)
    {
        if (arming is not null && !arming.IsArmed(user.ArmingId, datacenter))
            throw ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_Unarmed, datacenter.Name), datacenter.Name);
    }

    private Task LogAsync(AppUser user, DatacenterRecord datacenter, string action, string what, string? failure)
    {
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Verbatim(what) };
        return audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, failure is null ? context : context.Failed(Short(failure)));
    }

    private static string Short(string message) => TextRules.Cut(message, 200);
}
