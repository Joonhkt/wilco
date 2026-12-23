using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;

namespace Wilco.Api.Services;

/// <summary>
///     A notification to keep for the bell: family, sort (event or object of the link), audience, texts (called in each language),
///     link, color; and the mail sent to whoever chose it in My account (null: already written to the person themselves);
///     <paramref name="ItMailed" />:
///     the common mail went to the mail server recipients (false: they also receive the mail they chose);
///     <paramref name="MailedDirectly" />: the targeted person already received their mail by a direct send, it is not repeated by their chosen
///     channels.
/// </summary>
internal sealed record BellPostDraft(
    BellFamily Family,
    string Kind,
    string Identity,
    BellPostScope Scope,
    string ScopeId,
    Func<(string Title, string? Detail)> Compose,
    string? Link,
    BellTone Tone,
    Func<NotificationText>? Mail,
    bool ItMailed = true,
    bool MailedDirectly = false);

/// <summary>
///     Every notification also in the bell, and by mail to whoever chose it (all notifications are possible through
///     every channel): each send (mail, Teams, webhook) keeps a line, then read by each person according to their rights.
/// </summary>
public interface IBellPosts
{
    /// <summary>
    ///     Event of Settings › Notifications sent to its systems; <paramref name="kind" />: new occurrence, reminder or "Restored";
    ///     <paramref name="itMailed" />: the common mail went to the mail server recipients. <b>Never throws</b>.
    /// </summary>
    Task PostEventAsync(NotificationOccurrence occurrence, BellPostKind kind = BellPostKind.New, bool itMailed = true);

    /// <summary>Bell lines of this person for these families (their rights cover the object), in their language.</summary>
    Task<IReadOnlyList<BellItemDto>> ForAsync(BellViewer viewer, IReadOnlySet<BellFamily> families, DateTimeOffset since, CancellationToken ct);
}

/// <summary>Family × channel choices of each person, defaults of each profile.</summary>
public interface INotificationChoices
{
    /// <summary>Choices of the person, for their open families: their own, otherwise those of their profiles, otherwise those of wilco.</summary>
    Task<NotificationChoicesDto> GetMineAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>Saves choices of the person (the four channels, open families); audited.</summary>
    Task<NotificationChoicesDto> SetMineAsync(BellViewer viewer, IReadOnlyList<NotificationChoiceDto> choices, CancellationToken ct);

    /// <summary>"Back to my profile's values": erases all my choices (bell, mail, Teams, webhook); audited.</summary>
    Task<NotificationChoicesDto> ResetMineAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>Defaults of a profile, for all families.</summary>
    Task<NotificationChoicesDto> GetProfileAsync(string profile, CancellationToken ct);

