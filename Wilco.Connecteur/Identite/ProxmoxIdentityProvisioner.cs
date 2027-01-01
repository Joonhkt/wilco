using System.Globalization;
using Entities.Services;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;

namespace Wilco.Connecteur.Identite;

/// <summary>An audit line of provisioning (success and failure). Never carries a secret.</summary>
internal sealed record IdentityAuditEntry(string DatacenterId, ProxmoxIdentityActionKind Kind, string UserId, string? TokenName, string? Group, bool Success,
    string? Reason);

/// <summary>Where provisioning writes its audit (the core: wilco audit log). Never fails.</summary>
internal interface IIdentityAudit
{
    Task RecordAsync(IdentityAuditEntry entry, CancellationToken ct);
}

/// <summary>What the core does with a departure: stop the person's scheduled tasks (no Proxmox identity is left to them) and notify.</summary>
internal interface IIdentityDepartures
{
    /// <param name="datacenterId">Datacenter where the person no longer has an identity.</param>
    /// <param name="principal">Identifier of the person in wilco (that of their schedules).</param>
    /// <param name="ct">Cancellation.</param>
    Task DepartedAsync(string datacenterId, string principal, CancellationToken ct);
}

/// <summary>An account of the "wilco" realm as the pass leaves it (never a secret): state "ready", "renew" (to renew), "create" (to create) or
/// "removed".</summary>
internal sealed record ProvisionedAccount(string UserId, string? Owner, string? Group, long TokenExpire, string State);

/// <summary>Result of a provisioning pass. <paramref name="Blocked" /> not empty: only departures and withdrawals ran (<paramref name="Ran" />
/// false, no account listed).</summary>
internal sealed record ProvisioningReport(
    int Created, int Deleted, int Updated, int Failed, int Refused, int Skipped, IReadOnlyList<ProxmoxGroupIssue> Blocked, bool Ran,
    IReadOnlyList<ProvisionedAccount>? Accounts = null)
{
    public bool Changed => Created + Deleted + Updated > 0;
}

/// <summary>
///     Provisioning of the Proxmox identities of a datacenter: reads the accounts and groups, checks the groups
///     (a problem blocks whatever gives a right, never a departure or a withdrawal), computes the plan (<see cref="ProxmoxIdentityRules.Plan" />) and runs it. The token secrets
///     go to the vault, never elsewhere; every action, successful or not, is audited. A failing step does not stop the other people.
/// </summary>
internal sealed class ProxmoxIdentityProvisioner(ICoffreSecrets coffre, IIdentityAudit audit, TimeProvider time, ILogger logger, IIdentityDepartures? departures = null)
{
    // purge = "Stop and delete" rollback: "wishes" is empty, so every account of the realm that has an owner is removed
    // (tokens then user, vault secrets erased). Doubtful groups do not block: only the wilco accounts go.
    public async Task<ProvisioningReport> RunAsync(string datacenterId, IProxmoxAccess access, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
        CancellationToken ct, bool purge = false)
    {
        var groups = await access.ListGroupsAsync(ct);
        // Accounts of clients and of people with a fine-grained scope: their ACLs read with those of the groups; one right too many blocks like a
        // doubtful group.
        var acl = purge ? new ProxmoxAclSnapshot([], new Dictionary<string, IReadOnlyCollection<string>>()) : await access.ListAclAsync(ct);
        var issues = purge ? (IReadOnlyList<ProxmoxGroupIssue>)[] : [.. ProxmoxIdentityRules.AuditGroups(groups), .. ProxmoxIdentityRules.AuditAccounts(acl)];
        if (issues.Count > 0)
        {
            foreach (var issue in issues)
                await RecordAsync(datacenterId, ProxmoxIdentityActionKind.Refuse, issue.Group, null, null, false, $"{issue.Kind} : {issue.Detail}", ct);
            logger.LogWarning("Identités Proxmox {Datacenter} : {Count} problème(s) dans les groupes wilco-*, seuls les départs et les retraits passent", datacenterId, issues.Count);
        }

        var actualUsers = await access.ListUsersAsync(ct);
        var plan = ProxmoxIdentityRules.Plan(wishes, actualUsers, time.GetUtcNow(), rotationDays,
            (user, token) => ProxmoxIdentityRules.SecretHeld(coffre.Lire(CleSecret.DeLaPersonne(datacenterId, user, token.Name)),
                coffre.Lire(CleSecret.DeLaFinDuJeton(datacenterId, user, token.Name)), token.Expire));
        plan = [.. plan, .. ProxmoxIdentityRules.Acls(wishes, plan, acl)];
        if (!purge && ProxmoxIdentityRules.MissingAclRoles(wishes, acl) is { Count: > 0 } missing)
            logger.LogWarning("Identités Proxmox {Datacenter} : rôle(s) {Roles} absent(s) du cluster, ACL des portées fines non posées (préparation à rejouer)",
                datacenterId, string.Join(", ", missing));
        AdopterFins(datacenterId, actualUsers, plan);
        // People whose new user waits: they keep the link to the one they have.
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        if (issues.Count > 0)
        {
            waiting.UnionWith(plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).Select(a => a.Comment!));
            plan = ProxmoxIdentityRules.Withdrawals(plan, actualUsers);
        }

