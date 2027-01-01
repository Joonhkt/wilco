using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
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

/// <summary>"PBS identities" block of a PBS server page: same actions as the block of a datacenter.</summary>
public interface IPbsIdentityAdmin
{
    Task<IdentitiesDto> GetAsync(string serverId, AppUser user, CancellationToken ct);

    Task RunAsync(string serverId, AppUser user, CancellationToken ct);

    Task SetTokenAsync(string serverId, IdentityTokenRequest request, AppUser user, CancellationToken ct);

    Task StopAsync(string serverId, IdentityStopRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Opening the accounts of a PBS server with its creation token (the stack's connector).</summary>
internal interface IPbsProvisioningAccessFactory
{
    IPbsIdentityAccess OpenPbsProvisioning(DatacenterRecord server, string tokenSecret, TimeSpan timeout);
}

/// <summary>Datacenter ↔ datastore links ("pbs" storages of the datacenters matched with the declared servers), all datacenters together.</summary>
internal interface IPbsIdentityLinks
{
    /// <summary>Throws if the storages cannot be read: never remove rights on a partial read.</summary>
    Task<IReadOnlyList<PbsLink>> LinksAsync(CancellationToken ct);
}

internal sealed class PbsIdentityLinks(IPbsWriterService writers, IPbsServerRepository servers) : IPbsIdentityLinks
{
    public async Task<IReadOnlyList<PbsLink>> LinksAsync(CancellationToken ct)
    {
        var set = await writers.GetWritersAsync(false, ct);
        // Datacenter that does not answer: its last read storages count, never "none" (the rights of its people would be removed).
        if (set.Unread.FirstOrDefault(u => u.LastKnown is null) is { } unread)
            throw ApiException.InvalidState(unread.Warning);
        var all = await servers.GetAllAsync(ct);
        return
        [
            .. set.Writers.Concat(set.Unread.SelectMany(u => u.LastKnown!)).SelectMany(w => all.Where(s => PbsWriterMatcher.Matches(s, w.Dto.Server, w.Port, w.Fingerprint))
                    .Select(s => new PbsLink(w.Dto.DatacenterId, s.Id, w.Dto.Datastore, w.Dto.Namespace)))
                .Distinct()
        ];
    }
}

/// <summary>
///     PBS identities: for each PBS server whose creation token is in the vault (or served by a connector outside the stack),
///     the same people as the Proxmox identities, with their PBS rights derived from their wilco rights (<see cref="PbsWishBuilder" />); the
///     connector creates, renews and removes accounts, tokens and ACLs (<see cref="PbsIdentityProvisioner" />). Pass after each Proxmox
///     pass (<see cref="ProxmoxIdentityService.AfterPass" />) or on demand from the server page.
/// </summary>
internal sealed class PbsIdentityService(
    ProxmoxIdentityService proxmox,
    IPbsServerRepository servers,
    IPbsIdentityLinks links,
    IPbsProvisioningAccessFactory pbsAccess,
    IProvisioningAccessFactory access,
    ICoffreSecrets coffre,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<PbsIdentityService> logger,
    IRoleCatalog? roles = null,
    IObjectGroupSource? objectGroups = null,
    IDepartedTasks? departed = null,
    IArmingService? arming = null) : IPbsIdentityAdmin, IDisposable
{
    private sealed record PassInfo(bool Active, DateTimeOffset At, ProvisioningReport? Report, string? Error, IReadOnlyDictionary<string, string> Logins, int Rotation,
        bool Stopped = false);

    private readonly SemaphoreSlim _Gate = new(1, 1);
    private readonly ConcurrentDictionary<string, PassInfo> _Passes = new(StringComparer.Ordinal);
    private long _LastPassTicks;

    public void Dispose() => _Gate.Dispose();

    private int Rotation => (int)Math.Clamp(settings.GetInteger(ZoneSettings.IdentityRotationDays), 1, 3650);

    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));

    /// <summary>One pass over all enabled PBS servers, or only <paramref name="only" />.</summary>
    public async Task SynchronizeAsync(AppUser author, CancellationToken ct, string? only = null)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            await SynchronizeLockedAsync(author, only, ct);
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task SynchronizeLockedAsync(AppUser author, string? only, CancellationToken ct)
    {
        // Asked for one server: a person is there. Otherwise only where the automatic tasks are allowed, or where a person has asked once.
        var targets = (only is null ? await servers.GetWithAccountsAsync(ct) : await servers.GetAllAsync(ct)).Where(s => only is null || s.Id == only)
            .Where(s => access.IsRemote(s) || coffre.Lire(CleSecret.DuProvisionnement(s.Id)) is { Length: > 0 }).ToList();
        if (targets.Count == 0)
        {
            Interlocked.Exchange(ref _LastPassTicks, time.GetUtcNow().UtcTicks);
            return;
        }

        if (only is not null)
            await servers.KeepAccountsAsync(only, ct);
        var (people, assignments) = await proxmox.LoadPeopleAsync(ct);
        var functions = roles is null ? FunctionCatalog.DefaultRoleFunctions : await roles.FunctionsAsync(ct);
        var groups = objectGroups is null ? null : await objectGroups.GetAllAsync(ct);
        var known = await links.LinksAsync(ct);
        var logins = people.GroupBy(p => p.ExternalId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Login, StringComparer.Ordinal);
        foreach (var server in targets)
        {
            var sink = new PbsAuditSink(audit, author, server);
            var wishes = PbsWishBuilder.Build(people, assignments, own => AccessRules.Grants(own, functions, groups), server.Id, known);
            try
            {
                if (access.IsRemote(server))
                {
                    var bilan = await access.ProvisionRemoteAsync(server, wishes, Rotation, ct);
                    if (!bilan.Actif || bilan.Rapport is null)
                    {
                        Remember(server.Id, false, null, null, logins);
                        continue;
                    }

                    foreach (var entry in bilan.Audit)
                        await sink.RecordAsync(entry, ct);
                    await DepartAsync(server, author, bilan.Departs, ct);
                    Remember(server.Id, true, bilan.Rapport, null, logins);
                    continue;
                }

                var secret = coffre.Lire(CleSecret.DuProvisionnement(server.Id));
                if (secret is not { Length: > 0 })
                    continue;
                var departures = departed is null ? null : new Departures(departed, audit, server, author);
                var report = await new PbsIdentityProvisioner(new CoffreLie(coffre, ProxmoxConnection.From(server).EnteredUrls), sink, time, logger, departures)
                    .RunAsync(server.Id, pbsAccess.OpenPbsProvisioning(server, secret, Timeout), wishes, Rotation, ct);
                Remember(server.Id, true, report, null, logins);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Identités PBS {Server} : lecture impossible ({Error})", server.Name, ex.Message);
                Remember(server.Id, true, null, ex.Message, logins);
                await sink.RecordAsync(new IdentityAuditEntry(server.Id, ProxmoxIdentityActionKind.Refuse, "-", null, null, false, ex.Message), ct);
            }
        }

        if (only is null)
            Interlocked.Exchange(ref _LastPassTicks, time.GetUtcNow().UtcTicks);
    }

    private async Task DepartAsync(DatacenterRecord server, AppUser author, IEnumerable<string> principals, CancellationToken ct)
    {
        if (departed is null)
            return;
        foreach (var principal in principals)
            await new Departures(departed, audit, server, author).DepartedAsync(server.Id, principal, ct);
    }

    private void Remember(string serverId, bool active, ProvisioningReport? report, string? error, IReadOnlyDictionary<string, string> logins)
    {
        _Passes.TryGetValue(serverId, out var before);
        var kept = report is null && before is not null ? before.Report : report;
        _Passes[serverId] = new PassInfo(active, time.GetUtcNow(), kept, error, logins, Rotation, Stopped: !active && before is { Stopped: true });
    }

    // ------------------------------------------------------------------ page block

    public async Task<IdentitiesDto> GetAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        var remote = access.IsRemote(server);
        var enabled = remote || coffre.Lire(CleSecret.DuProvisionnement(server.Id)) is { Length: > 0 };
        _Passes.TryGetValue(server.Id, out var pass);
        var last = Interlocked.Read(ref _LastPassTicks);
        var next = last > 0
            ? new DateTimeOffset(last, TimeSpan.Zero).AddMinutes(Math.Clamp(settings.GetInteger(ZoneSettings.IdentityResyncMinutes), 5, 1440))
            : (DateTimeOffset?)null;
        var dto = new IdentitiesDto { Remote = remote, DatacenterName = server.Name, RotationDays = Rotation, Preparation = PbsIdentityPrep.Build() };
        if (pass is { Active: false, Stopped: true, Report.Accounts.Count: > 0 } stopped)
            return dto with
            {
                State = IdentityBlockState.Stopped, Accounts = IdentityBlockRules.Ordered(IdentityBlockRules.Kept(stopped.Report.Accounts.Select(a => ToDto(a, stopped.Logins)))),
                LastPass = stopped.At, RotationDays = stopped.Rotation
            };
        if (!remote && AdressesJetons.IdentitesEffacees(coffre, server.Id))
            return dto with { State = IdentityBlockState.ReadFailed, Error = Messages.Identities_Error_TokenAgain, LastPass = pass?.At };
        if (!enabled || pass is { Active: false })
            return dto with { State = IdentityBlockState.Disabled };
        if (pass is null)
            return dto with { State = IdentityBlockState.FirstPass };
        var state = pass.Error is not null ? IdentityBlockState.ReadFailed : pass.Report is null ? IdentityBlockState.FirstPass : IdentityBlockState.Active;
        return dto with
        {
            State = state, Accounts = IdentityBlockRules.Ordered((pass.Report?.Accounts ?? []).Select(a => ToDto(a, pass.Logins))), Error = pass.Error,
            LastPass = pass.At, NextPass = next, Created = pass.Report?.Created ?? 0, RotationDays = pass.Rotation
        };
    }

