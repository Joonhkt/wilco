using System.Globalization;
using Entities.Services;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     Identity pass on a PBS server: like <see cref="ProxmoxIdentityProvisioner" />, with the same plan of accounts and
///     tokens (<see cref="ProxmoxIdentityRules.Plan" />, names translated by <see cref="PbsIdentityRules" />), then the ACLs of each kept
///     account and its tokens (<see cref="PbsIdentityRules.PlanAcl" />). The wishes carry the PBS rights in their "profil" field
///     (<see cref="PbsIdentityRules.Format" />). Secrets in the vault under the server identifier, never elsewhere; every action is audited.
/// </summary>
internal sealed class PbsIdentityProvisioner(ICoffreSecrets coffre, IIdentityAudit audit, TimeProvider time, ILogger logger, IIdentityDepartures? departures = null)
{
    /// <summary>Fictitious group of the PBS accounts in the account plan (PBS has no groups).</summary>
    private static readonly string _PlanGroup = ProxmoxIdentityRules.GroupFor(PbsIdentityRules.PlanProfile)!;

    public async Task<ProvisioningReport> RunAsync(string serverId, IPbsIdentityAccess access, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
        CancellationToken ct, bool purge = false)
    {
        var actual = (await access.ListUsersAsync(ct))
            .Select(u => PbsIdentityRules.ToWilco(u.UserId) is { } w ? u with { UserId = w, Groups = [_PlanGroup] } : null).OfType<ProxmoxActualUser>().ToList();

        // Wanted rights of each person; an unreadable rights text is refused (unusable profile), never guessed.
        var wanted = new Dictionary<string, IReadOnlyList<PbsAclEntry>>(StringComparer.Ordinal);
        var planWishes = new List<ProxmoxIdentityWish>(wishes.Count);
        foreach (var wish in purge ? Array.Empty<ProxmoxIdentityWish>() : wishes)
        {
            var entries = PbsIdentityRules.Parse(wish.Profile);
            wanted[wish.ExternalId] = entries ?? [];
            // Unusable PBS name (more than 64 characters): the plan refuses the person, never an account under the Proxmox name.
            var login = PbsIdentityRules.UserId(wish.Kind, wish.Login) is null ? "" : wish.Login;
            planWishes.Add(wish with { Login = login, Profile = entries is null ? "!" : entries.Count > 0 ? PbsIdentityRules.PlanProfile : null });
        }

        var plan = ProxmoxIdentityRules.Plan(planWishes, actual, time.GetUtcNow(), rotationDays,
            (user, token) => ProxmoxIdentityRules.SecretHeld(coffre.Lire(CleSecret.DeLaPersonne(serverId, Pbs(user), token.Name)),
                coffre.Lire(CleSecret.DeLaFinDuJeton(serverId, Pbs(user), token.Name)), token.Expire));
        var owners = actual.Where(u => u.Comment is not null).ToDictionary(u => Pbs(u.UserId), u => u.Comment!, StringComparer.Ordinal);
        var failedUsers = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<ProxmoxIdentityAction>();
        int created = 0, deleted = 0, updated = 0, failed = 0, refused = 0, skipped = 0;

        foreach (var action in plan)
        {
            var user = Pbs(action.UserId);
            if (action.Kind == ProxmoxIdentityActionKind.Refuse)
            {
                refused++;
                await RecordAsync(serverId, action.Kind, user, null, null, false, action.Reason.ToString(), ct);
                continue;
            }

            // Fictitious group: a group change makes no sense on PBS (rights follow through ACLs).
            if (action.Kind == ProxmoxIdentityActionKind.UpdateGroup)
            {
                done.Add(action);
                continue;
            }

            if (failedUsers.Contains(user) && action.Kind == ProxmoxIdentityActionKind.CreateToken)
            {
                skipped++;
                continue;
            }

            try
            {
                await ExecuteAsync(serverId, access, action, user, ct);
                if (action.Kind == ProxmoxIdentityActionKind.CreateUser && action.Comment is not null)
                    owners[user] = action.Comment;
                else if (action.Kind == ProxmoxIdentityActionKind.DeleteUser && owners.Remove(user, out var owner))
                    await DepartedAsync(serverId, wishes, wanted, owner, ct);
                done.Add(action);
                await RecordAsync(serverId, action.Kind, user, action.TokenName, null, true, null, ct);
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
                failedUsers.Add(user);
                await RecordAsync(serverId, action.Kind, user, action.TokenName, null, false, Short(ex.Message), ct);
                logger.LogWarning("Identités PBS {Server} : {Action} en échec : {Error}", serverId, action, Short(ex.Message));
            }
        }

        // Kept accounts: wanted with rights, belonging to wilco (comment = the person), without failure in this pass.
        var kept = new Dictionary<string, IReadOnlyList<PbsAclEntry>>(StringComparer.Ordinal);
        foreach (var wish in purge ? Array.Empty<ProxmoxIdentityWish>() : wishes.Where(w => w.Active))
        {
            if (PbsIdentityRules.UserId(wish.Kind, wish.Login) is not { } user || failedUsers.Contains(user) || wanted[wish.ExternalId].Count == 0
                || !owners.TryGetValue(user, out var owner) || owner != wish.ExternalId || plan.Any(a => a.Kind == ProxmoxIdentityActionKind.Refuse && Pbs(a.UserId) == user))
                continue;
            kept[user] = wanted[wish.ExternalId];
        }

        var read = true;
        if (kept.Count > 0)
            (updated, failed, read) = await SyncAclAsync(serverId, access, kept, updated, failed, ct);

        if (read)
            Link(serverId, wishes, owners, kept);
        var accounts = ProxmoxIdentityProvisioner.BuildAccounts(actual, plan, done)
            .Select(a => a with { UserId = Pbs(a.UserId), Group = a.Owner is not null && wanted.TryGetValue(a.Owner, out var e) && e.Count > 0 ? Summary(e) : null })
            .ToList();
        return new ProvisioningReport(created, deleted, updated, failed, refused, skipped, [], true, accounts);
    }