        // Owner of each Proxmox user (comment = original identifier): read, then created during this pass.
        var owners = actualUsers.Where(u => u.Comment is not null).ToDictionary(u => u.UserId, u => u.Comment!, StringComparer.Ordinal);
        var known = groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        var failedUsers = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<ProxmoxIdentityAction>();
        int created = 0, deleted = 0, updated = 0, failed = 0, refused = 0, skipped = 0;

        foreach (var action in plan)
        {
            if (action.Kind == ProxmoxIdentityActionKind.Refuse)
            {
                refused++;
                await RecordAsync(datacenterId, action.Kind, action.UserId, null, null, false, action.Reason.ToString(), ct);
                continue;
            }

            if (failedUsers.Contains(action.UserId) && action.Kind is ProxmoxIdentityActionKind.CreateToken or ProxmoxIdentityActionKind.UpdateGroup
                    or ProxmoxIdentityActionKind.GrantAcl)
            {
                skipped++;
                continue;
            }

            // Assumed account whose group does not exist yet (connection script to replay): expected, neither failure nor audit line at each pass.
            if (action.Kind is ProxmoxIdentityActionKind.CreateUser or ProxmoxIdentityActionKind.UpdateGroup && ProxmoxIdentityRules.IsAssumedGroup(action.Group)
                && !known.Contains(action.Group!))
            {
                skipped++;
                failedUsers.Add(action.UserId);
                continue;
            }

            try
            {
                await ExecuteAsync(datacenterId, access, action, known, ct);
                if (action.Kind == ProxmoxIdentityActionKind.CreateUser && action.Comment is not null)
                    owners[action.UserId] = action.Comment;
                else if (action.Kind == ProxmoxIdentityActionKind.DeleteUser)
                {
                    if (owners.Remove(action.UserId, out var owner))
                        await DepartedAsync(datacenterId, wishes, action.UserId, owner, ct);
                }
                done.Add(action);
                await RecordAsync(datacenterId, action.Kind, action.UserId, action.TokenName, action.Group ?? Acl(action), true, null, ct);
                switch (action.Kind)
                {
                    case ProxmoxIdentityActionKind.CreateUser or ProxmoxIdentityActionKind.CreateToken: created++; break;
                    case ProxmoxIdentityActionKind.DeleteUser or ProxmoxIdentityActionKind.DeleteToken: deleted++; break;
                    default: updated++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                failedUsers.Add(action.UserId);
                await RecordAsync(datacenterId, action.Kind, action.UserId, action.TokenName, action.Group ?? Acl(action), false, Short(ex.Message), ct);
                logger.LogWarning("Identités Proxmox {Datacenter} : {Action} en échec : {Error}", datacenterId, action, Short(ex.Message));
            }
        }

        Link(datacenterId, [.. wishes.Where(w => !waiting.Contains(w.ExternalId))], owners);
        return issues.Count > 0
            ? new ProvisioningReport(created, deleted, updated, failed, refused, skipped, issues, false)
            : new ProvisioningReport(created, deleted, updated, failed, refused, skipped, [], true, BuildAccounts(actualUsers, plan, done));
    }

