using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Display links of the walls: list, create (token shown once), revoke, and serve the wall of a valid link.
///     The served wall is computed here, within the scope kept at creation (datacenters read in full), and contains only its displayed blocks.
/// </summary>
public interface IWallLinkService
{
    /// <summary>Active links of a wall, most recent first. 404 if the wall does not exist.</summary>
    Task<IReadOnlyList<WallLinkDto>> ListAsync(string wallName, CancellationToken ct);

    /// <summary>Number of active links per wall number (wall list: "2 screens").</summary>
    Task<IReadOnlyDictionary<int, int>> CountsAsync(CancellationToken ct);

    /// <summary>Creates a link: the token is only returned here. 400 (name, scope), 404.</summary>
    Task<WallLinkCreatedDto> CreateAsync(string wallName, WallLinkCreateRequest request, AppUser user, CancellationToken ct);

    /// <summary>Revokes a link: the TV gets 401 at its next re-read. 404 if it does not exist or is already revoked.</summary>
    Task RevokeAsync(string wallName, long id, AppUser user, CancellationToken ct);

    /// <summary>The wall of a valid token; null: token missing, malformed, unknown, revoked or expired (401, without saying which).</summary>
    Task<WallViewDto?> ViewAsync(string? token, CancellationToken ct);
}

