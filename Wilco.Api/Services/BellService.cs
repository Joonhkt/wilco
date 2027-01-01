using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>
///     Who is looking at the bell: identifier (that of the person seen under "View as"), address, families their permissions open, Move
///     reminders (inventory reading), visible connections, effective permissions (clients) and signed-in person.
///     <paramref name="OwnSession" />: the person reads their own bell in session (neither API/MCP key nor "View as"): only they see the arming codes.
/// </summary>
public sealed record BellViewer(
    string OwnerId,
    string? Email,
    IReadOnlySet<BellFamily> Allowed,
    bool Reminders,
    ConnectivityViewer Connectivity,
    EffectiveAccessDto? Access,
    AppUser User,
    bool ClientsFirst = false,
    bool OwnSession = true);

/// <summary>Header bell: the person's lines, read or not, and the families they follow.</summary>
public interface IBellService
{
    /// <summary>The person's panel: new then read, families, unreadable sources.</summary>
    Task<BellDto> GetAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>The person's families (open, followed), without reading the sources: My account.</summary>
    Task<IReadOnlyList<BellFamilyDto>> GetFamiliesAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>Marks these lines as read (recognized keys only); those already read keep their date.</summary>
    Task MarkReadAsync(string ownerId, IReadOnlyList<string> keys, CancellationToken ct);

    /// <summary>"Mark all read": the new ones of the chosen filter (null: all); returns the updated panel.</summary>
    Task<BellDto> MarkAllReadAsync(BellViewer viewer, BellFamily? family, CancellationToken ct);

    /// <summary>My account › Notifications: the families the person has turned off.</summary>
    Task<IReadOnlyList<BellFamilyDto>> SetMutedAsync(BellViewer viewer, IReadOnlyList<BellFamily> muted, CancellationToken ct);
}