    /// <summary>
    ///     Accounts left by the pass, from the state read and what succeeded: ready (nothing pending), to create or renew (a step
    ///     pending or failed), removed. A refused account (doubtful owner) does not belong to wilco: it is not listed.
    /// </summary>
    internal static IReadOnlyList<ProvisionedAccount> BuildAccounts(IEnumerable<ProxmoxActualUser> actual, IReadOnlyList<ProxmoxIdentityAction> plan,
        IReadOnlySet<ProxmoxIdentityAction> done)
    {
        var existing = actual.Where(u => ProxmoxIdentityRules.InRealm(u.UserId)).ToDictionary(u => u.UserId, StringComparer.Ordinal);
        var ids = existing.Keys.Concat(plan.Where(a => a.Kind == ProxmoxIdentityActionKind.CreateUser).Select(a => a.UserId)).Distinct(StringComparer.Ordinal);
        var accounts = new List<ProvisionedAccount>();
        foreach (var id in ids.Order(StringComparer.Ordinal))
        {
            var own = plan.Where(a => a.UserId == id).ToList();
            if (own.Any(a => a.Kind == ProxmoxIdentityActionKind.Refuse))
                continue;
            existing.TryGetValue(id, out var user);
            var owner = user?.Comment ?? own.FirstOrDefault(a => a.Comment is not null)?.Comment;
            var group = own.LastOrDefault(a => a.Group is not null)?.Group ?? (user is { Groups.Count: > 0 } ? user.Groups[0] : null);
            if (own.Any(a => a.Kind == ProxmoxIdentityActionKind.DeleteUser && done.Contains(a)))
            {
                accounts.Add(new ProvisionedAccount(id, owner, group, 0, "removed"));
                continue;
            }

            var expire = user?.Tokens.FirstOrDefault(t => t.Name == ProxmoxIdentityRules.PersonalToken)?.Expire ?? 0;
            if (own.Any(a => a.Kind == ProxmoxIdentityActionKind.DeleteToken && a.TokenName == ProxmoxIdentityRules.PersonalToken && done.Contains(a)))
                expire = 0;
            if (own.FirstOrDefault(a => a.Kind == ProxmoxIdentityActionKind.CreateToken && a.TokenName == ProxmoxIdentityRules.PersonalToken && done.Contains(a)) is { } fresh)
                expire = fresh.TokenExpire ?? 0;
            var pending = own.Any(a => !done.Contains(a));
            accounts.Add(new ProvisionedAccount(id, owner, group, expire, pending ? (user is null ? "create" : "renew") : "ready"));
        }

        return accounts;
    }

