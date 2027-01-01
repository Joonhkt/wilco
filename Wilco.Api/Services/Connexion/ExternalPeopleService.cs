using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services.Connexion;

/// <summary>Person recognized by a provider or the directory, at the time of their sign-in.</summary>
internal sealed record ExternalIdentity(string PrincipalId, string Source, string SourceLabel, string Login, string DisplayName, string? Email,
    IReadOnlyList<(string Key, string Name)> Groups)
{
    /// <summary>Application roles from the token (Entra mode only; a sign-in through OpenID or the directory gives none).</summary>
    public IReadOnlyList<string> AppRoles { get; init; } = [];
}

/// <summary>
///     People who came through OpenID or the directory: registered at their first sign-in with their
///     groups, re-read at each sign-in; a person with no rights at their first sign-in triggers a notification to the admins
///     ("New person without permissions" notification).
/// </summary>
public interface IExternalPeople
{
    Task<IReadOnlyList<ExternalPersonDto>> ListAsync(CancellationToken ct);
}

internal sealed class ExternalPeopleService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAccessResolver access,
    INotificationEvents events,
    IMemoryCache cache,
    TimeProvider time,
    ILogger<ExternalPeopleService> logger,
    IAdminGrantNotifier? adminGrants = null,
    IAccessRequests? requests = null) : IExternalPeople
{
    public async Task<IReadOnlyList<ExternalPersonDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.ExternalPeople.AsNoTracking().OrderByDescending(p => p.LastLoginAt).ToListAsync(ct);
        var labels = await SourceLabelsAsync(db, ct);
        var linked = await LinkedKeysAsync(db, ct);
        return rows.Select(r => ToDto(r, labels, linked)).ToList();
    }

    /// <summary>Registers or updates the person and their groups; true at their first sign-in.</summary>
    internal async Task<bool> RecordAsync(ExternalIdentity identity, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var row = await db.ExternalPeople.FirstOrDefaultAsync(p => p.Id == identity.PrincipalId, ct);
        var first = row is null;
        if (row is null)
        {
            row = new ExternalPersonRow { Id = identity.PrincipalId, Source = identity.Source, FirstLoginAt = now };
            db.ExternalPeople.Add(row);
        }

        var groups = identity.Groups.DistinctBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Take(500).ToList();
        var keys = groups.Select(g => g.Key).ToList();
        // Groups changed (or first sign-in): who already held an admin role, for "New administrator" through a linked group.
        var before = adminGrants is not null && keys.Count > 0 && (first || !keys.SequenceEqual(row.GroupKeys, StringComparer.OrdinalIgnoreCase))
            ? await adminGrants.SnapshotAsync(db, ct)
            : null;
        if (requests is not null)
        {
            // Leaving a group: their access requests for it no longer block a return, and a pending request will no longer give it back.
            await requests.MarkLeftAsync(identity.PrincipalId, (_, key) => !keys.Contains(key, StringComparer.OrdinalIgnoreCase), ct);
            // Joining a group that would make them admin: the group is held back, an access request waits for another admin.
            if (before is not null)
            {
                var held = await requests.HoldAdminArrivalsAsync(new AccessArrival(before, identity.PrincipalId, identity.DisplayName, identity.Login,
                    first ? [] : [.. row.GroupKeys], [.. groups.Select(g => (g.Key, g.Name))], SignIn: true), ct);
                groups = [.. groups.Where(g => !held.Contains(g.Key))];
                keys = [.. groups.Select(g => g.Key)];
            }
        }

        row.Source = identity.Source;
        row.Login = TextRules.Cut(identity.Login, 200);
        row.DisplayName = TextRules.Cut(identity.DisplayName, 200);
        row.Email = identity.Email is null ? null : TextRules.Cut(identity.Email, 200);
        row.GroupKeys = keys;
        row.GroupNames = groups.Select(g => TextRules.Cut(g.Name, 200)).ToList();
        row.AppRoles = identity.AppRoles.Distinct(StringComparer.Ordinal).Take(50).Select(r => TextRules.Cut(r, 100)).ToList();
        row.LastLoginAt = now;
        await db.SaveChangesAsync(ct);
        // Groups changed: the rights follow right away; back again (sign-in accepted by their source), they are no longer "not found".
        access.Invalidate();
        cache.Remove(ExternalPresenceService.CacheKey(identity.PrincipalId));
        if (before is not null)
            await adminGrants!.NotifyAsync(AdminGrantRules.Gains(before, before.WithGroupKeys(row.Id, row.DisplayName, keys)), AppUser.System,
                Messages.Notif_AdminGranted_BySignIn);
        return first;
    }

    /// <summary>First sign-in without rights: the admins are notified ("As soon as it happens" notification, email and Teams by default).</summary>
    internal async Task NotifyIfPendingAsync(ExternalIdentity identity, CancellationToken ct)
    {
        try
        {
            var rights = await access.ResolveAsync(identity.PrincipalId, identity.DisplayName, [], [], ct);
            if (rights.Grants.Count > 0)
                return;
            // Their access request has already gone to the admins ("Admin access request"): no second notification.
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                if (await db.AdminRevocations.AnyAsync(r => r.Gesture == AdminGesture.GroupArrival && r.PrincipalId == identity.PrincipalId
                                                            && r.Status == AdminRevocationStatus.Pending, ct))
                    return;
            }

            var occurrence = new NotificationOccurrence(NotificationCatalog.PersonPending, "", identity.PrincipalId, null,
                LocalText.Format(() => Messages.Notif_Engine_PersonPending, identity.DisplayName, identity.SourceLabel),
                "/rights?account=" + Uri.EscapeDataString(identity.PrincipalId), LinkLabel: new LocalText(() => Messages.Notif_Link_SeePerson));
            _ = Task.Run(() => events.RaiseAsync(occurrence), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Personne {Principal} sans droit : notification impossible", identity.PrincipalId);
        }
    }

    /// <summary>People whose source (directory, provider) is in use: those of a disabled or removed one cannot come in, so are nobody's other admin.</summary>
    internal static IQueryable<ExternalPersonRow> OfActiveSources(WilcoDbContext db) => db.ExternalPeople.AsNoTracking().Where(p =>
        p.Source == SignInRules.DirectorySource
            ? db.Directories.Any(d => d.Id == 1 && d.Enabled)
            : p.Source == SignInRules.ConfigurationProviderId || db.SignInProviders.Any(s => s.Id == p.Source && s.Enabled));

    internal static async Task<Dictionary<string, string>> SourceLabelsAsync(WilcoDbContext db, CancellationToken ct)
    {
        var labels = (await db.SignInProviders.AsNoTracking().Select(p => new { p.Id, p.Kind, p.ButtonName }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => SignInRules.SourceLabel(p.Kind, p.ButtonName), StringComparer.Ordinal);
        labels[SignInRules.DirectorySource] = SignInRules.SourceLabel(null, null);
        labels.TryAdd(SignInRules.ConfigurationProviderId, SignInRules.SourceLabel(SignInProviderKind.Entra, null));
        return labels;
    }

    /// <summary>Where a linked group comes from ("Entra ID", "Active Directory", name of the OpenID button); empty for a local group.</summary>
    internal static string GroupSourceLabel(GroupRow group, IReadOnlyDictionary<string, string> labels)
    {
        if (group.EntraGroupId is not { } key)
            return "";
        var source = group.Source ?? SignInRules.SourceOfKey(key) ?? SignInRules.ConfigurationProviderId;
        return labels.GetValueOrDefault(source) ?? "Entra ID";
    }

    /// <summary>People who came into wilco, by group key (case ignored).</summary>
    internal static async Task<Dictionary<string, int>> PeopleByKeyAsync(WilcoDbContext db, CancellationToken ct) =>
        (await db.ExternalPeople.AsNoTracking().Select(p => p.GroupKeys).ToListAsync(ct))
        .SelectMany(k => k.Distinct(StringComparer.OrdinalIgnoreCase))
        .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

    internal static async Task<Dictionary<string, string>> LinkedKeysAsync(WilcoDbContext db, CancellationToken ct) =>
        (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).Select(g => new { g.Id, Key = g.EntraGroupId! }).ToListAsync(ct))
        .GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

    internal static ExternalPersonDto ToDto(ExternalPersonRow row, IReadOnlyDictionary<string, string> labels, IReadOnlyDictionary<string, string> linked)
    {
        var label = labels.GetValueOrDefault(row.Source) ?? row.Source;
        return new ExternalPersonDto
        {
            Id = row.Id,
            DisplayName = row.DisplayName,
            Login = row.Login,
            Email = row.Email,
            Source = row.Source,
            SourceLabel = label,
            SourceKind = row.Source == SignInRules.DirectorySource ? ExternalSourceKind.Directory : ExternalSourceKind.OpenId,
            Groups = row.GroupKeys.Select((key, i) => new ExternalGroupDto
            {
                Key = key, Name = i < row.GroupNames.Count ? row.GroupNames[i] : key, Source = row.Source, SourceLabel = label,
                LinkedGroupId = linked.GetValueOrDefault(key)
            }).ToList(),
            FirstLoginAt = row.FirstLoginAt,
            LastLoginAt = row.LastLoginAt
        };
    }
}
