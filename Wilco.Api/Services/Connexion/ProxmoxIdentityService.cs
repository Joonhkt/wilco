using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services.Connexion;

/// <summary>Starts the provisioning of Proxmox identities when rights are given to a group (<see cref="LinkedGroupsService" />).</summary>
public interface IProxmoxIdentityTrigger
{
    /// <summary>Starts a background pass (only one at a time, a second one requested during the first follows it); never throws.</summary>
    void Trigger(string author);

    /// <summary>
    ///     When a person signs in: re-runs a pass if the last one is older than the configured delay, or if the person
    ///     (<paramref name="principal" />) is new to the last pass of an active datacenter, at most once per delay for them
    ///     (never more than one pass at a time; no. 60: a broken Graph does not re-run a pass at every sign-in).
    /// </summary>
    void TriggerIfStale(string author, string? principal = null);

    /// <summary>
    ///     Write refused for lack of a ready Proxmox identity: a pass to create their account, at most once per configured delay
    ///     for this person. Never for a technical user; never throws.
    /// </summary>
    void TriggerForMissing(string author, string principal);
}

/// <summary>
///     Relay between the refusal of a write for lack of identity (Proxmox client factory) and the provisioning pass: resolved at call time,
///     because the identity service depends on the factory (opening the accounts).
/// </summary>
internal sealed class MissingIdentitySignal(IServiceProvider services)
{
    public void Raise(AppUser user)
    {
        if (!JetonEcriture.IsSystem(user.Id))
            services.GetService<IProxmoxIdentityTrigger>()?.TriggerForMissing(string.IsNullOrEmpty(user.Email) ? user.Id : user.Email, user.Id);
    }
}

/// <summary>Opening the accounts of a datacenter with its provisioning token (the zone's connector).</summary>
internal interface IProvisioningAccessFactory
{
    IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout);

    /// <summary>True if the datacenter is served by a connector outside the stack: its provisioning token is in the vault of its VM.</summary>
    bool IsRemote(DatacenterRecord datacenter);

    /// <summary>
    ///     Provisioning pass done by the datacenter's connector outside the stack (signed order <c>ProvisionnerZone</c>): it reads its
    ///     provisioning token, writes the created tokens into its vault, and returns the summary, the audit and the departures (never a secret).
    /// </summary>
    Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
        CancellationToken ct, string? mode = null);
}

