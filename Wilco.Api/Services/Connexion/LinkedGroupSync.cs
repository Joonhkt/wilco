using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Identite;

namespace Wilco.Api.Services.Connexion;

/// <summary>Members of an Entra ID group read from Microsoft Graph (nested groups included); replaced by a fake in the tests.</summary>
internal interface IEntraGroupMembers
{
    Task<IReadOnlyList<GraphUser>> GroupPeopleAsync(OidcProvider provider, string groupId, CancellationToken ct, bool fresh = false);
}

/// <summary>Person who already came through Entra ID, as the database keeps them: identifier (Entra object) and groups, keys and names in the same order.</summary>
internal sealed record LinkedGroupSyncPerson(string Id, IReadOnlyList<string> GroupKeys, IReadOnlyList<string> GroupNames);

/// <summary>Linked Entra group: its key, its name, and its members read from Graph (object identifiers), null when the read failed.</summary>
internal sealed record LinkedGroupSyncGroup(string Key, string Name, IReadOnlySet<string>? Members);

/// <summary>A person's groups after the re-read, and what changed (keys added, keys removed).</summary>
internal sealed record LinkedGroupSyncChange(string PersonId, IReadOnlyList<string> GroupKeys, IReadOnlyList<string> GroupNames,
    IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <summary>
///     Re-read of linked groups (pure core, tested): the groups of a person who came through Entra ID follow the members of the linked groups
///     read from Graph, without waiting for them to sign in again. A linked group that was read: the person is added if they are a member, removed
///     otherwise. A group not read (permission missing, Entra unreachable): nothing changes for it, never a removal on a failure. Groups that are not
///     linked stay those of the last sign-in (they grant no rights).
/// </summary>
internal static class LinkedGroupSyncRules
{
    public static IReadOnlyList<LinkedGroupSyncChange> Diff(IEnumerable<LinkedGroupSyncPerson> people, IEnumerable<LinkedGroupSyncGroup> groups)
    {
        var read = groups.Where(g => g.Members is not null).DistinctBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var changes = new List<LinkedGroupSyncChange>();
        if (read.Count == 0)
            return changes;
        foreach (var person in people)
        {
            var keys = new List<string>();
            var names = new List<string>();
            for (var i = 0; i < person.GroupKeys.Count; i++)
            {
                keys.Add(person.GroupKeys[i]);
                names.Add(i < person.GroupNames.Count ? person.GroupNames[i] : person.GroupKeys[i]);
            }

            var added = new List<string>();
            var removed = new List<string>();
            foreach (var group in read)
            {
                var member = group.Members!.Contains(person.Id);
                var at = keys.FindIndex(k => string.Equals(k, group.Key, StringComparison.OrdinalIgnoreCase));
                if (member && at < 0)
                {
                    keys.Add(group.Key);
                    names.Add(group.Name);
                    added.Add(group.Key);
                }
                else if (!member && at >= 0)
                {
                    keys.RemoveAt(at);
                    names.RemoveAt(at);
                    removed.Add(group.Key);
                }
            }

            if (added.Count > 0 || removed.Count > 0)
                changes.Add(new LinkedGroupSyncChange(person.Id, keys, names, added, removed));
        }

        return changes;
    }

    /// <summary>Members read, object identifiers in lowercase (like the identifier of a person who came through Entra ID).</summary>
    public static IReadOnlySet<string> MemberIds(IEnumerable<GraphUser> people) =>
        people.Where(p => !string.IsNullOrWhiteSpace(p.Id)).Select(p => p.Id.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
}

/// <summary>State of the last re-read: Graph permission refused (Health reports it, with "Grant in Entra ID").</summary>
internal sealed record LinkedGroupSyncState(DateTimeOffset At, bool PermissionMissing, string? ConsentUrl, int GroupsRead, int PeopleChanged);

/// <summary>Re-read of linked Entra groups: rights granted and removed without waiting for people to sign in again.</summary>
internal interface ILinkedGroupSync
{
    /// <summary>Last re-read done, null before the first.</summary>
    LinkedGroupSyncState? Last { get; }

    /// <summary>Re-reads now the members of each linked Entra group and updates the groups of the people who already came.</summary>
    Task<LinkedGroupSyncState> SyncAsync(CancellationToken ct);

    /// <summary>Requests a re-read at the next background round (group linked or changed); never throws.</summary>
    void Trigger();

    /// <summary>
    ///     "Refresh" a linked group: its members re-read right away from Graph, the groups of the people who already came
    ///     updated (a joining that would make them admin: access request), traced in the name of <paramref name="user" />; arrivals, departures,
    ///     people held back (access request) and members who never came. Group from another source: refused (it follows at each person's sign-in).
    /// </summary>
    Task<LinkedGroupRefreshDto> RefreshAsync(string groupId, AppUser user, CancellationToken ct);
}

/// <summary>
///     People who already came through Entra ID: their linked groups re-read from Graph at the "Directory person re-read" interval.
///     Added to a linked group, the person has its rights without signing in again; removed, they lose them. People who never came are
///     not created: "See members" shows them ("Never") with what they will get at their first sign-in. Change traced
///     ("Group members") and Proxmox identities re-run.
/// </summary>
internal sealed class LinkedGroupSyncService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISignInSecrets secrets,
    IEntraGroupMembers graph,
    IAccessResolver access,
    IAuditService audit,
    TimeProvider time,
    ILogger<LinkedGroupSyncService> logger,
    IProxmoxIdentityTrigger? identities = null,
    IAdminGrantNotifier? adminGrants = null,
    IAccessRequests? requests = null) : ILinkedGroupSync, IDisposable
{
    private readonly SemaphoreSlim _Gate = new(1, 1);
    private readonly SemaphoreSlim _Wake = new(0, 1);

    public LinkedGroupSyncState? Last { get; private set; }

    public void Dispose()
    {
        _Gate.Dispose();
        _Wake.Dispose();
    }

    public void Trigger()
    {
        try
        {
            if (_Wake.CurrentCount == 0)
                _Wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    /// <summary>Waits for a request (<see cref="Trigger" />) or the end of the delay; true if a request arrived.</summary>
    internal Task<bool> WaitAsync(TimeSpan delay, CancellationToken ct) => _Wake.WaitAsync(delay, ct);

    public async Task<LinkedGroupSyncState> SyncAsync(CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            return Last = (await RunAsync(null, AppUser.System, ct)).State;
        }
        finally
        {
            _Gate.Release();
        }
    }

    public async Task<LinkedGroupRefreshDto> RefreshAsync(string groupId, AppUser user, CancellationToken ct)
    {
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.EntraGroupId != null, ct)
                        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Group_NotFound, groupId));
            if (SignInRules.SourceOfKey(group.EntraGroupId!) is not null || (await secrets.ProvidersAsync(ct)).All(p => p.Kind != SignInProviderKind.Entra))
                throw ApiException.InvalidState(Messages.Rights_LinkedRefresh_Error_NotEntra);
        }

        await _Gate.WaitAsync(ct);
        RunResult result;
        try
        {
            result = await RunAsync(groupId, user, ct);
        }
        finally
        {
            _Gate.Release();
        }

        var refresh = result.Refresh ?? throw ApiException.InvalidState(Messages.Rights_LinkedRefresh_Error_Unread);
        await audit.LogAsync(user, AuditActions.LinkedGroupRefresh, AuditEntityTypes.Group, refresh.GroupId, new AuditContext
        {
            EntityName = refresh.GroupName,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Linked_Refreshed), Names(refresh.Arrived), Names(refresh.Left), Names(refresh.Held),
                Names(refresh.NeverSignedIn))
        });
        return refresh;
    }

    private static string Names(IReadOnlyList<string> names) => names.Count == 0 ? "-" : TextRules.Cut(string.Join(", ", names), 500);

    /// <summary>A re-read: its state, and for a single refreshed (and read) group, what changed.</summary>
    private sealed record RunResult(LinkedGroupSyncState State, LinkedGroupRefreshDto? Refresh);

    private async Task<RunResult> RunAsync(string? onlyGroup, AppUser author, CancellationToken ct)
    {
        var providers = (await secrets.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra).ToList();
        if (providers.Count == 0)
            return new RunResult(new LinkedGroupSyncState(time.GetUtcNow(), false, null, 0, 0), null);

        await using var db = await contexts.CreateDbContextAsync(ct);
        // Linked Entra groups only (key = bare object identifier; "ldap:" and "oidc:…" cannot be read from Graph).
        var linked = (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null && (onlyGroup == null || g.Id == onlyGroup)).ToListAsync(ct))
            .Where(g => SignInRules.SourceOfKey(g.EntraGroupId!) is null).ToList();
        var groups = new List<(GroupRow Row, LinkedGroupSyncGroup Read)>();
        var readPeople = new Dictionary<string, IReadOnlyList<GraphUser>>(StringComparer.Ordinal);
        var permissionMissing = false;
        string? consent = null;
        foreach (var group in linked)
        {
            var key = group.EntraGroupId!.Trim().ToLowerInvariant();
            IReadOnlySet<string>? members = null;
            foreach (var provider in providers.OrderBy(p => p.Id == group.Source ? 0 : 1))
            {
                try
                {
                    var found = await graph.GroupPeopleAsync(provider, key, ct, fresh: onlyGroup is not null);
                    members = LinkedGroupSyncRules.MemberIds(found);
                    readPeople[group.Id] = found;
                    break;
                }
                catch (GraphPermissionException)
                {
                    permissionMissing = true;
                    consent ??= SignInRules.GraphConsentUrl(provider.ClientId);
                }
                catch (Exception ex) when (ex is OidcTokenException or OidcUnavailableException or HttpRequestException or System.Text.Json.JsonException
                                               || ex is TaskCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogInformation("Relecture des groupes reliés : membres non lus ({Provider}) : {Error}", provider.Id, ex.GetType().Name);
                }
            }

            groups.Add((group, new LinkedGroupSyncGroup(key, group.Name, members)));
        }

        var read = groups.Count(g => g.Read.Members is not null);
        // Read at least once: the permission is there (another provider may have refused it, Health only says so if nothing is read).
        permissionMissing &= read == 0;
        var sources = providers.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var people = (await db.ExternalPeople.ToListAsync(ct)).Where(p => sources.Contains(p.Source)).ToList();
        var byId = people.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var readGroups = groups.Where(g => g.Read.Members is not null).ToList();
        // Leaving a group that was read: their access requests for it no longer block a return, a pending request will no longer give it back.
        if (requests is not null && readGroups.Count > 0)
            await requests.MarkLeftAsync(null, (person, key) => readGroups.Any(g => string.Equals(g.Read.Key, key, StringComparison.OrdinalIgnoreCase)
                                                                                    && !g.Read.Members!.Contains(person)), ct);
        var changes = LinkedGroupSyncRules.Diff(people.Select(p => new LinkedGroupSyncPerson(p.Id, p.GroupKeys, p.GroupNames)), groups.Select(g => g.Read));

        // Before saving: who already held an admin role ("New administrator" for those who receive it through the re-read).
        var before = adminGrants is null && requests is null || changes.Count == 0 ? null : await SnapshotAsync(db, ct);
        // Joining a group that would make them admin: group held back, access request to another admin; the others go through. Request
        // expired: an admin's "Refresh" creates it again like a sign-in does, the background re-read never.
        var held = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        if (before is not null && requests is not null)
            foreach (var change in changes.Where(c => c.Added.Count > 0))
            {
                var person = byId[change.PersonId];
                held[change.PersonId] = await requests.HoldAdminArrivalsAsync(new AccessArrival(before, person.Id, person.DisplayName, person.Login,
                    [.. person.GroupKeys], [.. change.GroupKeys.Select((k, i) => (k, change.GroupNames[i]))], SignIn: onlyGroup is not null), ct);
            }

        changes = [.. changes.Select(c => Without(c, held.GetValueOrDefault(c.PersonId))).Where(c => c.Added.Count > 0 || c.Removed.Count > 0)];
        if (changes.Count == 0)
            return new RunResult(new LinkedGroupSyncState(time.GetUtcNow(), permissionMissing, consent, read, 0),
                Refresh(onlyGroup, groups, readPeople, people, [], held));

        foreach (var change in changes)
        {
            var row = byId[change.PersonId];
            row.GroupKeys = [.. change.GroupKeys];
            row.GroupNames = [.. change.GroupNames];
        }

        await db.SaveChangesAsync(ct);
        access.Invalidate();
        logger.LogInformation("Relecture des groupes reliés : groupes de {Count} personne(s) mis à jour", changes.Count);

        foreach (var (row, group) in groups)
        {
            var added = changes.Where(c => c.Added.Contains(group.Key, StringComparer.OrdinalIgnoreCase)).Select(c => byId[c.PersonId].DisplayName).ToList();
            var removed = changes.Where(c => c.Removed.Contains(group.Key, StringComparer.OrdinalIgnoreCase)).Select(c => byId[c.PersonId].DisplayName).ToList();
            if (added.Count == 0 && removed.Count == 0)
                continue;
            await audit.LogAsync(author, AuditActions.GroupMembers, AuditEntityTypes.Group, row.Id, new AuditContext
            {
                EntityName = row.Name,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Linked_Synced), added.Count == 0 ? " -" : ObjectList.Block(added),
                    removed.Count == 0 ? " -" : ObjectList.Block(removed))
            });
        }

        if (before is not null && adminGrants is not null)
        {
            var after = changes.Aggregate(before, (state, c) => state.WithGroupKeys(c.PersonId, byId[c.PersonId].DisplayName, c.GroupKeys));
            await adminGrants.NotifyAsync(AdminGrantRules.Gains(before, after), AppUser.System, Messages.Notif_AdminGranted_BySync);
        }

        // Rights changed: the Proxmox identities follow (background, one pass at a time).
        identities?.Trigger(JetonEcriture.SystemPrincipal);
        return new RunResult(new LinkedGroupSyncState(time.GetUtcNow(), permissionMissing, consent, read, changes.Count),
            Refresh(onlyGroup, groups, readPeople, people, changes, held));
    }

    private async Task<AdminSnapshot> SnapshotAsync(WilcoDbContext db, CancellationToken ct) =>
        adminGrants is not null ? await adminGrants.SnapshotAsync(db, ct) : await AdminGrantNotifier.ReadAsync(db, new Dictionary<string, IReadOnlyList<string>>(), ct);

    /// <summary>A person's change without the held-back groups (access request): they are not given to them.</summary>
    private static LinkedGroupSyncChange Without(LinkedGroupSyncChange change, IReadOnlySet<string>? held)
    {
        if (held is not { Count: > 0 })
            return change;
        var keep = change.GroupKeys.Select((k, i) => (k, i)).Where(x => !held.Contains(x.k)).Select(x => x.i).ToList();
        return change with
        {
            GroupKeys = [.. keep.Select(i => change.GroupKeys[i])], GroupNames = [.. keep.Select(i => change.GroupNames[i])],
            Added = [.. change.Added.Where(k => !held.Contains(k))]
        };
    }

    /// <summary>What the "Refresh" of a single read group shows: arrivals, departures, access requests, members who never came; otherwise null.</summary>
    private static LinkedGroupRefreshDto? Refresh(string? onlyGroup, List<(GroupRow Row, LinkedGroupSyncGroup Read)> groups,
        IReadOnlyDictionary<string, IReadOnlyList<GraphUser>> readPeople, IReadOnlyList<ExternalPersonRow> people, IReadOnlyList<LinkedGroupSyncChange> changes,
        IReadOnlyDictionary<string, IReadOnlySet<string>> held)
    {
        if (onlyGroup is null || groups.FirstOrDefault(g => g.Row.Id == onlyGroup) is not { Read.Members: not null } group)
            return null;
        var byId = people.ToDictionary(p => p.Id, StringComparer.Ordinal);
        string Name(string id) => byId.TryGetValue(id, out var p) ? p.DisplayName : id;
        bool In(IReadOnlyCollection<string> keys) => keys.Contains(group.Read.Key, StringComparer.OrdinalIgnoreCase);
        static List<string> Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.CurrentCultureIgnoreCase)];
        return new LinkedGroupRefreshDto
        {
            GroupId = group.Row.Id,
            GroupName = group.Row.Name,
            Arrived = Sorted(changes.Where(c => In(c.Added)).Select(c => Name(c.PersonId))),
            Left = Sorted(changes.Where(c => In(c.Removed)).Select(c => Name(c.PersonId))),
            Held = Sorted(held.Where(h => In(h.Value)).Select(h => Name(h.Key))),
            NeverSignedIn = Sorted((readPeople.GetValueOrDefault(group.Row.Id) ?? []).Where(u => !byId.ContainsKey(u.Id.Trim().ToLowerInvariant()))
                .Select(u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.UserPrincipalName : u.DisplayName))
        };
    }
}

