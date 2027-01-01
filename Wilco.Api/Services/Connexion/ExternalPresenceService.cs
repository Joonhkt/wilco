using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services.Connexion;

/// <summary>Presence of a directory or OpenID person at their source (also read by the revalidation of open consoles).</summary>
public interface IExternalPresence
{
    /// <summary>
    ///     False if the person's source is disabled or removed (seen at each call), or if it no longer finds them: their session and their API
    ///     tokens are no longer accepted.
    /// </summary>
    Task<bool> StillPresentAsync(string principalId, CancellationToken ct);

    /// <summary>False only if the source no longer finds the person, or says their account is disabled; a disabled source says nothing.</summary>
    Task<bool> FoundAtSourceAsync(string principalId, CancellationToken ct);
}

/// <summary>
///     Person who came through the directory or OpenID (Entra ID): still there? Re-read from their source at most at the "Directory person
///     re-read" interval, at each request they make (session or API token). Account disabled there: their API tokens are revoked
///     (audit "API token revoked") and they no longer have any rights, like a disabled local account; they get them back by signing in again.
///     Not found in the directory: no rights either, but their API tokens come back with them. A read account that sees less (narrowed base or
///     filter, lost right) answers the same as a departure.
///     Source unreachable, or provider that cannot be queried (OpenID other than Entra ID): the person is kept.
///     Source disabled or removed by an administrator: refused at the next request, without waiting for the re-read.
/// </summary>
internal sealed class ExternalPresenceService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISignInSecrets secrets,
    IDirectoryClient directory,
    GraphClient graph,
    IAuditService audit,
    IAccessResolver access,
    ISettingsService settings,
    IMemoryCache cache,
    TimeProvider time,
    ILogger<ExternalPresenceService> logger,
    Wilco.Connecteur.Zone.Passkeys.RegistrePortees? portees = null) : IExternalPresence
{
    /// <summary>Key of a person's last re-read (forgotten at their next sign-in).</summary>
    internal static string CacheKey(string principalId) => "external-presence:" + principalId;

    /// <summary>Absence already traced: one line when it begins, not one per re-read.</summary>
    private static string AbsenceKey(string principalId) => "external-absence:" + principalId;

    private enum Presence
    {
        /// <summary>Source unreachable, missing, or cannot be queried.</summary>
        Unknown,
        Found,

        /// <summary>The directory shows nobody under this name.</summary>
        NotShown,

        /// <summary>Account disabled, or deleted from Entra ID.</summary>
        Closed
    }

    public async Task<bool> StillPresentAsync(string principalId, CancellationToken ct) =>
        !AccountRules.RereadAtSource(principalId) || await secrets.SourceActiveAsync(principalId, ct) && await FoundAtSourceAsync(principalId, ct);

    public async Task<bool> FoundAtSourceAsync(string principalId, CancellationToken ct)
    {
        if (!AccountRules.RereadAtSource(principalId))
            return true;
        if (cache.TryGetValue(CacheKey(principalId), out bool known))
            return known;

        var (presence, person) = await LookupAsync(principalId, ct);
        var present = presence is Presence.Found or Presence.Unknown;
        cache.Set(CacheKey(principalId), present, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ConnexionSettings.PersonRefreshMinutes))));
        if (presence == Presence.Found)
            cache.Remove(AbsenceKey(principalId));
        else if (presence == Presence.Closed)
            await RevokeAsync(principalId, person!, ct);
        else if (presence == Presence.NotShown)
            await SuspendAsync(principalId, person!);
        return present;
    }

    private async Task<(Presence Presence, ExternalPersonRow? Person)> LookupAsync(string principalId, CancellationToken ct)
    {
        ExternalPersonRow? person;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            person = await db.ExternalPeople.AsNoTracking().FirstOrDefaultAsync(p => p.Id == principalId, ct);
        if (person is null)
            return (Presence.Unknown, null);

        try
        {
            // Disabled account (Entra ID, Active Directory) = gone: that is how a departure is handled first, deletion comes weeks later.
            if (person.Source == SignInRules.DirectorySource)
            {
                if (await secrets.DirectoryAsync(ct) is not { } config || SignInRules.PresenceLogin(config.LoginWith, person.Login, person.Email) is not { } login)
                    return (Presence.Unknown, person);
                var found = await directory.FindAsync(config, login, ct);
                if (found is null or { Disabled: true })
                    return (found is null ? Presence.NotShown : Presence.Closed, person);
                if (!string.Equals(found.PrincipalId, person.Id, StringComparison.OrdinalIgnoreCase))
                    return (OfAnother(found.PrincipalId, person.Id), person);
                await DropLostGroupsAsync(person, found, ct);
                return (Presence.Found, person);
            }

            var provider = (await secrets.ProvidersAsync(ct)).FirstOrDefault(p => p.Id == person.Source);
            if (provider is not { Kind: SignInProviderKind.Entra })
                return (Presence.Unknown, person);
            // By object identifier (the one from the sign-in): a changed or shared address no longer makes the person count as gone.
            return (await graph.UserPresentAsync(provider, principalId, person.Email ?? person.Login, ct) switch
            {
                true => Presence.Found,
                false => Presence.Closed,
                null => Presence.Unknown
            }, person);
        }
        catch (Exception ex) when (ex is DirectoryUnavailableException or GraphPermissionException or OidcTokenException or OidcUnavailableException
                                       or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Relecture de {Principal} auprès de sa source impossible : gardée", principalId);
            return (Presence.Unknown, person);
        }
    }

    /// <summary>
    ///     Groups the directory no longer gives them, taken away without waiting for their next sign-in: their rights (request, key, schedule) are
    ///     computed right after. Never a group added here: a group that opens rights is received at sign-in.
    /// </summary>
    private async Task DropLostGroupsAsync(ExternalPersonRow person, DirectoryPerson found, CancellationToken ct)
    {
        if (!found.GroupsComplete || !string.Equals(found.PrincipalId, person.Id, StringComparison.Ordinal))
            return;
        var held = found.Groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (person.GroupKeys.All(held.Contains))
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ExternalPeople.FirstOrDefaultAsync(p => p.Id == person.Id, ct) is not { } row)
            return;
        var kept = Enumerable.Range(0, row.GroupKeys.Count).Where(i => held.Contains(row.GroupKeys[i])).ToList();
        var lost = row.GroupKeys.Where(k => !held.Contains(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        row.GroupNames = [.. kept.Select(i => i < row.GroupNames.Count ? row.GroupNames[i] : row.GroupKeys[i])];
        row.GroupKeys = [.. kept.Select(i => row.GroupKeys[i])];
        await db.SaveChangesAsync(ct);
        access.Invalidate();
        // Only the linked groups give rights: those are traced, like the re-read of the Entra groups.
        foreach (var group in (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).ToListAsync(ct)).Where(g => lost.Contains(g.EntraGroupId!)))
            await audit.LogAsync(AppUser.System, AuditActions.GroupMembers, AuditEntityTypes.Group, group.Id, new AuditContext
            {
                EntityName = group.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Directory_Left), ObjectList.Block([person.DisplayName]))
            });
    }

    /// <summary>
    ///     This login now belongs to another account: the person is gone, their keys do not pass to whoever received it. Without two object
    ///     identifiers to compare (a DN changes when an account is moved), only suspended.
    /// </summary>
    private static Presence OfAnother(string found, string known) =>
        Guid.TryParse(found.AsSpan(SignInRules.DirectoryPrefix.Length), out _) && Guid.TryParse(known.AsSpan(SignInRules.DirectoryPrefix.Length), out _)
            ? Presence.Closed
            : Presence.NotShown;

    /// <summary>Nothing to undo when they are found again: their tokens are only refused meanwhile, those of their schedules included.</summary>
    private async Task SuspendAsync(string principalId, ExternalPersonRow person)
    {
        access.Invalidate();
        if (cache.TryGetValue(AbsenceKey(principalId), out _))
            return;
        cache.Set(AbsenceKey(principalId), true);
        logger.LogWarning("{Principal} introuvable dans l'annuaire : plus aucun droit, jetons d'API suspendus jusqu'à son retour", principalId);
        await audit.LogAsync(AppUser.System, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, principalId, new AuditContext
        {
            EntityName = person.DisplayName,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_External_NotShown), person.Login, AuditDetail.Of(nameof(Messages.AuditText_External_Directory)))
        });
    }

    private async Task RevokeAsync(string principalId, ExternalPersonRow person, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var revoked = await db.ApiTokens.Where(t => t.OwnerId == principalId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        portees?.RevoquerPersonne(principalId);
        access.Invalidate();
        logger.LogWarning("{Principal} introuvable dans sa source : plus aucun droit, {Count} jeton(s) d'API révoqué(s)", principalId, revoked);
        await audit.LogAsync(AppUser.System, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, principalId, new AuditContext
        {
            EntityName = person.DisplayName,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_External_Gone), person.Login,
                AuditDetail.Of(person.Source == SignInRules.DirectorySource ? nameof(Messages.AuditText_External_Directory) : nameof(Messages.AuditText_External_Oidc)), revoked)
        });
    }
}