    /// <summary>
    ///     A person whose user was just deleted no longer has an identity here: their scheduled tasks stop. Not when they
    ///     keep one (UPN change: the new user already exists or was just created); an assumed account is never "gone".
    /// </summary>
    private async Task DepartedAsync(string datacenterId, IReadOnlyList<ProxmoxIdentityWish> wishes, string userId, string owner, CancellationToken ct)
    {
        var wish = wishes.FirstOrDefault(w => string.Equals(w.ExternalId, owner, StringComparison.Ordinal));
        // No more wish (local account deleted, no. 45): the principal is found through the Proxmox user and its comment.
        var principal = wish is null ? ProxmoxIdentityRules.DeletedLocalPrincipal(userId, owner) : wish.Principal;
        if (departures is null || (wish is not null && wish.Kind == ProxmoxPersonKind.Assumed) || string.IsNullOrWhiteSpace(principal))
            return;
        if (wish is not null && ProxmoxIdentityRules.WantedGroup(wish) is { Length: > 0 })
            return;
        try
        {
            await departures.DepartedAsync(datacenterId, principal, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Identités Proxmox {Datacenter} : tâches programmées d'un départ non arrêtées ({Error})", datacenterId, ex.Message);
        }
    }

    private async Task ExecuteAsync(string datacenterId, IProxmoxAccess access, ProxmoxIdentityAction action, HashSet<string> knownGroups, CancellationToken ct)
    {
        switch (action.Kind)
        {
            case ProxmoxIdentityActionKind.CreateUser:
                if (action.Group is not null && !knownGroups.Contains(action.Group))
                    throw new InvalidOperationException($"Le groupe {action.Group} n'existe pas sur ce datacenter (script de branchement à rejouer).");
                await access.CreateUserAsync(action.UserId, action.Group, action.Comment!, ct);
                break;
            case ProxmoxIdentityActionKind.CreateToken:
                var key = CleSecret.DeLaPersonne(datacenterId, action.UserId, action.TokenName!);
                var secret = await access.CreateTokenAsync(action.UserId, action.TokenName!, action.TokenExpire!.Value, ct);
                try
                {
                    coffre.Ecrire(key, secret);
                    coffre.Ecrire(CleSecret.DeLaFinDuJeton(datacenterId, action.UserId, action.TokenName!),
                        action.TokenExpire!.Value.ToString(CultureInfo.InvariantCulture));
                }
                catch
                {
                    // A token whose secret is not kept is useless and must not remain: removed right away.
                    await access.DeleteTokenAsync(action.UserId, action.TokenName!, CancellationToken.None);
                    throw;
                }

                break;
            case ProxmoxIdentityActionKind.UpdateGroup:
                if (action.Group!.Length > 0 && !knownGroups.Contains(action.Group))
                    throw new InvalidOperationException($"Le groupe {action.Group} n'existe pas sur ce datacenter (script de branchement à rejouer).");
                await access.SetGroupAsync(action.UserId, action.Group!, ct);
                break;
            case ProxmoxIdentityActionKind.EnableUser:
                await access.EnableUserAsync(action.UserId, ct);
                break;
            case ProxmoxIdentityActionKind.DeleteToken:
                await access.DeleteTokenAsync(action.UserId, action.TokenName!, ct);
                coffre.Effacer(CleSecret.DeLaPersonne(datacenterId, action.UserId, action.TokenName!));
                coffre.Effacer(CleSecret.DeLaFinDuJeton(datacenterId, action.UserId, action.TokenName!));
                break;
            case ProxmoxIdentityActionKind.DeleteUser:
                await access.DeleteUserAsync(action.UserId, ct);
                foreach (var name in ProxmoxIdentityRules.TokenNames)
                {
                    coffre.Effacer(CleSecret.DeLaPersonne(datacenterId, action.UserId, name));
                    coffre.Effacer(CleSecret.DeLaFinDuJeton(datacenterId, action.UserId, name));
                }
                break;
            case ProxmoxIdentityActionKind.GrantAcl or ProxmoxIdentityActionKind.RevokeAcl:
                await access.SetAclAsync(action.Path!, action.UserId, action.Role ?? ProxmoxIdentityRules.PortalRole, action.Kind == ProxmoxIdentityActionKind.RevokeAcl,
                    ct);
                break;
            default:
                throw new InvalidOperationException($"Étape inconnue : {action.Kind}.");
        }
    }

    /// <summary>
    ///     Old vault (secret kept without a noted end): the end read on Proxmox is noted for a token this pass does not
    ///     touch. Only this connector served the datacenter then: this secret is the right one. A switchover made afterwards will show.
    /// </summary>
    private void AdopterFins(string datacenterId, IEnumerable<ProxmoxActualUser> users, IReadOnlyList<ProxmoxIdentityAction> plan)
    {
        foreach (var user in users.Where(u => ProxmoxIdentityRules.InRealm(u.UserId)))
        {
            foreach (var token in user.Tokens.Where(t => t.Expire > 0 && ProxmoxIdentityRules.TokenNames.Contains(t.Name)))
            {
                var fin = CleSecret.DeLaFinDuJeton(datacenterId, user.UserId, token.Name);
                if (plan.Any(a => a.UserId == user.UserId && a.TokenName == token.Name) || coffre.Lire(fin) is not null
                    || coffre.Lire(CleSecret.DeLaPersonne(datacenterId, user.UserId, token.Name)) is not { Length: > 0 })
                    continue;
                coffre.Ecrire(fin, token.Expire.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>
    ///     Link from each person (identifier in wilco) to their Proxmox user, kept in the vault: the write chooses the token through this
    ///     link, never through the UPN announced in the order. Only a user whose comment is the original identifier
    ///     of the person is linked to them (a name taken by another person never is); otherwise the link is removed. A link to a
    ///     user without a token in the vault is useless (refusal on write).
    /// </summary>
    private void Link(string datacenterId, IReadOnlyList<ProxmoxIdentityWish> wishes, Dictionary<string, string> owners)
    {
        foreach (var wish in wishes.Where(w => !string.IsNullOrWhiteSpace(w.Principal)))
        {
            var key = CleSecret.DuLien(datacenterId, wish.Principal!);
            var user = ProxmoxIdentityRules.WantedGroup(wish) is { Length: > 0 } ? ProxmoxIdentityRules.UserId(wish.Kind, wish.Login) : null;
            if (user is not null && (!owners.TryGetValue(user, out var owner) || !string.Equals(owner, wish.ExternalId, StringComparison.Ordinal)))
                user = null;
            try
            {
                if (user is null)
                    coffre.Effacer(key);
                else if (!string.Equals(coffre.Lire(key), user, StringComparison.Ordinal))
                    coffre.Ecrire(key, user);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                logger.LogWarning("Identités Proxmox {Datacenter} : lien de {Key} non gardé ({Error})", datacenterId, key, ex.Message);
            }
        }
    }

    private async Task RecordAsync(string datacenterId, ProxmoxIdentityActionKind kind, string userId, string? token, string? group, bool success, string? reason,
        CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new IdentityAuditEntry(datacenterId, kind, userId, token, group, success, reason), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Identités Proxmox {Datacenter} : audit non écrit ({Error})", datacenterId, ex.Message);
        }
    }

    private static string Short(string message) => TextRules.Cut(message, 300);

    // Audit line of an ACL (client or fine-grained scope): role and path instead of the group.
    private static string? Acl(ProxmoxIdentityAction action) => action.Path is null ? null : $"{action.Role ?? ProxmoxIdentityRules.PortalRole} {action.Path}";
}