/// <summary>Background re-read of linked groups: a minute and a half after startup, then at the configured interval or on request.</summary>
internal sealed class LinkedGroupSyncScheduler(LinkedGroupSyncService sync, ISettingsService settings, ILogger<LinkedGroupSyncScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan _StartupDelay = TimeSpan.FromSeconds(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(_StartupDelay, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await sync.SyncAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Relecture des groupes reliés impossible ({Error})", ex.Message);
                }

                await sync.WaitAsync(TimeSpan.FromMinutes(Math.Clamp(settings.GetInteger(ConnexionSettings.PersonRefreshMinutes), 1, 1440)), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>
///     "Reading Entra ID members not granted" check: the last re-read of the linked groups read no group, Graph permission
///     refused. People added to a linked group then only get their rights at their next sign-in, and those removed
///     keep them until then. A single item for the whole application, carried by the first block; the button opens the application's permissions.
/// </summary>
internal sealed class LinkedGroupSyncHealthContribution(ILinkedGroupSync sync, IDatacenterRepository datacenters) : IHealthContribution
{
    /// <summary>Stable identifier of the item (key of the "Ignore" decisions); never rename it.</summary>
    public const string Check = "entra-group-members-unread";

    public string Name => Messages.Sante_Check_EntraGroupMembers;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        if (sync.Last is not { PermissionMissing: true, ConsentUrl: { } consent })
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        add(new HealthService.AlertId(Check), HealthSeverity.Warning, () => Messages.Sante_Category_Security, () => Messages.Health_EntraGroupMembers_Unread,
            () => Messages.Health_EntraGroupMembers_Unread_Detail, consent);
    }
}