/// <summary>
///     Reads each source open to the person (a failed source leaves a note and keeps its read marks), then their read marks and their
///     turned-off families, forgets the read marks of objects that are gone (<see cref="BellRules.StaleReads" />) and builds the panel.
///     No reading waits for the network: slow sources (client alerts, which read Proxmox, Semaphore and Uptime Kuma; Move
///     reminders, which read the inventory) are served from their last reading, read again in the background when older than the configured
///     interval; without a first reading, the bell shows with the rest and says that a source is being prepared.
/// </summary>
internal sealed class BellService(
    IDbContextFactory<WilcoDbContext> contexts,
    IClientsService clients,
    IJobRepository jobs,
    ITaskTracker tracker,
    IRelocationService relocations,
    IRightsService rights,
    IVulnerabilityService vulnerabilities,
    IConnectivityService connectivity,
    ISignInMethodStore signIn,
    ISettingsService settings,
    TimeProvider time,
    ILogger<BellService> logger,
    IAccessContext? access = null,
    ILogAlertService? logAlerts = null,
    IDbContextFactory<AuditDbContext>? audits = null,
    BellNotices? notices = null,
    INotificationChoices? choices = null,
    IBellPosts? posts = null,
    IMaintenanceViews? views = null) : IBellService
{
    /// <summary>Readings kept for a person who has not come back since: forgotten (memory stays bounded to active people).</summary>
    private static readonly TimeSpan _Forget = TimeSpan.FromHours(1);

    /// <summary>
    ///     Vulnerabilities of each view (without this, the bell would wait on every page for the vulnerabilities report recomputed every
    ///     time): served at once, read again in the background when older than the configured interval; only the first opening waits.
    /// </summary>
    private readonly Prefetch.ViewSnapshot<IReadOnlyList<BellItemDto>> _Vulnerabilities = new(time);

    /// <summary>At most this many keys per call ("Mark all read" of a long list included).</summary>
    private const int MaxKeys = 500;

    private const int MaxKeyLength = 400;

    private readonly ConcurrentDictionary<string, SlowSource> _Slow = new(StringComparer.Ordinal);

    public async Task<BellDto> GetAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var now = time.GetUtcNow();
        var readDays = (int)settings.GetInteger(NotificationsSettings.BellReadDays);
        var muted = await MutedAsync(viewer, ct);
        var since = now.AddDays(-readDays);
        _Vulnerabilities.Prune(now - _Forget);
        // The families are read at the same time (each with its database, its source), no longer one after the other.
        var families = BellRules.Families.Where(f => viewer.Allowed.Contains(f) && !muted.Contains(f)).ToList();
        var results = await Task.WhenAll(families.Select(family => ReadFamilyAsync(family, viewer, muted, readDays, since, ct)));
        var items = new List<BellItemDto>();
        var notes = new List<string>();
        var read = new HashSet<BellFamily>();
        var broken = new HashSet<BellFamily>();
        var pending = false;
        foreach (var (family, (familyItems, ready, failed)) in families.Zip(results))
        {
            if (failed)
            {
                broken.Add(family);
                notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Bell_SourceFailed, FamilyName(family)));
                continue;
            }

            items.AddRange(familyItems);
            // A half-read family does not count as read: its already read lines are not forgotten for all that.
            if (ready)
                read.Add(family);
            else
                pending = true;
        }

        // Pending access requests: in the bell of every admin even if they turned off the Admin family (My account, default of their role).
        if (viewer.Allowed.Contains(BellFamily.Admin) && muted.Contains(BellFamily.Admin))
            items.AddRange(BellRules.FromRevocations(await rights.GetAdminRevocationsAsync(viewer.User, ct)).Where(BellRules.Pinned));

        // Every notification in the bell too: those kept at sending, that the person's permissions cover; never a second line
        // for an object a source already shows (same link in the same family).
        if (posts is not null)
        {
            var shown = items.Select(i => (i.Family, i.Link)).ToHashSet();
            items.AddRange((await posts.ForAsync(viewer, families.Where(f => !broken.Contains(f)).ToHashSet(), since, ct)).Where(p => !shown.Contains((p.Family, p.Link))));
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var reads = await db.BellReads.AsNoTracking().Where(r => r.OwnerId == viewer.OwnerId).ToListAsync(ct);
        var stale = BellRules.StaleReads(reads.Select(r => (r.Key, r.Family, r.ReadAt)), items.Select(i => i.Key), read, readDays, now);
        if (stale.Count > 0)
            await db.BellReads.Where(r => r.OwnerId == viewer.OwnerId && stale.Contains(r.Key)).ExecuteDeleteAsync(ct);

        return BellRules.Build(items, reads.Where(r => !stale.Contains(r.Key)).ToDictionary(r => r.Key, r => r.ReadAt, StringComparer.Ordinal),
            viewer.Allowed, muted, readDays, now, notes) with
        {
            Pending = pending
        };
    }

    public async Task<IReadOnlyList<BellFamilyDto>> GetFamiliesAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var muted = await MutedAsync(viewer, ct);
        return BellRules.Build([], new Dictionary<string, DateTimeOffset>(), viewer.Allowed, muted, 1, time.GetUtcNow()).Families;
    }

    public async Task MarkReadAsync(string ownerId, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var wanted = keys.Where(k => k.Length is > 0 and <= MaxKeyLength).Select(k => (Key: k, Family: BellRules.FamilyOf(k)))
            .Where(k => k.Family is not null).DistinctBy(k => k.Key, StringComparer.Ordinal).Take(MaxKeys).ToList();
        if (wanted.Count == 0)
            return;

        await using var db = await contexts.CreateDbContextAsync(ct);
        var names = wanted.Select(k => k.Key).ToList();
        var known = (await db.BellReads.AsNoTracking().Where(r => r.OwnerId == ownerId && names.Contains(r.Key)).Select(r => r.Key).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var now = time.GetUtcNow();
        db.BellReads.AddRange(wanted.Where(k => !known.Contains(k.Key))
            .Select(k => new BellReadRow { OwnerId = ownerId, Key = k.Key, Family = k.Family!.Value, ReadAt = now }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Two devices of the same person at the same moment: the line is already read, that is what matters.
            logger.LogDebug(ex, "Cloche : lecture déjà enregistrée");
        }
    }

    public async Task<BellDto> MarkAllReadAsync(BellViewer viewer, BellFamily? family, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var bell = await GetAsync(viewer, ct);
        var keys = BellRules.UnreadKeys(bell, family);
        if (keys.Count == 0)
            return bell;
        // Chosen by Claude: in batches of MaxKeys until the end, rather than silently leaving some out beyond 500.
        foreach (var batch in keys.Chunk(MaxKeys))
            await MarkReadAsync(viewer.OwnerId, batch, ct);
        return await GetAsync(viewer, ct);
    }

    public async Task<IReadOnlyList<BellFamilyDto>> SetMutedAsync(BellViewer viewer, IReadOnlyList<BellFamily> muted, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(muted);
        // The bell is chosen family by family, like My account (otherwise the old list froze all the families).
        if (choices is not null)
        {
            await choices.SetMineAsync(viewer, [.. viewer.Allowed.Select(f => new NotificationChoiceDto { Family = f, Route = NotificationRoute.Bell, Enabled = !muted.Contains(f) })], ct);
            return await GetFamiliesAsync(viewer, ct);
        }

        var text = BellRules.FormatMuted(muted.Where(Enum.IsDefined));
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.BellPreferences.FindAsync([viewer.OwnerId], ct);
            if (row is null)
            {
                row = new BellPreferenceRow { OwnerId = viewer.OwnerId };
                db.BellPreferences.Add(row);
            }

            row.Muted = text;
            row.UpdatedAt = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        return await GetFamiliesAsync(viewer, ct);
    }

    /// <summary>A family: its lines, whether it is fully read, or unreadable (noted, the others remain); measured when it is slow.</summary>
    private async Task<(IReadOnlyList<BellItemDto> Items, bool Ready, bool Failed)> ReadFamilyAsync(BellFamily family, BellViewer viewer,
        IReadOnlySet<BellFamily> muted, int readDays, DateTimeOffset since, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (family == BellFamily.Vulnerabilities)
            {
                var culture = CultureInfo.CurrentUICulture;
                var interval = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.BellSnapshotSeconds)));
                // Kept per person AND per everything that changes their lines (permissions, families, language…): never served to another view.
                return (await _Vulnerabilities.GetAsync(viewer.OwnerId, BellViewKey.Of(viewer, muted, readDays, culture.Name),
                    token => ReadVulnerabilitiesAsync(viewer, culture, token), interval, false, ct), true, false);
            }

            var (items, ready) = await ReadAsync(family, viewer, since, BellViewKey.OfAccess(viewer, CultureInfo.CurrentUICulture.Name), ct);
            return (items, ready, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cloche : source {Family} illisible", family);
            return ([], false, true);
        }
        finally
        {
            // Measure in production: which family is costly, without a profiler.
            if (clock.ElapsedMilliseconds >= 500)
                logger.LogInformation("Cloche : famille {Family} lue en {Milliseconds} ms", family, clock.ElapsedMilliseconds);
        }
    }

    /// <summary>
    ///     Vulnerabilities visible to the person, with their permissions and language set within the reading itself: read again in the background,
    ///     outside their request, it never sees more than what the person sees.
    /// </summary>
    private async Task<IReadOnlyList<BellItemDto>> ReadVulnerabilitiesAsync(BellViewer viewer, CultureInfo culture, CancellationToken ct)
    {
        (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, culture);
        // Without computed permissions: no scope (never "all", which a background process outside a request sees).
        using var person = access?.As(viewer.Access ?? new EffectiveAccessDto { PrincipalId = viewer.OwnerId });
        var report = await vulnerabilities.GetReportAsync(ct);
        return [.. BellRules.FromVulnerabilities(report.Software), .. BellRules.FromFixes(report.FixesAppeared)];
    }

    private async Task<IReadOnlySet<BellFamily>> MutedAsync(BellViewer viewer, CancellationToken ct)
    {
        if (choices is not null)
            return await choices.MutedAsync(viewer, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.BellPreferences.AsNoTracking().FirstOrDefaultAsync(p => p.OwnerId == viewer.OwnerId, ct);
        // Nothing set in My account: the preset of the main role; a saved setting always wins.
        return row is null ? BellRules.DefaultMuted(viewer.ClientsFirst, viewer.Allowed) : BellRules.ParseMuted(row.Muted);
    }

    /// <summary>
    ///     Mask of their own jobs and tasks per datacenter (nodes outside their scope and their addresses), nothing without a service;
    ///     null: inventory unreadable, the line is not shown rather than one node too many.
    /// </summary>
    private async Task<Dictionary<string, GuestMask?>> OwnMasksAsync(BellViewer viewer, IEnumerable<string> datacenterIds, CancellationToken ct,
        IReadOnlySet<int>? mine = null)
    {
        var masks = new Dictionary<string, GuestMask?>(StringComparer.Ordinal);
        foreach (var id in datacenterIds.Distinct(StringComparer.Ordinal))
            masks[id] = views is null ? GuestMask.None : await views.OwnTextMaskAsync(id, viewer.Access?.Grants, mine, ct);
        return masks;
    }

    private static List<JobSummaryDto> OwnJobs(IEnumerable<JobSummaryDto> jobs, Dictionary<string, GuestMask?> masks) =>
    [
        .. jobs.Where(j => masks[j.DatacenterId] is not null)
            .Select(j => masks[j.DatacenterId] is { IsEmpty: false } mask ? j with { Title = mask.Text(j.Title), TitleTexts = mask.Texts(j.TitleTexts) } : j)
    ];

    private async Task<List<TaskDto>> OwnTasksAsync(BellViewer viewer, IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        var mine = tasks.Select(t => int.TryParse(t.TargetId, CultureInfo.InvariantCulture, out var vmId) ? vmId : 0).Where(v => v > 0).ToHashSet();
        var masks = await OwnMasksAsync(viewer, tasks.Select(t => t.DatacenterId), ct, mine);
        return
        [
            .. tasks.Where(t => masks[t.DatacenterId] is not null).Select(t => masks[t.DatacenterId] is { IsEmpty: false } mask
                ? t with { TargetName = mask.TextOrNull(t.TargetName), Description = mask.TextOrNull(t.Description), BulkTitle = mask.TextOrNull(t.BulkTitle) }
                : t)
        ];
    }

    /// <summary>
    ///     The lines of a family, and whether it is fully read (a slow source without a first reading: no). <paramref name="viewKey" />: what changes
    ///     a person's slow reading (<see cref="BellViewKey.OfAccess" />, without turned-off families or days of read lines); a slow source is kept per view, never shared between a person's session and their limited key or a "View as".
    /// </summary>
    private async Task<(IReadOnlyList<BellItemDto> Items, bool Ready)> ReadAsync(BellFamily family, BellViewer viewer, DateTimeOffset since, string viewKey,
        CancellationToken ct)
    {
        var culture = CultureInfo.CurrentUICulture;
        switch (family)
        {
            case BellFamily.Clients when viewer.Access is { } access:
                return Slow($"clients|{viewKey}", async token =>
                {
                    // Background reading, outside their request: in the view's language, like the vulnerabilities.
                    (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, culture);
                    return BellRules.FromClientAlerts((await clients.GetAlertsAsync(access, false, token)).Items);
                });
            case BellFamily.Tasks:
            {
                var page = await jobs.SearchAsync(new JobQuery
                {
                    States = [JobState.Error, JobState.Warning, JobState.Interrupted], From = since, PageSize = JobQuery.MaxPageSize,
                    Scope = new JobScope { RequestedById = viewer.OwnerId }
                }, ct);
                // Jobs waiting for my action: without a date bound, as long as they wait.
                var waiting = await jobs.SearchAsync(new JobQuery
                {
                    States = [JobState.Waiting], PageSize = JobQuery.MaxPageSize, Scope = new JobScope { RequestedById = viewer.OwnerId }
                }, ct);
                var mine = tracker.GetRecent().Where(t => t.RequestedById == viewer.OwnerId
                                                          || (t.RequestedById is null && viewer.Email is { } email
                                                              && string.Equals(t.RequestedBy, email, StringComparison.OrdinalIgnoreCase)));
                var masks = await OwnMasksAsync(viewer, [.. page.Items.Select(j => j.DatacenterId), .. waiting.Items.Select(j => j.DatacenterId)], ct);
                var items = BellRules.FromWaitingJobs(OwnJobs(waiting.Items, masks)).Concat(BellRules.FromJobs(OwnJobs(page.Items, masks), since))
                    .Concat(BellRules.FromTasks(await OwnTasksAsync(viewer, [.. mine], ct), since))
                    .Concat(BellRules.FromScheduleGuests(await ScheduleGuestsAsync(viewer.OwnerId, since, ct)))
                    .Concat(BellRules.FromScheduleKeys(await ScheduleKeysAsync(viewer.OwnerId, since, ct)))
                    .Concat(BellRules.FromScheduleSignatures(await ScheduleSignaturesAsync(viewer.OwnerId, ct), time.GetUtcNow()))
                    // Arming codes of the MCP client: never read by a key (the model would see them) nor under "View as".
                    .Concat(viewer.OwnSession && notices is not null ? notices.For(viewer.OwnerId) : []);
                if (!viewer.Reminders)
                    return ([.. items], true);
                var (reminders, ready) = Slow($"reminders|{viewKey}", async token =>
                {
                    (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, culture);
                    return BellRules.FromReminders(await relocations.RemindersAsync(viewer.User, token), time.GetUtcNow());
                });
                return ([.. items, .. reminders], ready);
            }
            case BellFamily.Admin:
            {
                // Requests first, read separately: another unreadable source of the family (suppliers, log) does not take them down with it.
                var requests = BellRules.FromRevocations(await rights.GetAdminRevocationsAsync(viewer.User, ct));
                try
                {
                    return ([.. requests, .. BellRules.FromSecrets((await signIn.GetAsync(ct)).Providers), .. BellRules.FromAdminGrants(await AdminGrantsAsync(since, ct)),
                        .. BellRules.FromScriptsAuto(await ScriptsAutoAsync(since, ct)), .. BellRules.FromAuthorGone(await AuthorGoneAsync(since, ct))], true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Cloche : famille Admin lue en partie (demandes seulement)");
                    return (requests, false);
                }
            }
            case BellFamily.Nodes:
            {
                var items = BellRules.FromConnectivity(await connectivity.GetAsync(viewer.Connectivity, ct));
                // Pattern alerts of the Logs: each trigger, with "See the lines".
                if (logAlerts is null)
                    return (items, true);
                var fired = (await logAlerts.RecentAsync(since, ct)).Select(f => BellRules.FromLogAlert(f.Number, f.Pattern, f.Sources, f.At, f.Severity == LogAlertSeverity.Critical,
                    LogAlertService.Link(f.Number)));
                return ([.. items, .. fired], true);
            }
            default:
                return ([], true);
        }
    }

    /// <summary>New administrators: the admin roles received within the duration of read lines, read from the audit (50 at most).</summary>
    private async Task<IReadOnlyList<AdminGrantedLine>> AdminGrantsAsync(DateTimeOffset since, CancellationToken ct)
    {
        // The log is read with the audit account (read view), never with the application's.
        if (audits is null)
            return [];
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.AdminGranted && a.Success && a.Timestamp >= since)
            .OrderByDescending(a => a.Timestamp).Take(50).Select(a => new { a.Id, a.EntityId, a.EntityName, a.Details, a.DetailParts, a.Timestamp })
            .ToListAsync(ct);
        return [.. rows.Select(r => new AdminGrantedLine(r.Id.ToString(CultureInfo.InvariantCulture), r.EntityId, r.EntityName ?? r.EntityId,
            Entities.Localization.AuditDetail.Display(r.Details, r.DetailParts), r.Timestamp))];
    }

    /// <summary>Summaries of the script update at startup within the duration of read lines, read from the audit (10 at most).</summary>
    private async Task<IReadOnlyList<ScriptsAutoLine>> ScriptsAutoAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (audits is null)
            return [];
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.Action == AuditActions.NodeSshScriptAuto && a.EntityType == AuditEntityTypes.Setting && a.Timestamp >= since)
            .OrderByDescending(a => a.Timestamp).Take(10).Select(a => new { a.Id, a.Success, a.Details, a.DetailParts, a.Timestamp })
            .ToListAsync(ct);
        return [.. rows.Select(r => new ScriptsAutoLine(r.Id.ToString(CultureInfo.InvariantCulture),
            Entities.Localization.AuditDetail.Display(r.Details, r.DetailParts) ?? "", r.Success, r.Timestamp))];
    }

    /// <summary>Schedules that wait, their author gone, read from the audit (50 at most).</summary>
    private async Task<IReadOnlyList<ScheduleGuestLine>> AuthorGoneAsync(DateTimeOffset since, CancellationToken ct)
    {
        if (audits is null)
            return [];
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking().Where(a => a.Action == AuditActions.ActionSchedulePause && a.Origin == AuditOrigins.System && a.Success
                                                               && a.Timestamp >= since && a.DetailParts != null && a.DetailParts.Contains(BellRules.ScheduleAuthorGoneKey))
            .OrderByDescending(a => a.Timestamp).Take(50).Select(a => new { a.Id, a.DatacenterName, a.Details, a.DetailParts, a.Timestamp }).ToListAsync(ct);
        return [.. rows.Select(r => new ScheduleGuestLine(r.Id.ToString(CultureInfo.InvariantCulture),
            Entities.Localization.AuditDetail.Display(r.Details, r.DetailParts) ?? "", r.DatacenterName, r.Timestamp))];
    }

    /// <summary>
    ///     Deleted VMs removed from my schedules (reused no.): lines written in my name by wilco (origin "system",
    ///     <see cref="ActionScheduleGuests" />) within the duration of read lines, read from the audit (50 at most).
    /// </summary>
    private async Task<IReadOnlyList<ScheduleGuestLine>> ScheduleGuestsAsync(string ownerId, DateTimeOffset since, CancellationToken ct)
    {
        if (audits is null)
            return [];
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => (a.Action == AuditActions.ActionScheduleUpdate || a.Action == AuditActions.ActionSchedulePause) && a.UserId == ownerId
                        && a.Origin == AuditOrigins.System && a.Success && a.Timestamp >= since && a.DetailParts != null)
            .OrderByDescending(a => a.Timestamp).Take(200).Select(a => new { a.Id, a.DatacenterName, a.Details, a.DetailParts, a.Timestamp })
            .ToListAsync(ct);
        return [.. rows.Where(r => BellRules.ScheduleGuestKeys.Any(key => r.DetailParts!.Contains(key, StringComparison.Ordinal))).Take(50)
            .Select(r => new ScheduleGuestLine(r.Id.ToString(CultureInfo.InvariantCulture),
                Entities.Localization.AuditDetail.Display(r.Details, r.DetailParts) ?? "", r.DatacenterName, r.Timestamp))];
    }

    /// <summary>Dated passkey signatures of my active schedules; one that runs once before the end of its signature needs no other.</summary>
    private async Task<IReadOnlyList<ScheduleSignatureLine>> ScheduleSignaturesAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var proofs = await db.PasskeyJobScopes.AsNoTracking().Where(p => p.UserId == ownerId && p.RevokedAt == null && p.Reference.StartsWith("plan:")).ToListAsync(ct);
        if (proofs.Count == 0)
            return [];
        var schedules = await db.ActionSchedules.AsNoTracking().Where(s => s.UserId == ownerId && s.Active).ToListAsync(ct);
        var names = await db.Endpoints.AsNoTracking().Select(e => new { e.Id, e.Name }).ToDictionaryAsync(e => e.Id, e => e.Name, ct);
        var lines = new List<ScheduleSignatureLine>();
        foreach (var schedule in schedules)
        {
            var owner = PasskeyScheduling.Owner("plan", schedule.Id);
            if (proofs.FirstOrDefault(p => p.Reference == owner) is not { } proof || Scope(proof.ProofJson) is not { EstSansFin: false } scope
                || (IsOnce(schedule.WhenJson) && schedule.NextRunAt < scope.Fin && proof.Runs < scope.NombreMax))
                continue;
            lines.Add(new ScheduleSignatureLine(schedule.Id.ToString(CultureInfo.InvariantCulture), schedule.Name,
                names.GetValueOrDefault(schedule.DatacenterId, schedule.DatacenterId), scope.Fin, scope.NombreMax - proof.Runs, schedule.LastRunAt ?? proof.CreatedAt));
        }

        return lines;

        static bool IsOnce(string whenJson) => JsonSerializer.Deserialize<ActionScheduleWhen>(whenJson, JsonSerializerOptions.Web)?.Repeat == ActionRepeat.Once;

        PorteePasskey? Scope(string proofJson)
        {
            try
            {
                return JsonSerializer.Deserialize<PreuvePortee>(proofJson)?.Portee;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                // Its next run is refused, and its author told then: the rest of the bell is still read.
                logger.LogWarning(ex, "Signature passkey d'une programmation illisible");
                return null;
            }
        }
    }

    /// <summary>Refused runs of my schedules made by an API/MCP key: audit lines in my name, 50 at most.</summary>
    private async Task<IReadOnlyList<ScheduleGuestLine>> ScheduleKeysAsync(string ownerId, DateTimeOffset since, CancellationToken ct)
    {
        if (audits is null)
            return [];
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking().Where(a => a.UserId == ownerId && !a.Success && a.Timestamp >= since && a.DetailParts != null
                                                                       && a.DetailParts.Contains(BellRules.ScheduleKeyKey))
            .OrderByDescending(a => a.Timestamp).Take(50).Select(a => new { a.Id, a.DatacenterName, a.Details, a.DetailParts, a.Timestamp }).ToListAsync(ct);
        return [.. rows.Select(r => new ScheduleGuestLine(r.Id.ToString(CultureInfo.InvariantCulture),
            Entities.Localization.AuditDetail.Display(r.Details, r.DetailParts) ?? "", r.DatacenterName, r.Timestamp))];
    }

    /// <summary>
    ///     Last reading of a slow source, without waiting: too old (or never made), it runs again in the background, only one at a time
    ///     per person and per source. A failed reading leaves the previous one and runs again at the next interval; without any reading, the
    ///     source is reported as being prepared, or unreadable if its first reading failed.
    /// </summary>
    private (IReadOnlyList<BellItemDto> Items, bool Ready) Slow(string key, Func<CancellationToken, Task<IReadOnlyList<BellItemDto>>> read)
    {
        // The slots of a view not read for an hour (permissions or language changed, person gone) are forgotten: memory stays bounded.
        var stale = time.GetUtcNow() - _Forget;
        foreach (var (name, old) in _Slow)
            if (old is { Running: false, At: { } at } && at < stale)
                _Slow.TryRemove(name, out _);
        var slot = _Slow.GetOrAdd(key, _ => new SlowSource());
        var interval = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.BellSnapshotSeconds)));
        lock (slot)
        {
            if (!slot.Running && (slot.At is null || time.GetUtcNow() - slot.At >= interval))
            {
                slot.Running = true;
                _ = Task.Run(() => RefreshSlowAsync(slot, key, read));
            }

            if (slot is { Failure: { } failure, Items: null })
                throw new InvalidOperationException(failure.Message, failure);
            return (slot.Items ?? [], slot.Items is not null);
        }
    }

    private async Task RefreshSlowAsync(SlowSource slot, string key, Func<CancellationToken, Task<IReadOnlyList<BellItemDto>>> read)
    {
        IReadOnlyList<BellItemDto>? items = null;
        Exception? failure = null;
        try
        {
            items = await read(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cloche : relecture de {Source} en arrière-plan impossible", key);
            failure = ex;
        }

        lock (slot)
        {
            if (items is not null)
                (slot.Items, slot.Failure) = (items, null);
            else
                slot.Failure = failure;
            slot.At = time.GetUtcNow();
            slot.Running = false;
        }
    }

    /// <summary>Last reading of a slow source for a person.</summary>
    private sealed class SlowSource
    {
        public IReadOnlyList<BellItemDto>? Items { get; set; }
        public Exception? Failure { get; set; }
        public DateTimeOffset? At { get; set; }
        public bool Running { get; set; }
    }

    private static string FamilyName(BellFamily family) => family switch
    {
        BellFamily.Clients => Messages.Bell_Family_Clients,
        BellFamily.Tasks => Messages.Bell_Family_Tasks,
        BellFamily.Admin => Messages.Bell_Family_Admin,
        BellFamily.Vulnerabilities => Messages.Bell_Family_Vulnerabilities,
        BellFamily.Backups => Messages.Bell_Family_Backups,
        BellFamily.Operations => Messages.Bell_Family_Operations,
        BellFamily.Labo => Messages.Bell_Family_Labo,
        _ => Messages.Bell_Family_Nodes
    };
}