    /// <summary>Saves defaults of a profile (the four channels); audited.</summary>
    Task<NotificationChoicesDto> SetProfileAsync(string profile, IReadOnlyList<NotificationChoiceDto> choices, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Families whose bell is off for the person: their choice, otherwise their profiles, otherwise the preset of their main role.
    /// </summary>
    Task<IReadOnlySet<BellFamily>> MutedAsync(BellViewer viewer, CancellationToken ct);
}

internal sealed class NotificationChoices(
    IDbContextFactory<WilcoDbContext> contexts,
    IRightsService rights,
    IAuditService audit,
    TimeProvider time) : INotificationChoices
{
    private static readonly NotificationRoute[] _Routes = Enum.GetValues<NotificationRoute>();

    public async Task<NotificationChoicesDto> GetMineAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var muted = await MutedAsync(viewer, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var mine = await PersonalAsync(db, viewer.OwnerId, ct);
        var legacy = await LegacyMutedAsync(db, viewer.OwnerId, ct);
        var defaults = await DefaultsAsync(db, ct);
        var profiles = viewer.Access?.Profiles ?? [];
        // Bell chosen by the person, family by family: their choice, or a family of the old list.
        bool Bell(BellFamily f) => mine.ContainsKey((f, NotificationRoute.Bell)) || legacy.Contains(f);
        bool Fixed(BellFamily f, NotificationRoute r) => profiles.Any(p => defaults.GetValueOrDefault(p)?.ContainsKey((f, r)) == true);
        var mail = viewer.Email is { Length: > 0 } email && Entities.Validation.IntegrationValidator.Email(email) is null;
        var destinations = (await db.NotificationDestinations.AsNoTracking().Where(d => d.OwnerId == viewer.OwnerId).Select(d => d.Route).ToListAsync(ct)).ToHashSet();
        return new NotificationChoicesDto
        {
            Choices =
            [
                .. BellRules.Families.Where(viewer.Allowed.Contains).SelectMany(f => _Routes.Select(r => r switch
                {
                    NotificationRoute.Bell => new NotificationChoiceDto
                    {
                        Family = f, Route = r, Enabled = !muted.Contains(f), Personal = Bell(f), FromProfile = !Bell(f) && Fixed(f, r)
                    },
                    NotificationRoute.Mail => new NotificationChoiceDto
                    {
                        Family = f, Route = r, Enabled = mail && NotificationRouting.Enabled(f, r, mine, defaults, profiles), Personal = mine.ContainsKey((f, r)),
                        FromProfile = !mine.ContainsKey((f, r)) && Fixed(f, r), Available = mail
                    },
                    _ => new NotificationChoiceDto
                    {
                        Family = f, Route = r, Enabled = destinations.Contains(r) && NotificationRouting.Enabled(f, r, mine, defaults, profiles), Personal = mine.ContainsKey((f, r)),
                        FromProfile = !mine.ContainsKey((f, r)) && Fixed(f, r), Available = destinations.Contains(r)
                    }
                }))
            ]
        };
    }

    public async Task<NotificationChoicesDto> ResetMineAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var before = await GetMineAsync(viewer, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await db.NotificationChoices.Where(c => !c.IsProfile && c.OwnerId == viewer.OwnerId).ExecuteDeleteAsync(ct);
            await db.BellPreferences.Where(p => p.OwnerId == viewer.OwnerId).ExecuteDeleteAsync(ct);
        }

        var after = await GetMineAsync(viewer, ct);
        await audit.LogAsync(viewer.User, AuditActions.AccountUpdate, AuditEntityTypes.User, viewer.OwnerId, new AuditContext
        {
            EntityName = viewer.User.Email, Detail = AuditDetail.Of(nameof(Messages.Notif_Choices_Audit), Describe(before), Describe(after))
        });
        return after;
    }