    /// <summary>Summary of the PBS rights of an account, shown in the "Profile" column of the Identities block: "DatastoreAdmin
    /// /datastore/b/paris".</summary>
    internal static string Summary(IEnumerable<PbsAclEntry> entries) => string.Join(", ", entries.Select(e => $"{e.Role} {e.Path}"));

    /// <summary>
    ///     ACLs read again after the accounts (a redone token loses its own on PBS): removals first, then additions. A reading that fails is one
    ///     more failure of the pass, false in <c>Read</c>: the accounts removed before it, and who left, are still told.
    /// </summary>
    private async Task<(int Updated, int Failed, bool Read)> SyncAclAsync(string serverId, IPbsIdentityAccess access, Dictionary<string, IReadOnlyList<PbsAclEntry>> kept, int updated,
        int failed, CancellationToken ct)
    {
        IReadOnlyList<ProxmoxActualUser> users;
        IReadOnlyList<PbsActualAcl> acl;
        try
        {
            users = await access.ListUsersAsync(ct);
            acl = await access.ListAclAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await RecordAsync(serverId, ProxmoxIdentityActionKind.UpdateGroup, "-", null, null, false, Short(ex.Message), ct);
            logger.LogWarning("Identités PBS {Server} : droits illisibles : {Error}", serverId, Short(ex.Message));
            return (updated, failed + 1, false);
        }

        var tokens = users.ToDictionary(u => u.UserId, u => (IReadOnlyList<string>)[.. u.Tokens.Select(t => t.Name)], StringComparer.Ordinal);
        foreach (var step in PbsIdentityRules.PlanAcl(kept, tokens, acl))
        {
            try
            {
                await access.SetAclAsync(step.AuthId, step.Path, step.Role, step.Propagate, step.Kind == PbsAclActionKind.Remove, ct);
                updated++;
                await RecordAsync(serverId, ProxmoxIdentityActionKind.UpdateGroup, step.AuthId, null, step.ToString(), true, null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                await RecordAsync(serverId, ProxmoxIdentityActionKind.UpdateGroup, step.AuthId, null, step.ToString(), false, Short(ex.Message), ct);
                logger.LogWarning("Identités PBS {Server} : {Step} {AuthId} en échec : {Error}", serverId, step, step.AuthId, Short(ex.Message));
            }
        }

        return (updated, failed, true);
    }

    private async Task ExecuteAsync(string serverId, IPbsIdentityAccess access, ProxmoxIdentityAction action, string user, CancellationToken ct)
    {
        switch (action.Kind)
        {
            case ProxmoxIdentityActionKind.CreateUser:
                await access.CreateUserAsync(user, action.Comment!, ct);
                break;
            case ProxmoxIdentityActionKind.CreateToken:
                var secret = await access.CreateTokenAsync(user, action.TokenName!, action.TokenExpire!.Value, ct);
                try
                {
                    coffre.Ecrire(CleSecret.DeLaPersonne(serverId, user, action.TokenName!), secret);
                    coffre.Ecrire(CleSecret.DeLaFinDuJeton(serverId, user, action.TokenName!), action.TokenExpire!.Value.ToString(CultureInfo.InvariantCulture));
                }
                catch
                {
                    // A token whose secret is not kept is useless and must not remain.
                    await access.DeleteTokenAsync(user, action.TokenName!, CancellationToken.None);
                    throw;
                }

                break;
            case ProxmoxIdentityActionKind.EnableUser:
                await access.EnableUserAsync(user, ct);
                break;
            case ProxmoxIdentityActionKind.DeleteToken:
                await access.DeleteTokenAsync(user, action.TokenName!, ct);
                coffre.Effacer(CleSecret.DeLaPersonne(serverId, user, action.TokenName!));
                coffre.Effacer(CleSecret.DeLaFinDuJeton(serverId, user, action.TokenName!));
                break;
            case ProxmoxIdentityActionKind.DeleteUser:
                await access.DeleteUserAsync(user, ct);
                foreach (var name in ProxmoxIdentityRules.TokenNames)
                {
                    coffre.Effacer(CleSecret.DeLaPersonne(serverId, user, name));
                    coffre.Effacer(CleSecret.DeLaFinDuJeton(serverId, user, name));
                }

                break;
            default:
                throw new InvalidOperationException($"Étape inconnue : {action.Kind}.");
        }
    }

    /// <summary>A person who no longer has an account on this PBS: their scheduled tasks on this server stop (not a technical account).</summary>
    private async Task DepartedAsync(string serverId, IReadOnlyList<ProxmoxIdentityWish> wishes, Dictionary<string, IReadOnlyList<PbsAclEntry>> wanted, string owner,
        CancellationToken ct)
    {
        var wish = wishes.FirstOrDefault(w => w.ExternalId == owner);
        if (departures is null || wish is null || wish.Kind == ProxmoxPersonKind.Assumed || string.IsNullOrWhiteSpace(wish.Principal)
            || (wish.Active && wanted.GetValueOrDefault(owner) is { Count: > 0 }))
            return;
        try
        {
            await departures.DepartedAsync(serverId, wish.Principal, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Identités PBS {Server} : tâches programmées d'un départ non arrêtées ({Error})", serverId, ex.Message);
        }
    }

    /// <summary>Link from each person to their PBS account (vault, server key): only a kept account of theirs; otherwise the link goes.</summary>
    private void Link(string serverId, IReadOnlyList<ProxmoxIdentityWish> wishes, Dictionary<string, string> owners, Dictionary<string, IReadOnlyList<PbsAclEntry>> kept)
    {
        foreach (var wish in wishes.Where(w => !string.IsNullOrWhiteSpace(w.Principal)))
        {
            var key = CleSecret.DuLien(serverId, wish.Principal!);
            var user = PbsIdentityRules.UserId(wish.Kind, wish.Login);
            if (user is not null && (!kept.ContainsKey(user) || !owners.TryGetValue(user, out var owner) || owner != wish.ExternalId))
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
                logger.LogWarning("Identités PBS {Server} : lien de {Key} non gardé ({Error})", serverId, key, ex.Message);
            }
        }
    }

    private static string Pbs(string wilcoUserId) => PbsIdentityRules.FromWilco(wilcoUserId) ?? wilcoUserId;

    private async Task RecordAsync(string serverId, ProxmoxIdentityActionKind kind, string userId, string? token, string? detail, bool success, string? reason,
        CancellationToken ct)
    {
        try
        {
            await audit.RecordAsync(new IdentityAuditEntry(serverId, kind, userId, token, detail, success, reason), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Identités PBS {Server} : audit non écrit ({Error})", serverId, ex.Message);
        }
    }

    private static string Short(string message) => TextRules.Cut(message, 300);
}