internal sealed class WallLinkService(
    IDbContextFactory<WilcoDbContext> contexts,
    IWallService walls,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IHealthService health,
    ICephService ceph,
    IWallExtrasService extras,
    IClientRegistry clientRegistry,
    WallTracker tracker,
    ITaskTracker tasks,
    ITaskArchiveStore taskArchive,
    ILogger<WallLinkService> logger,
    IJobRunner jobs,
    IAccessResolver rights,
    Microsoft.Extensions.Options.IOptions<Wilco.Api.Configuration.AuthenticationModeOptions> authMode,
    IAccessContext access,
    ISettingsService settings,
    IAuditService audit,
    TimeProvider time,
    WallTvViews? tvViews = null) : IWallLinkService
{
    public async Task<IReadOnlyList<WallLinkDto>> ListAsync(string wallName, CancellationToken ct)
    {
        var wall = await walls.GetAsync(wallName, ct);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.WallLinks.AsNoTracking().Where(l => l.WallId == wall.Id && l.RevokedAt == null && l.ExpiresAt > now)
            .OrderByDescending(l => l.CreatedAt).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyDictionary<int, int>> CountsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        // Limited account: only its walls count (another one's wall number does not get out).
        var seen = access.Scope(Capabilities.Infrastructure).IsEverything ? null : (await walls.ListAsync(ct)).Select(w => w.Id).ToHashSet();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var counts = await db.WallLinks.AsNoTracking().Where(l => l.RevokedAt == null && l.ExpiresAt > now).GroupBy(l => l.WallId)
            .ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        return seen is null ? counts : counts.Where(c => seen.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value);
    }

    public async Task<WallLinkCreatedDto> CreateAsync(string wallName, WallLinkCreateRequest request, AppUser user, CancellationToken ct)
    {
        if (WallLinkRules.ValidateLabel(request.Label) is { } error)
            throw ApiException.Validation(error);
        var wall = await walls.GetAsync(wallName, ct);
        // The person's scope, kept as is: the TV will never see more, even if their rights are widened later.
        var reads = access.Scope(Capabilities.Infrastructure);
        var scope = WallLinkRules.Scope((await datacenters.GetAllAsync(ct)).Select(d => d.Id), reads);
        if (scope.Count == 0 && !reads.IsEverything)
            throw ApiException.Validation(Messages.Wall_Error_LinkScope);
        var token = WallLinkRules.Generate();
        var now = time.GetUtcNow();
        var row = new WallLinkRow
        {
            WallId = wall.Id, Label = string.IsNullOrWhiteSpace(request.Label) ? Messages.Wall_LinkDefaultLabel : request.Label.Trim(),
            Hash = WallLinkRules.Hash(token), Hint = WallLinkRules.Hint(token), CreatedById = user.Id, CreatedBy = user.Email, CreatedRoles = string.Join(',', user.Roles),
            DatacenterIds = string.Join(',', scope), CreatedAt = now,
            ExpiresAt = WallLinkRules.ExpiresAt(now, settings.GetInteger(DashboardSettings.WallLinkDays))
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.WallLinks.Add(row);
            await db.SaveChangesAsync(ct);
        }

        await LogAsync(user, AuditActions.WallLinkCreate, wall, AuditDetail.Of(nameof(Messages.AuditText_WallLink_Created), row.Label, row.Hint,
            row.ExpiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        return new WallLinkCreatedDto(ToDto(row), token);
    }

    public async Task RevokeAsync(string wallName, long id, AppUser user, CancellationToken ct)
    {
        var wall = await walls.GetAsync(wallName, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.WallLinks.FirstOrDefaultAsync(l => l.Id == id && l.WallId == wall.Id && l.RevokedAt == null, ct)
                  ?? throw ApiException.NotFound(Messages.Wall_Error_LinkNotFound);
        row.RevokedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await LogAsync(user, AuditActions.WallLinkRevoke, wall, AuditDetail.Of(nameof(Messages.AuditText_WallLink_Revoked), row.Label, row.Hint));
    }

    public async Task<WallViewDto?> ViewAsync(string? token, CancellationToken ct)
    {
        if (!WallLinkRules.IsWellFormed(token))
            return null;
        var hash = WallLinkRules.Hash(token!);
        var now = time.GetUtcNow();
        WallLinkRow? link;
        WallRow? wall;
        IReadOnlyList<string> scope;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // Read again from the database at each display, without cache: a revocation applies at the TV's very next re-read.
            link = await db.WallLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Hash == hash, ct);
            if (link is null || !WallLinkRules.IsActive(link.ExpiresAt, link.RevokedAt, now))
                return null;
            // The link follows its creator: disabled, deleted, blocked or stripped of the right to set up walls, it no longer works (rights read
            // again at each display, cached for a few seconds by the rights computation).
            // Datacenters intersected again with the creator's current scope: a datacenter taken away from them leaves the TV.
            // Link created without any datacenter (none yet): nothing to show, but valid; all its datacenters removed: refused.
            if (await CreatorScopeAsync(link, ct) is not { } kept || (kept.Count == 0 && link.DatacenterIds.Length > 0))
                return null;
            scope = kept;
            wall = await db.Walls.AsNoTracking().FirstOrDefaultAsync(w => w.Id == link.WallId, ct);
            if (wall is null)
                return null;
            if (WallLinkRules.ShouldTouch(link.LastSeenAt, now))
                await db.WallLinks.Where(l => l.Id == link.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.LastSeenAt, now), ct);
        }

        // View kept a few seconds per link: the screens of a same link share it; the link, its creator and the wall are read again
        // just above at each display (immediate revocation), a modified wall or a changed scope rebuilds it.
        var seconds = settings.GetInteger(DashboardSettings.WallTvCacheSeconds);
        if (seconds <= 0 || tvViews is null)
            return await BuildViewAsync(wall, scope, now, ct);
        var key = link.Id.ToString(CultureInfo.InvariantCulture);
        var stamp = WallTvViews.Stamp(wall.UpdatedAt, scope);
        var ttl = TimeSpan.FromSeconds(seconds);
        var view = await tvViews.Views.GetOrAddAsync(key, ttl, async token => (stamp, await BuildViewAsync(wall, scope, now, token)), ct);
        if (view.Stamp != stamp)
        {
            tvViews.Views.Invalidate(key);
            view = await tvViews.Views.GetOrAddAsync(key, ttl, async token => (stamp, await BuildViewAsync(wall, scope, now, token)), ct);
        }

        return view.View;
    }

    /// <summary>The view of a wall for the TV, limited to the kept datacenters (<paramref name="scope" />).</summary>
    private async Task<WallViewDto> BuildViewAsync(WallRow wall, IReadOnlyList<string> scope, DateTimeOffset now, CancellationToken ct)
    {
        var whole = await walls.GetLinkedAsync(wall.Name, ct);
        var ids = scope.ToHashSet(StringComparer.Ordinal);
        // Reading outside the caller's scope (the interface, without a person) limited to the datacenters kept at creation, and only those.
        using var unrestricted = access.Unrestricted();
        var records = (await datacenters.GetAllAsync(ct)).Where(d => ids.Contains(d.Id)).ToList();
        // The whole wall, limited to the link's datacenters: a block reserved to one of them stays, a block reserved to others disappears.
        var dto = WallScope.Restrict(whole, records.Select(d => d.Number).ToHashSet());
        var dashboards = await Task.WhenAll(records.Select(d => inventory.GetDashboardAsync(d.Id, false, ct)));
        var names = records.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        // TV without account: no wall name in the Health items.
        var findings = (await health.CurrentFindingsAsync(ct)).Where(f => f.DatacenterName is { } name && names.Contains(name)).Select(HealthWallScope.Anonymous).ToList();
        // The same failures as the signed-in wall: tasks tracked by wilco and failures from the archive, including those launched outside wilco.
        var recent = WallLinkRules.TvTasks(tasks.GetRecent(), await FailedArchivedAsync(records, now.AddHours(-24), ct), ids, now.AddHours(-24)).ToList();
        var cephs = (await ceph.GetDatacentersAsync(ct)).Where(c => ids.Contains(c.Datacenter.Id)).ToList();
        var cephHealth = cephs.Where(c => c is { Installed: true, Health: not null })
            .GroupBy(c => c.Datacenter.Id).ToDictionary(g => g.Key, g => g.First().Health!, StringComparer.Ordinal);
        var running = jobs.GetRecent().Where(j => ids.Contains(j.DatacenterId)).ToList();
        var nodes = dashboards.SelectMany(d => d.Nodes).Where(n => ids.Contains(n.DatacenterId)).ToList();
        var guests = dashboards.SelectMany(d => d.Guests).Where(g => ids.Contains(g.DatacenterId)).ToList();
        // Target of a task: the VM name (inventory of the scope), otherwise its number.
        string TaskLabel(TaskDto task) => WallLinkRules.TaskLabel(task, task.TargetName ?? OngoingWork.TargetName(task, guests));
        var inputs = new WallInputs
        {
            Datacenters = dashboards.SelectMany(d => d.Datacenters).Where(d => ids.Contains(d.Datacenter.Id)).ToList(),
            Numbers = records.ToDictionary(d => d.Id, d => d.Number, StringComparer.Ordinal),
            Nodes = nodes, Guests = guests,
            Extras = await extras.GetAsync(nodes, guests, dto.Blocks.Any(b => b.Kind is WallBlockKind.NodeCpu or WallBlockKind.NodeIoWait or WallBlockKind.Chart),
                WallColumns.LongTimeframes(dto.Blocks), ct),
            // "client" scope of the blocks: the client's pool, only to filter (clients are never displayed on the TV).
            Clients = dto.Blocks.Any(b => b.Clients is not null)
                ? [.. (await clientRegistry.GetAllAsync(ct)).Where(c => ids.Contains(c.DatacenterId)).Select(c => new WallClient(c.Code, c.Name, c.DatacenterId, c.Pool))]
                : [],
            Tracker = tracker, TrackScope = $"{wall.Id}:{string.Join(',', ids.Order(StringComparer.Ordinal))}", NewSeconds = (int)settings.GetInteger(DashboardSettings.WallNewSeconds),
            Storage = records.Zip(dashboards).Where(p => p.Second.Totals.StorageTotal > 0)
                .ToDictionary(p => p.First.Id, p => DisplayFormat.Ratio(p.Second.Totals.StorageUsed, p.Second.Totals.StorageTotal), StringComparer.Ordinal),
            Ceph = WallViews.CephUsage(cephs), Findings = findings, CephHealth = cephHealth, Tasks = recent, TaskLabel = TaskLabel, Now = now,
            Ongoing = max => OngoingWork.Items(running, recent, max).Select(item => item.Job is { } job
                ? new WallOngoingRow(job.Title, OngoingWork.Progress(job) is { Total: > 0 } progress ? $"{progress.Current}/{progress.Total}" : "")
                : new WallOngoingRow(TaskLabel(item.Task!), DisplayFormat.Time(item.At))).ToList(),
            Failures = OngoingWork.Failures(recent, now.AddHours(-24)), TaskCount = recent.Count,
            PageSeconds = (int)settings.GetInteger(DashboardSettings.WallPageSeconds),
            WarningPercent = (int)settings.GetInteger(DashboardSettings.RamThresholdPercent),
            CriticalPercent = (int)settings.GetInteger(DashboardSettings.CriticalPercent),
            RefreshSeconds = (int)settings.GetInteger(DashboardSettings.RefreshSeconds),
            Kinds = WallLinkRules.PublicKinds
        };
        return WallViews.Build(dto, inputs);
    }

    /// <summary>Failures kept by the task archive over the window, in the link's datacenters only; unreadable archive: none (tracked tasks
    /// remain).</summary>
    private async Task<IReadOnlyList<TaskDto>> FailedArchivedAsync(IReadOnlyList<DatacenterRecord> records, DateTimeOffset since, CancellationToken ct)
    {
        if (records.Count == 0)
            return [];
        try
        {
            // One-day margin before the window: a long task started before and finished within it counts (TvTasks cuts on the end).
            return await taskArchive.PageAsync(new TaskArchiveQuery(records, null, (int)Math.Max(1, settings.GetInteger(TasksSettings.QueryMaxTasks)))
            {
                After = since.AddHours(-24), State = TaskState.Error
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Télé : archive des tâches illisible, tâches suivies seules");
            return [];
        }
    }

    /// <summary>
    ///     The link's creator is active, not blocked, and keeps a role that sets up walls (<see cref="UserRoles.ManageDashboards" />): the
    ///     datacenters kept at creation that they still cover (<see cref="WallLinkRules.ViewScope" />); null otherwise.
    /// </summary>
    private async Task<IReadOnlyList<string>?> CreatorScopeAsync(WallLinkRow link, CancellationToken ct)
    {
        var seen = await rights.PreviewAsync(link.CreatedById, ct);
        var kind = AccountRules.KindOf(link.CreatedById, authMode.Value.IsDev);
        if (!WallLinkRules.CreatorMayEdit(kind, seen.Active, seen.Blocked, seen.Roles, link.CreatedRoles.Split(',', StringSplitOptions.RemoveEmptyEntries),
                UserRoles.ManageDashboards.Split(',')))
            return null;
        return WallLinkRules.ViewScope(kind, link.DatacenterIds.Split(',', StringSplitOptions.RemoveEmptyEntries),
            AccessScope.Of(seen.Grants, Capabilities.Infrastructure));
    }

    private Task LogAsync(AppUser user, string action, WallDto wall, AuditDetail detail) =>
        audit.LogAsync(user, action, AuditEntityTypes.Dashboard, $"wall/{wall.Name}", new AuditContext { EntityName = wall.Title, Detail = detail });

    private static WallLinkDto ToDto(WallLinkRow row) => new(row.Id, row.Label, row.Hint, row.CreatedAt, row.CreatedBy, row.ExpiresAt, row.LastSeenAt);
}

/// <summary>TV views kept per link (the link service lives for one request): "Display link: view kept" setting.</summary>
internal sealed class WallTvViews(TimeProvider time)
{
    public AsyncTtlCache<(string Stamp, WallViewDto View)> Views { get; } = new(time);

    /// <summary>What rebuilds the view: the modified wall, or the datacenters shown.</summary>
    public static string Stamp(DateTimeOffset wallUpdatedAt, IEnumerable<string> scope) =>
        string.Create(CultureInfo.InvariantCulture, $"{wallUpdatedAt.UtcTicks}:{string.Join(',', scope)}");
}