    public async Task<NotificationChoicesDto> SetMineAsync(BellViewer viewer, IReadOnlyList<NotificationChoiceDto> choices, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(choices);
        Validate(choices, viewer.Allowed);
        var before = await GetMineAsync(viewer, ct);
        var now = time.GetUtcNow();
        try
        {
            await SaveMineAsync(viewer, choices, now, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Two saves at the same time (switches clicked quickly): the other one created the row between my read and my write; read and write again
            // once.
            await SaveMineAsync(viewer, choices, now, ct);
        }

        var after = await GetMineAsync(viewer, ct);
        await audit.LogAsync(viewer.User, AuditActions.AccountUpdate, AuditEntityTypes.User, viewer.OwnerId, new AuditContext
        {
            EntityName = viewer.User.Email, Detail = AuditDetail.Of(nameof(Messages.Notif_Choices_Audit), Describe(before), Describe(after))
        });
        return after;
    }

    public async Task<NotificationChoicesDto> GetProfileAsync(string profile, CancellationToken ct)
    {
        var role = await KnownProfileAsync(profile, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var defaults = await DefaultsAsync(db, ct);
        var set = defaults.GetValueOrDefault(profile) ?? new Dictionary<(BellFamily, NotificationRoute), bool>();
        return new NotificationChoicesDto
        {
            Profile = profile,
            OpenFamilies = BellRules.FamiliesOpenedBy(role.Locked ? FunctionCatalog.All.Select(f => f.Id) : role.Functions),
            Choices =
            [
                .. BellRules.Families.SelectMany(f => _Routes.Select(r => new NotificationChoiceDto
                {
                    Family = f, Route = r, Enabled = set.TryGetValue((f, r), out var on) ? on : NotificationRouting.DefaultOf(r), Personal = set.ContainsKey((f, r)),
                    Available = NotificationRouting.PersonalRoute(r)
                }))
            ]
        };
    }

    public async Task<NotificationChoicesDto> SetProfileAsync(string profile, IReadOnlyList<NotificationChoiceDto> choices, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(choices);
        Validate(choices, null);
        var before = await GetProfileAsync(profile, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await UpsertAsync(db, true, profile, null, choices, time.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
        }

        var after = await GetProfileAsync(profile, ct);
        await audit.LogAsync(user, AuditActions.RoleUpdate, AuditEntityTypes.Role, profile, new AuditContext
        {
            EntityName = profile, Detail = AuditDetail.Of(nameof(Messages.Notif_Choices_Audit), Describe(before), Describe(after))
        });
        return after;
    }

    public async Task<IReadOnlySet<BellFamily>> MutedAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var mine = await PersonalAsync(db, viewer.OwnerId, ct);
        var legacy = await LegacyMutedAsync(db, viewer.OwnerId, ct);
        var byProfile = await DefaultMutedAsync(db, viewer, ct);
        // Family by family (one switch no longer freezes the others): my choice, otherwise the old list, otherwise my profiles, otherwise the
        // preset of the main role.
        return BellRules.Families.Where(f => mine.TryGetValue((f, NotificationRoute.Bell), out var on) ? !on : legacy.Contains(f) || byProfile.Contains(f)).ToHashSet();
    }

    /// <summary>Families turned off by the old bell setting (one list for all families), read as "no" choices.</summary>
    private static async Task<IReadOnlySet<BellFamily>> LegacyMutedAsync(WilcoDbContext db, string ownerId, CancellationToken ct) =>
        BellRules.ParseMuted((await db.BellPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.OwnerId == ownerId, ct))?.Muted);

    /// <summary>
    ///     Families turned off without a setting from the person: the defaults of their profiles, otherwise the preset of their main role.
    /// </summary>
    private static async Task<IReadOnlySet<BellFamily>> DefaultMutedAsync(WilcoDbContext db, BellViewer viewer, CancellationToken ct)
    {
        var preset = BellRules.DefaultMuted(viewer.ClientsFirst, viewer.Allowed);
        var defaults = await DefaultsAsync(db, ct);
        var profiles = viewer.Access?.Profiles ?? [];
        var empty = new Dictionary<(BellFamily, NotificationRoute), bool>();
        return BellRules.Families.Where(f => profiles.Any(p => defaults.GetValueOrDefault(p)?.ContainsKey((f, NotificationRoute.Bell)) == true)
            ? !NotificationRouting.Enabled(f, NotificationRoute.Bell, empty, defaults, profiles)
            : preset.Contains(f)).ToHashSet();
    }

    /// <summary>Saved choices of a person, bell included.</summary>
    internal static async Task<IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>> PersonalAsync(WilcoDbContext db, string ownerId, CancellationToken ct) =>
        (await db.NotificationChoices.AsNoTracking().Where(c => !c.IsProfile && c.OwnerId == ownerId).ToListAsync(ct))
        .ToDictionary(c => (c.Family, c.Route), c => c.Enabled);

    /// <summary>Defaults of all profiles.</summary>
    internal static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>>> DefaultsAsync(WilcoDbContext db,
        CancellationToken ct) =>
        (await db.NotificationChoices.AsNoTracking().Where(c => c.IsProfile).ToListAsync(ct)).GroupBy(c => c.OwnerId, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>)g.ToDictionary(c => (c.Family, c.Route), c => c.Enabled),
            StringComparer.Ordinal);