/// <summary>
///     Proxmox identities ("Proxmox knows who does what"): for each datacenter whose provisioning token is in the
///     vault, reads the people wilco knows (Entra members through Graph with pagination, local accounts, people from
///     the LDAP directory seen at a sign-in), computes their profile on this datacenter and lets the connector create or remove their
///     Proxmox users and tokens. An incomplete read (Graph refused, database) stops everything: a departure is never decided on partial data.
///     Nothing writes with the person's token yet.
/// </summary>
internal sealed partial class ProxmoxIdentityService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISignInSecrets signIn,
    GraphClient graph,
    IDatacenterRepository datacenters,
    IProvisioningAccessFactory access,
    ICoffreSecrets coffre,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILoggerFactory loggers,
    IDepartedTasks? departed = null,
    IExternalPresence? presence = null,
    Wilco.Api.Services.IArmingService? arming = null,
    Wilco.Api.Services.IRoleCatalog? roles = null) : IProxmoxIdentityTrigger, IProxmoxIdentityAdmin
{
    private readonly ILogger _Logger = loggers.CreateLogger<ProxmoxIdentityService>();
    private int _Running;
    private int _Pending;
    private long _LastPassTicks;
    private long _LastAttemptTicks;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _Forced = new(StringComparer.Ordinal);

    /// <summary>End of the last pass (null: none since startup).</summary>
    public DateTimeOffset? LastPass => Interlocked.Read(ref _LastPassTicks) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    private TimeSpan SignInDelay => TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(ZoneSettings.IdentitySignInMinutes), 1, 60));

    public void TriggerIfStale(string author, string? principal = null)
    {
        // Last attempt, successful or not (no. 60): a broken Graph does not re-run a full pass at every sign-in.
        var ticks = Interlocked.Read(ref _LastAttemptTicks);
        if (ticks == 0 || time.GetUtcNow() - new DateTimeOffset(ticks, TimeSpan.Zero) >= SignInDelay)
            Trigger(author);
        // Person unknown to the last pass of an active datacenter: their account is created right away, without waiting for the delay.
        else if (principal is not null && IsNewcomer(principal) && TryForce(principal))
            Trigger(author);
    }

    public void TriggerForMissing(string author, string principal)
    {
        if (!JetonEcriture.IsSystem(principal) && _Passes.Values.Any(p => p.Active) && TryForce(principal))
            Trigger(author);
    }

    /// <summary>New to the last pass of at least one active datacenter (no active datacenter: nothing to create).</summary>
    private bool IsNewcomer(string principal) => _Passes.Values.Any(p => p.Active && !p.Principals.Contains(principal));

    /// <summary>At most one forced pass per person and per configured delay (no. 60); expired entries are forgotten.</summary>
    private bool TryForce(string principal)
    {
        var now = time.GetUtcNow();
        var delay = SignInDelay;
        foreach (var (key, at) in _Forced)
            if (now - at >= delay)
                _Forced.TryRemove(new KeyValuePair<string, DateTimeOffset>(key, at));
        return _Forced.TryAdd(principal, now);
    }

    public void Trigger(string author)
    {
        Interlocked.Exchange(ref _Pending, 1);
        _ = Task.Run(async () =>
        {
            if (Interlocked.Exchange(ref _Running, 1) == 1)
                return; // a pass is running: it will see the pending request when it ends
            try
            {
                while (Interlocked.Exchange(ref _Pending, 0) == 1)
                {
                    try
                    {
                        await SynchronizeAsync(new AppUser(author, author, [], null, null), CancellationToken.None);
                        await AfterPassAsync(new AppUser(author, author, [], null, null));
                    }
                    catch (Exception ex)
                    {
                        _Logger.LogWarning("Identités Proxmox : passage arrêté ({Error})", ex.Message);
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _Running, 0);
            }

            // A request that arrived between the last check and the release must not be left without a pass.
            if (Volatile.Read(ref _Pending) == 1)
                Trigger(author);
        });
    }

    /// <summary>
    ///     One pass over all enabled datacenters (provisioning token in the vault), or over <paramref name="only" /> alone (pass
    ///     requested from its page); returns the summary of each one.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ProvisioningReport>> SynchronizeAsync(AppUser author, CancellationToken ct, string? only = null)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            return await SynchronizeLockedAsync(author, only, ct);
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>Datacenters of a pass: the Proxmox ones, or <paramref name="only" /> alone (never another).</summary>
    internal static IEnumerable<DatacenterRecord> PassDatacenters(IEnumerable<DatacenterRecord> all, string? only) =>
        all.Where(d => d.Kind == EndpointKind.Pve && (only is null || string.Equals(d.Id, only, StringComparison.Ordinal)));

    private async Task<IReadOnlyDictionary<string, ProvisioningReport>> SynchronizeLockedAsync(AppUser author, string? only, CancellationToken ct)
    {
        // A pass over a single datacenter does not count for the delay of full passes (sign-in, timer).
        if (only is null)
            Interlocked.Exchange(ref _LastAttemptTicks, time.GetUtcNow().UtcTicks);
        var enabled = new List<(DatacenterRecord Datacenter, string Secret)>();
        // Datacenter served by a connector outside the stack: its provisioning token is in the vault of its VM, the pass is done there.
        var remote = new List<DatacenterRecord>();
        // Asked for one datacenter: a person is there. Otherwise only where the automatic tasks are allowed, or where a person has asked once.
        foreach (var datacenter in PassDatacenters(only is null ? await datacenters.GetWithAccountsAsync(ct) : await datacenters.GetAllAsync(ct), only))
            if (access.IsRemote(datacenter))
                remote.Add(datacenter);
            else if (coffre.Lire(CleSecret.DuProvisionnement(datacenter.Id)) is { Length: > 0 } secret)
                enabled.Add((datacenter, secret));
        var reports = new Dictionary<string, ProvisioningReport>(StringComparer.Ordinal);
        if (enabled.Count == 0 && remote.Count == 0)
        {
            if (only is null)
                Interlocked.Exchange(ref _LastPassTicks, time.GetUtcNow().UtcTicks);
            return reports;
        }

        if (only is not null)
            await datacenters.KeepAccountsAsync(only, ct);
        var (people, assignments, reach) = await LoadAsync(ct);
        var clientAccounts = await ClientsAsync(ct);
        var infos = ProxmoxWishBuilder.People(people, assignments);
        var rotation = (int)Math.Clamp(settings.GetInteger(ZoneSettings.IdentityRotationDays), 1, 3650);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        foreach (var (datacenter, secret) in enabled)
        {
            var provisioner = new ProxmoxIdentityProvisioner(new CoffreLie(coffre, ProxmoxConnection.From(datacenter).EnteredUrls), new AuditSink(audit, author, datacenter), time, _Logger,
                departed is null ? null : new DepartureSink(departed, audit, author, datacenter));
            // Assumed accounts (processes with no person behind them) are always wanted, along with the people.
            var wishes = Wishes(people, assignments, reach, clientAccounts, datacenter.Id);
            try
            {
                reports[datacenter.Id] = await provisioner.RunAsync(datacenter.Id, access.OpenProvisioning(datacenter, secret, timeout), wishes, rotation, ct);
                Remember(datacenter.Id, true, reports[datacenter.Id], null, infos);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Accounts cannot be read (token refused, datacenter unreachable): nothing was written, another datacenter can go through.
                _Logger.LogWarning("Identités Proxmox {Datacenter} : lecture impossible ({Error})", datacenter.Name, ex.Message);
                Remember(datacenter.Id, true, null, ex.Message, infos);
                await new AuditSink(audit, author, datacenter).RecordAsync(
                    new IdentityAuditEntry(datacenter.Id, ProxmoxIdentityActionKind.Refuse, "-", null, null, false, ex.Message), ct);
            }
        }

        foreach (var datacenter in remote)
        {
            var sink = new AuditSink(audit, author, datacenter);
            var wishes = Wishes(people, assignments, reach, clientAccounts, datacenter.Id);
            try
            {
                var bilan = await access.ProvisionRemoteAsync(datacenter, wishes, rotation, ct);
                if (!bilan.Actif || bilan.Rapport is null)
                {
                    Remember(datacenter.Id, false, null, null, infos);
                    continue; // no provisioning token in the connector's vault: nothing read, nothing written
                }

                foreach (var entry in bilan.Audit)
                    await sink.RecordAsync(entry, ct);
                if (departed is not null)
                    foreach (var principal in bilan.Departs)
                        await new DepartureSink(departed, audit, author, datacenter).DepartedAsync(datacenter.Id, principal, ct);
                reports[datacenter.Id] = bilan.Rapport;
                Remember(datacenter.Id, true, bilan.Rapport, null, infos);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Connector absent, old or refusing: the outcome is audited, another datacenter can go through.
                _Logger.LogWarning("Identités Proxmox {Datacenter} : passage par le connecteur impossible ({Error})", datacenter.Name, ex.Message);
                Remember(datacenter.Id, true, null, ex.Message, infos);
                await sink.RecordAsync(new IdentityAuditEntry(datacenter.Id, ProxmoxIdentityActionKind.Refuse, "-", null, null, false, ex.Message), ct);
            }
        }

        if (only is null)
            Interlocked.Exchange(ref _LastPassTicks, time.GetUtcNow().UtcTicks);
        return reports;
    }

    /// <summary>
    ///     Wishes of a datacenter: the people (fine-grained scopes included: their ACLs on the clients' pools from the registry), the assumed
    ///     accounts (always wanted) and the accounts of the portal clients.
    /// </summary>
    private List<ProxmoxIdentityWish> Wishes(List<ProxmoxPerson> people, List<AssignmentDto> assignments, ProxmoxReach reach,
        IReadOnlyList<ProxmoxWishBuilder.ClientAccount> clients, string datacenterId) =>
    [
        .. ProxmoxWishBuilder.Build(people, assignments, datacenterId, reach with { Clients = clients }), .. ProxmoxIdentityRules.AssumedWishes(),
        .. ProxmoxWishBuilder.Clients(clients, datacenterId, IdentityPrep.PortalPrivileges(settings.GetText(PortailSettings.AllowedGestures)).Count > 0)
    ];

    /// <summary>Registry clients (code, datacenter, pool, active): one Proxmox account per client for the portal actions.</summary>
    private async Task<IReadOnlyList<ProxmoxWishBuilder.ClientAccount>> ClientsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Clients.AsNoTracking().Select(c => new ProxmoxWishBuilder.ClientAccount(c.Code, c.DatacenterId, c.Pool, c.Active)).ToListAsync(ct);
    }

    /// <summary>
    ///     People, rights and object groups. Entra: members of the linked groups read through Graph (all pages); a failed read
    ///     stops everything, and so does a sign-in in use whose secret cannot be read: its people are not known, they have not left.
    /// </summary>
    private async Task<(List<ProxmoxPerson> People, List<AssignmentDto> Assignments, ProxmoxReach Reach)> LoadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await db.Groups.AsNoTracking().ToListAsync(ct);
        var linked = groups.Where(g => g.EntraGroupId is not null).ToList();
        var assignments = (await db.RoleAssignments.AsNoTracking().ToListAsync(ct)).Select(a => new AssignmentDto
        {
            Id = a.Id, PrincipalType = a.PrincipalType, PrincipalId = a.PrincipalId, Profile = a.Profile, ScopeType = a.ScopeType, ScopeId = a.ScopeId,
            ScopeLabel = a.ScopeLabel
        }).ToList();
        var providers = (await signIn.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra).ToDictionary(p => p.Id, StringComparer.Ordinal);
        var unusable = (await db.SignInProviders.AsNoTracking().Where(p => p.Enabled && p.Kind == SignInProviderKind.Entra).ToListAsync(ct))
            .Where(p => !providers.ContainsKey(p.Id)).Select(p => p.ButtonName).ToList();
        if (unusable.Count > 0)
            throw new InvalidOperationException($"secret of the sign-in {string.Join(", ", unusable)} unreadable, enter it again");
        var people = new Dictionary<string, ProxmoxPerson>(StringComparer.Ordinal);

        // Entra: the truth is Graph (not the groups of the person's last token).
        var entraGroups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var entraLogin = new Dictionary<string, (string Upn, bool Enabled)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in linked.Where(g => g.Source is not null && providers.ContainsKey(g.Source)))
        {
            foreach (var member in await graph.GroupMembersAsync(providers[group.Source!], group.EntraGroupId!, ct))
            {
                entraLogin[member.Id] = (member.UserPrincipalName, member.Enabled && (!entraLogin.TryGetValue(member.Id, out var before) || before.Enabled));
                if (!entraGroups.TryGetValue(member.Id, out var ids))
                    entraGroups[member.Id] = ids = [];
                ids.Add(group.Id);
            }
        }

        foreach (var (oid, (upn, enabled)) in entraLogin)
            people[$"entra:{oid}"] = new ProxmoxPerson(ProxmoxPersonKind.Entra, oid, upn, enabled, entraGroups[oid], oid);

        // People seen at a sign-in: direct rights of an Entra account, directory groups.
        var seen = await db.ExternalPeople.AsNoTracking().ToListAsync(ct);
        foreach (var person in seen)
        {
            var entra = providers.ContainsKey(person.Source) || person.Source == SignInRules.ConfigurationProviderId;
            // Entra application roles: they grant rights at sign-in, so they also give the Proxmox profile.
            assignments.AddRange(AppRoleAssignments(person, entra));
            if (entra && (people.ContainsKey($"entra:{person.Id}") || !person.Login.Contains('@', StringComparison.Ordinal)))
                continue;
            if (!entra && person.Source != SignInRules.DirectorySource)
                continue;
            // Still there? Re-read from their source (no. 24: a departure without a new sign-in was never seen); source unreachable or disabled: kept.
            var present = presence is null || await presence.FoundAtSourceAsync(person.Id, ct);
            if (SeenPerson(person, entra, present, linked) is var (key, seenPerson))
                people[key] = seenPerson;
        }

        // Local accounts, active or not (a disabled account loses its identity).
        var membership = await db.GroupMembers.AsNoTracking().ToListAsync(ct);
        foreach (var user in await db.Users.AsNoTracking().ToListAsync(ct))
            people[$"local:{user.Id}"] = new ProxmoxPerson(ProxmoxPersonKind.Local, user.Id, user.Login, user.Enabled,
                membership.Where(m => m.UserId == user.Id).Select(m => m.GroupId).ToList(), RightsService.UserPrincipalPrefix + user.Id);

        return ([.. people.Values], assignments, await ReachAsync(db, assignments, ct));
    }

    /// <summary>
    ///     Object groups, read only if a right applies to a group: the same as the rights computation (<see cref="ObjectGroupStore" />),
    ///     with the datacenter of each Lab environment; profile roles according to the preparation (ACLs of fine-grained scopes).
    /// </summary>
    private async Task<ProxmoxReach> ReachAsync(WilcoDbContext db, IReadOnlyCollection<AssignmentDto> assignments, CancellationToken ct)
    {
        var grouped = assignments.Any(a => a.ScopeType == ScopeType.Group);
        return new ProxmoxReach(grouped ? await ObjectGroupStore.LoadAsync(db, ct) : null,
            (await PrepGroupsAsync(ct)).ToDictionary(g => g.Group, StringComparer.Ordinal),
            LaboEnvironments: grouped ? await db.LaboEnvironments.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.DatacenterId, StringComparer.Ordinal, ct) : null,
            GroupNames: IdentityPrep.ParseRoleGroups(settings.GetText(ZoneSettings.IdentityRoleGroups)));
    }

    /// <summary>
    ///     Person seen at a sign-in (Entra direct right, LDAP directory): active only if their source still knows them
    ///     (<paramref name="present" />). Null for another source.
    /// </summary>
    internal static (string Key, ProxmoxPerson Person)? SeenPerson(ExternalPersonRow person, bool entra, bool present, IReadOnlyList<GroupRow> linked)
    {
        if (entra)
            return ($"entra:{person.Id}", new ProxmoxPerson(ProxmoxPersonKind.Entra, person.Id, person.Login, present, [], person.Id));
        if (person.Source != SignInRules.DirectorySource)
            return null;
        var ids = linked.Where(g => person.GroupKeys.Contains(g.EntraGroupId!, StringComparer.OrdinalIgnoreCase)).Select(g => g.Id).ToList();
        return ($"ldap:{person.Id}", new ProxmoxPerson(ProxmoxPersonKind.Directory, person.Id, person.Login, present, ids, person.Id));
    }

    /// <summary>
    ///     Rights given by the Entra application roles kept at the last sign-in (same rules as at sign-in,
    ///     <see cref="AccessRules.FromLegacyRoles" />); none for another source.
    /// </summary>
    internal static IReadOnlyList<AssignmentDto> AppRoleAssignments(ExternalPersonRow person, bool entra) =>
        entra && person.AppRoles.Count > 0 ? AccessRules.FromLegacyRoles(person.Id, person.AppRoles) : [];

    /// <summary>Stops the scheduled tasks of a person who has left and writes it to the audit.</summary>
    private sealed class DepartureSink(IDepartedTasks departed, IAuditService audit, AppUser author, DatacenterRecord datacenter) : IIdentityDepartures
    {
        public async Task DepartedAsync(string datacenterId, string principal, CancellationToken ct)
        {
            var count = await departed.StopAsync(principal, datacenterId, ct);
            if (count == 0)
                return;
            var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Verbatim($"Tâches programmées arrêtées : {count}") };
            await audit.LogAsync(author, AuditActions.ProxmoxIdentityUpdate, AuditEntityTypes.Datacenter, datacenter.Id, context);
        }
    }

    /// <summary>Writes the wilco audit for each action of the connector (never a secret).</summary>
    private sealed class AuditSink(IAuditService audit, AppUser author, DatacenterRecord datacenter) : IIdentityAudit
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
            var what = string.Join(' ', new[] { entry.Kind.ToString(), entry.UserId + (entry.TokenName is null ? "" : "!" + entry.TokenName), entry.Group }
                .Where(t => !string.IsNullOrEmpty(t)));
            var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Verbatim(what) };
            await audit.LogAsync(author, action, AuditEntityTypes.Datacenter, datacenter.Id,
                entry.Success ? context : context.Failed(entry.Reason));
        }
    }
}

/// <summary>
///     Periodic check of the Proxmox identities: a pass shortly after startup then at the configured interval ("Resynchronization of
///     Proxmox identities"), for arrivals, departures, profile changes and tokens to renew. Without a provisioning
///     token in the vault, a pass does nothing.
/// </summary>
internal sealed class ProxmoxIdentityScheduler(IProxmoxIdentityTrigger identities, ISettingsService settings, ILogger<ProxmoxIdentityScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan _StartupDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(_StartupDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    identities.Trigger(JetonEcriture.SystemPrincipal);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Identités Proxmox : passage périodique non lancé ({Error})", ex.Message);
                }

                await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(ZoneSettings.IdentityResyncMinutes), 5, 1440)), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