    /// <summary>Table row: person (sign-in), PBS account, PBS rights in the "Profile" column, no scope (the rights say it).</summary>
    internal static IdentityAccountDto ToDto(ProvisionedAccount account, IReadOnlyDictionary<string, string> logins)
    {
        var assumed = account.Owner?.StartsWith("assume:", StringComparison.Ordinal) == true;
        return new IdentityAccountDto
        {
            Person = assumed ? account.UserId[..account.UserId.IndexOf('@', StringComparison.Ordinal)]
                : account.Owner is not null && logins.TryGetValue(account.Owner, out var login) ? login : account.UserId,
            UserId = account.UserId, Group = account.Group, Scope = assumed ? null : account.Group?.StartsWith(PbsIdentityRules.RoleAdmin + " /", StringComparison.Ordinal) == true && !account.Group.Contains(", ", StringComparison.Ordinal) ? "all" : "pbs-part", Assumed = assumed, State = account.State,
            TokenEnd = account.TokenExpire > 0 ? DateTimeOffset.FromUnixTimeSeconds(account.TokenExpire) : null
        };
    }

    public async Task RunAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        await LogAsync(user, server, AuditActions.ProxmoxIdentityRun, "Run", null);
        var author = new AppUser(user.Id, user.Id, [], null, null);
        _ = Task.Run(async () =>
        {
            try
            {
                await SynchronizeAsync(author, CancellationToken.None, server.Id);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Identités PBS {Server} : passage demandé arrêté ({Error})", server.Name, ex.Message);
            }
        }, CancellationToken.None);
    }

    public async Task SetTokenAsync(string serverId, IdentityTokenRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = await ServerAsync(serverId, ct);
        if (access.IsRemote(server))
            throw ApiException.Validation(Messages.Identities_Error_RemoteToken);
        RequireArmed(server, user);
        var secret = (request.Secret ?? "").Trim();
        if (secret.Length is 0 or > 256 || secret.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw ApiException.Validation(Messages.Identities_Error_TokenInvalid);
        try
        {
            // Reading the accounts and ACLs with this token: if it is refused, nothing is kept.
            var opened = pbsAccess.OpenPbsProvisioning(server, secret, Timeout);
            await opened.ListUsersAsync(ct);
            await opened.ListAclAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await LogAsync(user, server, AuditActions.ProxmoxIdentityToken, "Token", ex.Message);
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_PbsProvisioningRead, TextRules.Cut(ex.Message, 200)));
        }

        if (!AdressesJetons.Ranger(coffre, CleSecret.DuProvisionnement(server.Id), secret, ProxmoxConnection.From(server).EnteredUrls))
            throw ApiException.Conflict(Messages.Identities_Error_TokenAgain);
        _Passes.TryRemove(server.Id, out _);
        await LogAsync(user, server, AuditActions.ProxmoxIdentityToken, "Token", null);
        await RunAsync(server.Id, user, ct);
    }

    public async Task StopAsync(string serverId, IdentityStopRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var purge = request.Mode == "delete";
        if (!purge && request.Mode != "stop")
            throw ApiException.Validation(Messages.Identities_Error_Mode);
        var server = await ServerAsync(serverId, ct);
        RequireArmed(server, user);
        if (purge && !ConfirmNameRules.Matches(request.ConfirmName, server.Name))
            throw ApiException.Validation(Messages.Identities_Error_ConfirmName);
        await _Gate.WaitAsync(ct);
        try
        {
            // The turn may have been long to come (a pass in progress): the arming is judged again.
            RequireArmed(server, user);
            var sink = new PbsAuditSink(audit, user, server);
            if (access.IsRemote(server))
                await StopRemoteAsync(server, purge, sink, ct);
            else
                await StopLocalAsync(server, purge, sink, ct);
            _Passes.TryGetValue(server.Id, out var before);
            _Passes[server.Id] = purge || before?.Report is null
                ? new PassInfo(false, time.GetUtcNow(), null, null, new Dictionary<string, string>(), 1)
                : new PassInfo(false, time.GetUtcNow(), before.Report, null, before.Logins, before.Rotation, Stopped: true);
            await LogAsync(user, server, purge ? AuditActions.ProxmoxIdentityPurge : AuditActions.ProxmoxIdentityStop, purge ? "Purge" : "Stop", null);
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task StopLocalAsync(DatacenterRecord server, bool purge, PbsAuditSink sink, CancellationToken ct)
    {
        var key = CleSecret.DuProvisionnement(server.Id);
        if (coffre.Lire(key) is not { Length: > 0 } secret)
        {
            if (purge)
                throw ApiException.Validation(Messages.Identities_Error_NoToken);
            // Erased with a former address: stopped for good, the writes go out again with the shared token.
            AdressesJetons.OublierIdentites(coffre, server.Id);
            return;
        }

        if (purge)
        {
            var report = await new PbsIdentityProvisioner(coffre, sink, time, logger).RunAsync(server.Id, pbsAccess.OpenPbsProvisioning(server, secret, Timeout), [], 1, ct,
                purge: true);
            if (report is not { Ran: true, Failed: 0 })
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_PurgeFailed, report.Failed));
        }

        coffre.Effacer(key);
    }

    private async Task StopRemoteAsync(DatacenterRecord server, bool purge, PbsAuditSink sink, CancellationToken ct)
    {
        IReadOnlyList<ProxmoxIdentityWish> wishes = [];
        if (!purge)
        {
            // "Stop only" sends the real wishes: an old connector that ignores the mode would do an ordinary pass, never a removal.
            var (people, assignments) = await proxmox.LoadPeopleAsync(ct);
            var functions = roles is null ? FunctionCatalog.DefaultRoleFunctions : await roles.FunctionsAsync(ct);
            var groups = objectGroups is null ? null : await objectGroups.GetAllAsync(ct);
            wishes = PbsWishBuilder.Build(people, assignments, own => AccessRules.Grants(own, functions, groups), server.Id, await links.LinksAsync(ct));
        }

        var bilan = await access.ProvisionRemoteAsync(server, wishes, Rotation, ct, purge ? ModeProvisionnement.Purge : ModeProvisionnement.Arret);
        foreach (var entry in bilan.Audit)
            await sink.RecordAsync(entry, ct);
        if (purge && !bilan.Actif)
            throw ApiException.Validation(Messages.Identities_Error_NoToken);
        if (bilan.Rapport is { Failed: > 0 } failed)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_PurgeFailed, failed.Failed));
        if (!bilan.Arrete)
            throw ApiException.Validation(Messages.Identities_Error_OldConnector);
    }

    private async Task<DatacenterRecord> ServerAsync(string serverId, CancellationToken ct) =>
        await servers.GetAsync(serverId, ct) is { Kind: EndpointKind.Pbs } server
            ? server
            : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_NotFound, serverId));

    private void RequireArmed(DatacenterRecord server, AppUser user)
    {
        if (arming is not null && !arming.IsArmed(user.ArmingId, server))
            throw ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Identities_Error_Unarmed, server.Name), server.Name);
    }

    private Task LogAsync(AppUser user, DatacenterRecord server, string action, string what, string? failure)
    {
        var context = new AuditContext { EntityName = server.Name, Detail = AuditDetail.Verbatim("PBS " + what) };
        return audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, failure is null ? context : context.Failed(TextRules.Cut(failure, 200)));
    }

    /// <summary>Stops the scheduled tasks of a person who no longer has an account on this PBS, and writes it to the audit.</summary>
    private sealed class Departures(IDepartedTasks departed, IAuditService audit, DatacenterRecord server, AppUser author) : IIdentityDepartures
    {
        public async Task DepartedAsync(string datacenterId, string principal, CancellationToken ct)
        {
            var count = await departed.StopAsync(principal, datacenterId, ct);
            if (count == 0)
                return;
            var context = new AuditContext { EntityName = server.Name, Detail = AuditDetail.Verbatim($"Tâches programmées arrêtées : {count}") };
            await audit.LogAsync(author, AuditActions.ProxmoxIdentityUpdate, AuditEntityTypes.PbsServer, server.Id, context);
        }
    }

    /// <summary>wilco audit for each action of the PBS pass (never a secret), on the PBS server.</summary>
    private sealed class PbsAuditSink(IAuditService audit, AppUser author, DatacenterRecord server) : IIdentityAudit
    {
        public async Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct)
        {
            var action = entry.Kind switch
            {
                ProxmoxIdentityActionKind.CreateUser or ProxmoxIdentityActionKind.CreateToken => AuditActions.ProxmoxIdentityCreate,
                ProxmoxIdentityActionKind.DeleteUser or ProxmoxIdentityActionKind.DeleteToken => AuditActions.ProxmoxIdentityDelete,
                ProxmoxIdentityActionKind.Refuse => AuditActions.ProxmoxIdentityRefuse,
                _ => AuditActions.ProxmoxIdentityUpdate
            };
            var what = string.Join(' ', new[] { "PBS", entry.Kind.ToString(), entry.UserId + (entry.TokenName is null ? "" : "!" + entry.TokenName), entry.Group }
                .Where(t => !string.IsNullOrEmpty(t)));
            var context = new AuditContext { EntityName = server.Name, Detail = AuditDetail.Verbatim(what) };
            await audit.LogAsync(author, action, AuditEntityTypes.PbsServer, server.Id, entry.Success ? context : context.Failed(entry.Reason));
        }
    }
}

/// <summary>At startup: the PBS pass follows each background Proxmox pass.</summary>
internal sealed class PbsIdentityHook(ProxmoxIdentityService proxmox, PbsIdentityService pbs) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        proxmox.AfterPass = (author, ct) => pbs.SynchronizeAsync(author, ct);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