    private async Task SaveMineAsync(BellViewer viewer, IReadOnlyList<NotificationChoiceDto> choices, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Bell: one line per family like the other channels; the old list loses the families I have just chosen.
        var bell = choices.Where(c => c.Route == NotificationRoute.Bell).Select(c => c.Family).ToHashSet();
        if (bell.Count > 0 && await db.BellPreferences.FindAsync([viewer.OwnerId], ct) is { } row)
        {
            var left = BellRules.ParseMuted(row.Muted).Where(f => !bell.Contains(f)).ToList();
            if (left.Count == 0)
                db.BellPreferences.Remove(row);
            else
                (row.Muted, row.UpdatedAt) = (BellRules.FormatMuted(left), now);
        }

        await UpsertAsync(db, false, viewer.OwnerId, viewer.Email, choices, now, ct);
        await db.SaveChangesAsync(ct);
    }

    private static async Task UpsertAsync(WilcoDbContext db, bool isProfile, string ownerId, string? email, IEnumerable<NotificationChoiceDto> choices,
        DateTimeOffset now, CancellationToken ct)
    {
        // The same box sent twice: the last one wins (the key is unique).
        foreach (var choice in choices.Reverse().DistinctBy(c => (c.Family, c.Route)))
        {
            var row = await db.NotificationChoices.FindAsync([isProfile, ownerId, choice.Family, choice.Route], ct);
            if (row is null)
            {
                row = new NotificationChoiceRow { IsProfile = isProfile, OwnerId = ownerId, Family = choice.Family, Route = choice.Route };
                db.NotificationChoices.Add(row);
            }

            (row.Enabled, row.Email, row.UpdatedAt) = (choice.Enabled, email, now);
        }
    }

    /// <summary>A known channel; a family closed by the person's rights: refused.</summary>
    private static void Validate(IReadOnlyList<NotificationChoiceDto> choices, IReadOnlySet<BellFamily>? allowed)
    {
        if (choices.Any(c => !Enum.IsDefined(c.Family) || !Enum.IsDefined(c.Route) || !NotificationRouting.PersonalRoute(c.Route)))
            throw ApiException.Validation(Messages.Notif_Choices_RouteRefused);
        if (allowed is not null && choices.Any(c => !allowed.Contains(c.Family)))
            throw ApiException.Validation(Messages.Notif_Choices_FamilyRefused);
    }

    private async Task<RoleDto> KnownProfileAsync(string profile, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(profile) || (await rights.GetRolesAsync(ct)).FirstOrDefault(r => r.Id == profile) is not { } role
            ? throw ApiException.NotFound(Messages.Notif_Choices_ProfileUnknown)
            : role;

    /// <summary>"Nodes : cloche, mail ; Backups : —": what is checked, for the audit (before → after).</summary>
    private static string Describe(NotificationChoicesDto dto) => string.Join(Words.Semicolon, dto.Choices.GroupBy(c => c.Family)
        .Select(g => $"{g.Key} : {On(g)}"));

    private static string On(IEnumerable<NotificationChoiceDto> choices) =>
        string.Join(", ", choices.Where(c => c.Enabled).Select(c => c.Route.ToString().ToLowerInvariant())) is { Length: > 0 } on ? on : "—";
}

internal sealed class BellPosts(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IIntegrationStore integrations,
    ISettingsService settings,
    IServiceProvider services,
    TimeProvider time,
    ILogger<BellPosts> logger) : IBellPosts
{
    /// <summary>Mails sent from here to whoever chose them: already in the bell, they do not add a second line to it.</summary>
    private static readonly AsyncLocal<bool> _Quiet = new();

    /// <summary>Current send that keeps no line (mail of a notification already kept).</summary>
    internal static bool Quiet => _Quiet.Value;

    /// <summary>Day (UTC) of a direct send: the same mail sent again another day rings again.</summary>
    internal string Today => time.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task PostEventAsync(NotificationOccurrence occurrence, BellPostKind kind = BellPostKind.New, bool itMailed = true)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        if (NotificationRouting.FamilyOfEvent(occurrence.EventId) is not { } family)
            return;
        try
        {
            if (occurrence.EventId == NotificationCatalog.RightsRequestExpired)
            {
                await PostToRequesterAsync(occurrence, family, kind);
                return;
            }

            var (scope, scopeId) = await ScopeAsync(family, occurrence);
            await PostAsync(new BellPostDraft(family, occurrence.EventId, occurrence.Key, scope, scopeId,
                () => (occurrence.Title.ToString(), occurrence.Datacenter.Length > 0 ? occurrence.Datacenter : null), occurrence.Link, Tone(occurrence.EventId),
                () => NotificationEvents.Texts(occurrence), itMailed),
                NotificationRouting.ShownElsewhere(occurrence.EventId) || kind == BellPostKind.Recovered, kind == BellPostKind.New);
            await PostToOwnerAsync(occurrence, family, kind);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cloche : notification {Event} ({Subject}) non gardée", occurrence.EventId, occurrence.Subject);
        }
    }

