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
    Task<bool> StillPresentAsync(string principalId, CancellationToken ct);
}

/// <summary>
///     Person who came through the directory or OpenID (Entra ID): still there? Re-read from their source at most at the "Directory person
///     re-read" interval, at each request they make (session or API token). Not found: their API tokens are revoked
///     (audit "API token revoked") and they no longer have any rights, like a disabled local account; they get them back by signing in again.
///     Source unreachable, or provider that cannot be queried (OpenID other than Entra ID): the person is kept.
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
    ILogger<ExternalPresenceService> logger) : IExternalPresence
{
    /// <summary>Key of a person's last re-read (forgotten at their next sign-in).</summary>
    internal static string CacheKey(string principalId) => "external-presence:" + principalId;

    /// <summary>False only if the source says the person no longer exists (their tokens are then revoked).</summary>
    public async Task<bool> StillPresentAsync(string principalId, CancellationToken ct)
    {
        if (!AccountRules.RereadAtSource(principalId))
            return true;
        if (cache.TryGetValue(CacheKey(principalId), out bool known))
            return known;

        var (found, person) = await LookupAsync(principalId, ct);
        var present = found != false;
        cache.Set(CacheKey(principalId), present, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ConnexionSettings.PersonRefreshMinutes))));
        if (!present)
            await RevokeAsync(principalId, person!, ct);
        return present;
    }

    /// <summary>True: found; false: not found; null: unknown (source unreachable, missing, or cannot be queried).</summary>
    private async Task<(bool? Found, ExternalPersonRow? Person)> LookupAsync(string principalId, CancellationToken ct)
    {
        ExternalPersonRow? person;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            person = await db.ExternalPeople.AsNoTracking().FirstOrDefaultAsync(p => p.Id == principalId, ct);
        if (person is null)
            return (null, null);

        try
        {
            // Disabled account (Entra ID, Active Directory) = gone: that is how a departure is handled first, deletion comes weeks later.
            if (person.Source == SignInRules.DirectorySource)
                return await secrets.DirectoryAsync(ct) is { } config && SignInRules.PresenceLogin(config.LoginWith, person.Login, person.Email) is { } login
                    ? (await directory.FindAsync(config, login, ct) is { Disabled: false }, person)
                    : (null, person);

            var provider = (await secrets.ProvidersAsync(ct)).FirstOrDefault(p => p.Id == person.Source);
            if (provider is not { Kind: SignInProviderKind.Entra })
                return (null, person);
            // By object identifier (the one from the sign-in): a changed or shared address no longer makes the person count as gone.
            return (await graph.UserPresentAsync(provider, principalId, person.Email ?? person.Login, ct), person);
        }
        catch (Exception ex) when (ex is DirectoryUnavailableException or GraphPermissionException or OidcTokenException or OidcUnavailableException
                                       or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Relecture de {Principal} auprès de sa source impossible : gardée", principalId);
            return (null, person);
        }
    }

    private async Task RevokeAsync(string principalId, ExternalPersonRow person, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var revoked = await db.ApiTokens.Where(t => t.OwnerId == principalId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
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