/// <summary>
///     Kept view of the bell: everything that changes a person's lines (signed-in person and their roles, address, open and turned-off
///     families, reminders, visible connections, effective permissions, duration of read lines, language), condensed. Two views share a
///     reading only if everything is equal.
/// </summary>
internal static class BellViewKey
{
    /// <summary>
    ///     What changes the reading of a person's slow source (client alerts, reminders): who reads, their permissions, their session or key, the reminders
    ///     and the language; neither the turned-off families nor the days of read lines, which do not change the reading.
    /// </summary>
    public static string OfAccess(BellViewer viewer, string culture)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        static string Set<T>(IEnumerable<T>? values) => string.Join(',', (values ?? []).Select(v => v?.ToString() ?? "").Order(StringComparer.Ordinal));
        var grants = viewer.Access?.Grants.Select(g => $"{g.Capability}:{g.ScopeType}:{g.ScopeId}");
        var text = string.Join('\n', viewer.OwnerId, viewer.OwnSession, viewer.Reminders, viewer.Access?.PrincipalId ?? "-", Set(grants), viewer.User.Id, Set(viewer.User.Roles), culture);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static string Of(BellViewer viewer, IReadOnlySet<BellFamily> muted, int readDays, string culture)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(muted);
        static string Set<T>(IEnumerable<T>? values) => string.Join(',', (values ?? []).Select(v => v?.ToString() ?? "").Order(StringComparer.Ordinal));
        var grants = viewer.Access?.Grants.Select(g => $"{g.Capability}:{g.ScopeType}:{g.ScopeId}");
        var text = string.Join('\n', viewer.OwnerId, viewer.Email ?? "-", Set(viewer.Allowed), Set(muted), viewer.Reminders,
            viewer.Connectivity.Infrastructure, Set(viewer.Connectivity.Datacenters), viewer.Connectivity.Pbs, Set(viewer.Connectivity.LaboOnly),
            viewer.Connectivity.LaboOnly is null, viewer.Access?.PrincipalId ?? "-", Set(grants), viewer.User.Id, Set(viewer.User.Roles), readDays, culture);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