    /// <summary>
    ///     Expired rights request: only the admin who made it (<paramref name="occurrence" />.Subject: the request identifier), never the other
    ///     admins.
    /// </summary>
    private async Task PostToRequesterAsync(NotificationOccurrence occurrence, BellFamily family, BellPostKind kind)
    {
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var requesterId = await db.AdminRevocations.AsNoTracking().Where(r => r.Id == occurrence.Subject).Select(r => r.RequestedById).FirstOrDefaultAsync();
        if (string.IsNullOrEmpty(requesterId))
            return;
        await PostAsync(new BellPostDraft(family, occurrence.EventId, occurrence.Key, BellPostScope.User, requesterId,
            () => (occurrence.Title.ToString(), null), occurrence.Link, Tone(occurrence.EventId), () => NotificationEvents.Texts(occurrence)), false, kind == BellPostKind.New);
    }

    /// <summary>
    ///     Expiration of a lab environment: the approvers receive it through their right, the person who created it too, at their
    ///     address (bell and their chosen channels), even without the approval right.
    /// </summary>
    private async Task PostToOwnerAsync(NotificationOccurrence occurrence, BellFamily family, BellPostKind kind)
    {
        if (occurrence.EventId != NotificationCatalog.LaboExpiring || occurrence.Subject is null)
            return;
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var ownerId = await db.LaboEnvironments.AsNoTracking().Where(e => e.Id == occurrence.Subject).Select(e => e.OwnerId).FirstOrDefaultAsync();
        if (string.IsNullOrEmpty(ownerId))
            return;
        await PostAsync(new BellPostDraft(family, occurrence.EventId, occurrence.Key, BellPostScope.User, ownerId,
            () => (occurrence.Title.ToString(), occurrence.Datacenter.Length > 0 ? occurrence.Datacenter : null), occurrence.Link, Tone(occurrence.EventId),
            () => NotificationEvents.Texts(occurrence), MailedDirectly: true), kind == BellPostKind.Recovered, kind == BellPostKind.New);
    }

    /// <summary>
    ///     Direct send (mail to a person, request to administrators, report mail); <paramref name="shownElsewhere" />: only the mail to whoever
    ///     chose it,
    ///     the bell already shows it; <paramref name="again" />: new occurrence of the same object, its line is updated and rings again.
    ///     <b>Never throws</b>.
    /// </summary>
    internal async Task PostAsync(BellPostDraft draft, bool shownElsewhere = false, bool again = false)
    {
        if (Quiet)
            return;
        try
        {
            if (!shownElsewhere && !await KeepAsync(draft, again))
                return;
            if (draft.Mail is { } mail)
                await ChosenAsync(draft, mail);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cloche : notification {Kind} non gardée", draft.Kind);
        }
    }

    public async Task<IReadOnlyList<BellItemDto>> ForAsync(BellViewer viewer, IReadOnlySet<BellFamily> families, DateTimeOffset since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(families);
        if (families.Count == 0)
            return [];
        await using var db = await contexts.CreateDbContextAsync(ct);
        var wanted = families.ToList();
        // The 500 most recent lines that their rights cover, not the 500 most recent then the filter (an account limited to
        // one datacenter saw nothing anymore behind 500 lines of other objects).
        var rows = new List<BellPostRow>();
        await foreach (var row in db.BellPosts.AsNoTracking().Where(p => wanted.Contains(p.Family) && p.At >= since).OrderByDescending(p => p.At).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!NotificationRouting.Covers(row.Scope, row.ScopeId, viewer.Access, viewer.Email))
                continue;
            rows.Add(row);
            if (rows.Count == 500)
                break;
        }
        // "If I ignore them, they must no longer be counted": the kept notification of an ignored Health alert is hidden right away (and comes back
        // on "Re-enable"), without waiting for the engine round or the days of the read ones.
        if (rows.Count > 0 && await IgnoredKeysAsync(ct) is { Count: > 0 } ignored)
            rows = [.. rows.Where(r => !ignored.Contains(r.Key))];
        var language = Languages.Normalize(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? Languages.French;
        return
        [
            .. rows.Select(r =>
            {
                var (title, detail) = TextIn(r.Texts, language);
                return new BellItemDto
                {
                    Key = r.Key, Family = r.Family, Title = title, Detail = detail, Link = r.Link, Icon = Icon(r.Family), Tone = r.Tone, At = r.At
                };
            }).DistinctBy(i => (i.Family, i.Title, i.Link))
        ];
    }

    /// <summary>
    ///     Keys of the lines kept by the engine for the Health findings ignored today (same key and audience as <see cref="PostEventAsync" />).
    /// </summary>
    private async Task<HashSet<string>> IgnoredKeysAsync(CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (services.GetService<IHealthService>() is not { } health)
            return keys;
        try
        {
            foreach (var finding in await health.IgnoredFindingsAsync(ct))
            {
                if (finding.Check is not { } check || NotificationCatalog.OfHealthCheck(check) is not { } def || NotificationRouting.FamilyOfEvent(def.Id) is not { } family)
                    continue;
                var occurrence = new NotificationOccurrence(def.Id, finding.DatacenterName ?? "", NotificationEngineRules.FindingSubject(check, finding.Subject), null,
                    new LocalText(() => finding.Title), finding.Link);
                var (scope, scopeId) = await ScopeAsync(family, occurrence);
                keys.Add(NotificationRouting.Key(family, def.Id, occurrence.Key, scope.ToString(), scopeId));
            }
        }
        // Health unreadable: the bell keeps its lines (nothing is hidden wrongly), it does not go down with it.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Cloche : alertes ignorées de la Santé illisibles, lignes gardées");
        }

        return keys;
    }

    /// <summary>
    ///     Keeps the line; false if it is already kept and the send is not a new occurrence (no duplicate, no second mail). Seen again
    ///     after the duration of the read ones, or new occurrence of the same object: it rings again.
    /// </summary>
    private async Task<bool> KeepAsync(BellPostDraft draft, bool again)
    {
        var texts = new Dictionary<string, string?[]>(StringComparer.Ordinal);
        foreach (var language in Languages.All)
        {
            using var _ = new LanguageScope(language);
            var (title, detail) = draft.Compose();
            texts[language] = [Bound(NotificationFormat.SingleLine(title), 300), detail is null ? null : Bound(detail, 300)];
        }

        var key = NotificationRouting.Key(draft.Family, draft.Kind, draft.Identity, draft.Scope.ToString(), draft.ScopeId);
        var now = time.GetUtcNow();
        var keep = now.AddDays(-Math.Max(1, settings.GetInteger(NotificationsSettings.BellReadDays)));
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        await db.BellPosts.Where(p => p.At < keep).ExecuteDeleteAsync();
        if (await db.BellPosts.FirstOrDefaultAsync(p => p.Key == key) is { } existing)
        {
            if (!again)
                return false;
            // New occurrence of the same object (emergency sign-in, maintenance finished after a wait, problem back): the line
            // says the latest, at its date, and rings again for everyone.
            (existing.Texts, existing.Tone, existing.At) = (JsonSerializer.Serialize(texts), draft.Tone, now);
            if (draft.Link is { Length: > 0 } fresh && fresh.StartsWith('/'))
                existing.Link = Bound(fresh, 1000);
            await db.BellReads.Where(r => r.Key == key).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
            return true;
        }
        // Back after the duration of the read ones (line deleted above): its old readings do not hide it.
        await db.BellReads.Where(r => r.Key == key).ExecuteDeleteAsync();
        db.BellPosts.Add(new BellPostRow
        {
            Key = key, Family = draft.Family, Kind = Bound(draft.Kind, 60), Scope = draft.Scope, ScopeId = Bound(draft.ScopeId, 320),
            Texts = JsonSerializer.Serialize(texts), Link = Bound(draft.Link is { Length: > 0 } link && link.StartsWith('/') ? link : "/", 1000),
            Tone = draft.Tone, At = now
        });
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex)
        {
            // Two sends at the same moment (mail and Teams of the same reminder): the line is already kept.
            logger.LogDebug(ex, "Cloche : notification déjà gardée");
            return false;
        }
    }

    /// <summary>
    ///     Send to the people who chose a channel for this family (their choice, otherwise a profile) and whose rights cover it: the mail (never
    ///     twice
    ///     to an address of the mail server recipients when the common mail went to them), their Teams and their webhook (only if they have set
    ///     their destination).
    ///     A notification written to a person by a direct mail (<see cref="BellPostScope.Person" />, <see cref="BellPostDraft.MailedDirectly" />)
    ///     is not mailed again.
    /// </summary>
    private async Task ChosenAsync(BellPostDraft draft, Func<NotificationText> mail)
    {
        var route = new[] { NotificationRoute.Mail, NotificationRoute.Teams, NotificationRoute.Webhook };
        IReadOnlyDictionary<string, IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>> defaults;
        HashSet<(string Owner, NotificationRoute Route)> chosen;
        await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
        {
            defaults = await NotificationChoices.DefaultsAsync(db, CancellationToken.None);
            chosen = (await db.NotificationChoices.AsNoTracking().Where(c => !c.IsProfile && c.Family == draft.Family && c.Route != NotificationRoute.Bell && c.Enabled)
                .Select(c => new { c.OwnerId, c.Route }).ToListAsync()).Select(c => (c.OwnerId, c.Route)).ToHashSet();
        }

        var routes = route.Where(r => chosen.Any(c => c.Route == r) || defaults.Values.Any(d => d.TryGetValue((draft.Family, r), out var on) && on)).ToList();
        if (routes.Count == 0)
            return;
        var smtp = routes.Contains(NotificationRoute.Mail) && NotificationRouting.ChosenMail(draft.Scope, draft.MailedDirectly) ? await integrations.GetAsync(IntegrationType.Smtp, CancellationToken.None) : null;
        var it = smtp?.Options.ItRecipients.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var targets = services.GetRequiredService<IPersonalTargets>();
        var withDestination = new Dictionary<NotificationRoute, IReadOnlySet<string>>();
        foreach (var r in routes.Where(r => r != NotificationRoute.Mail))
            withDestination[r] = await targets.OwnersAsync(r, CancellationToken.None);
        var people = await services.GetRequiredService<AdminAlertService>().PeopleAsync(CancellationToken.None);
        var notifications = services.GetRequiredService<INotificationService>();
        var channels = services.GetRequiredService<PersonalChannels>();
        await using var db2 = await contexts.CreateDbContextAsync(CancellationToken.None);
        // Local account with a never verified address (My account greys out its mail): nothing goes there, as the screen says.
        var unverified = routes.Contains(NotificationRoute.Mail)
            ? (await db2.Users.AsNoTracking().Where(u => u.EmailVerifiedAt == null).Select(u => u.Id).ToListAsync()).Select(id => AccountRules.LocalPrefix + id)
            .ToHashSet(StringComparer.Ordinal)
            : [];
        foreach (var (person, access) in people)
        {
            if (!NotificationRouting.Covers(draft.Scope, draft.ScopeId, access, person.Email))
                continue;
            var mine = await NotificationChoices.PersonalAsync(db2, person.PrincipalId, CancellationToken.None);
            foreach (var r in routes)
            {
                if (!NotificationRouting.Enabled(draft.Family, r, mine, defaults, access.Profiles))
                    continue;
                if (r == NotificationRoute.Mail)
                {
                    if (smtp is not { IsReady: true } || person.Email is not { Length: > 0 } email || unverified.Contains(person.PrincipalId)
                        || (draft.ItMailed && it.Contains(email)))
                        continue;
                    _Quiet.Value = true;
                    try
                    {
                        await notifications.SendToUserAsync(email, mail, draft.Link is null ? null : new NotificationLink(draft.Kind, null, draft.Link), AppUser.System);
                    }
                    finally
                    {
                        _Quiet.Value = false;
                    }
                }
                else if (withDestination[r].Contains(person.PrincipalId))
                    await channels.SendAsync(r, person.PrincipalId, person.Name, draft.Kind, mail, draft.Link is null ? null : new NotificationLink(draft.Kind, null, draft.Link),
                        AppUser.System);
            }
        }
    }

    /// <summary>
    ///     Audience of an event: the datacenter (if it has one) for infrastructure, backups and operations; the client; otherwise a capability.
    /// </summary>
    private async Task<(BellPostScope, string)> ScopeAsync(BellFamily family, NotificationOccurrence occurrence)
    {
        if (family is BellFamily.Nodes or BellFamily.Backups or BellFamily.Operations && occurrence.Datacenter.Length > 0
            && (await datacenters.GetAllAsync(CancellationToken.None)).FirstOrDefault(d => d.Name == occurrence.Datacenter) is { } dc)
            return (BellPostScope.Datacenter, dc.Id);
        if (family == BellFamily.Clients && occurrence.Subject is { Length: > 0 } code)
            return (BellPostScope.Client, code);
        return (BellPostScope.Capability, NotificationRouting.CapabilityOf(family));
    }

    private static BellTone Tone(string eventId) => eventId switch
    {
        NotificationCatalog.BackupFailed or NotificationCatalog.BackupMissed or NotificationCatalog.QuorumLost or NotificationCatalog.HaError
            or NotificationCatalog.StorageUnreachable or NotificationCatalog.TaskFailed or NotificationCatalog.DockerFailing
            or NotificationCatalog.LocalLoginBlocked or NotificationCatalog.BreakGlassLogin => BellTone.Danger,
        NotificationCatalog.BackupEach or NotificationCatalog.Maintenance or NotificationCatalog.UpdatesPending or NotificationCatalog.ApiToken => BellTone.Info,
        _ => BellTone.Warning
    };

    private static string Icon(BellFamily family) => family switch
    {
        BellFamily.Backups => "bi-archive",
        BellFamily.Operations => "bi-gear",
        BellFamily.Labo => "bi-eyedropper",
        BellFamily.Admin => "bi-shield-check",
        BellFamily.Clients => "bi-buildings",
        BellFamily.Tasks => "bi-envelope",
        _ => "bi-hdd-network"
    };

    private static (string Title, string? Detail) TextIn(string json, string language)
    {
        try
        {
            var texts = JsonSerializer.Deserialize<Dictionary<string, string?[]>>(json) ?? [];
            var pair = texts.GetValueOrDefault(language) ?? texts.Values.FirstOrDefault() ?? [];
            return (pair.ElementAtOrDefault(0) ?? "", pair.ElementAtOrDefault(1));
        }
        catch (JsonException)
        {
            return ("", null);
        }
    }

    private static string Bound(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
}
