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
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Journaux;

/// <summary>A recent trigger, for the bell and Health.</summary>
public sealed record LogAlertFiring(int Number, string Pattern, LogAlertSeverity Severity, DateTimeOffset At, int Count, string Sources, string? DatacenterId);

/// <summary>
///     Pattern alerts of the Logs: rules stored in {app} (no Proxmox target, no arming), audited; background
///     re-reading of the nodes (<see cref="LogAlertScheduler" />); a trigger goes to the bell, Health and the rule's channels (the datacenter's
///     notification cut-off respected).
/// </summary>
public interface ILogAlertService
{
    Task<IReadOnlyList<LogAlertDto>> ListAsync(CancellationToken ct);
    Task<LogAlertDto> CreateAsync(LogAlertRequest request, AppUser user, CancellationToken ct);
    Task<LogAlertDto> UpdateAsync(int number, LogAlertRequest request, AppUser user, CancellationToken ct);
    Task DeleteAsync(int number, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<LogAlertFiring>> RecentAsync(DateTimeOffset since, CancellationToken ct);
    Task<int> CountFiringsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>Re-reads the nodes of the active alerts and triggers those that exceed their threshold.</summary>
    Task EvaluateAsync(ILogsService logs, CancellationToken ct);
}

internal sealed class LogAlertService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    INotificationService notifications,
    INotificationEvents events,
    INotificationRulesService notificationRules,
    ISettingsService settings,
    IAccessContext access,
    TimeProvider time,
    ILogger<LogAlertService> logger) : ILogAlertService
{
    /// <summary>Triggers shown per alert.</summary>
    private const int ShownFirings = 10;

    public async Task<IReadOnlyList<LogAlertDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LogAlerts.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
        // The last triggers of each alert read from the database, never the whole table to show ten of them.
        var list = new List<LogAlertDto>(rows.Count);
        // Limited reader: only the alerts of their sources; triggers (source names in clear) reserved to whoever reads the nodes in full.
        var nodeScope = access.Scope(Capabilities.NodesMaintenance);
        var vmScope = access.Scope(Capabilities.VmCommand);
        foreach (var row in rows)
        {
            if (!LogRules.AlertVisible(Split(row.Sources), nodeScope, vmScope))
                continue;
            var firings = await db.LogAlertFirings.AsNoTracking().Where(f => f.AlertId == row.Id).OrderByDescending(f => f.At).Take(ShownFirings)
                .ToListAsync(ct);
            list.Add(ToDto(row, nodeScope.IsEverything ? firings : []));
        }

        return list;
    }

    public async Task<LogAlertDto> CreateAsync(LogAlertRequest request, AppUser user, CancellationToken ct)
    {
        Validate(request);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = new LogAlertRow { Pattern = request.Pattern.Trim(), CreatedBy = user.Email, CreatedAt = time.GetUtcNow() };
        Apply(row, request);
        db.LogAlerts.Add(row);
        await db.SaveChangesAsync(ct);
        await LogAsync(user, AuditActions.Create, row, nameof(Messages.Logs_Audit_Created), null);
        return ToDto(row, []);
    }

    public async Task<LogAlertDto> UpdateAsync(int number, LogAlertRequest request, AppUser user, CancellationToken ct)
    {
        Validate(request);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LogAlerts.FirstOrDefaultAsync(a => a.Id == number, ct)
                  ?? throw ApiException.NotFound(F(Messages.Logs_Alert_Unknown, number));
        var (beforeKey, wasEnabled) = (Key(row), row.Enabled);
        Apply(row, request);
        row.Pattern = request.Pattern.Trim();
        await db.SaveChangesAsync(ct);
        var after = ToDto(row, []);
        // Only the switch changed: pause or resume, under their own code.
        var onlySwitch = Key(row) == beforeKey && wasEnabled != row.Enabled;
        if (onlySwitch)
            await LogAsync(user, AuditActions.Update, row, after.Enabled ? nameof(Messages.Logs_Audit_Resumed) : nameof(Messages.Logs_Audit_Paused),
                new OperationCode(OperationObjects.Health, after.Enabled ? LogAlertCodes.Resume : LogAlertCodes.Pause));
        else
            await LogAsync(user, AuditActions.Update, row, nameof(Messages.Logs_Audit_Updated), null);
        var firings = await db.LogAlertFirings.AsNoTracking().Where(f => f.AlertId == number).OrderByDescending(f => f.At).Take(ShownFirings).ToListAsync(ct);
        return ToDto(row, firings);
    }

    public async Task DeleteAsync(int number, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LogAlerts.FirstOrDefaultAsync(a => a.Id == number, ct)
                  ?? throw ApiException.NotFound(F(Messages.Logs_Alert_Unknown, number));
        db.LogAlertFirings.RemoveRange(db.LogAlertFirings.Where(f => f.AlertId == number));
        db.LogAlerts.Remove(row);
        await db.SaveChangesAsync(ct);
        await LogAsync(user, AuditActions.Delete, row, nameof(Messages.Logs_Audit_Deleted), null);
    }

    public async Task<IReadOnlyList<LogAlertFiring>> RecentAsync(DateTimeOffset since, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LogAlerts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
        var firings = await db.LogAlertFirings.AsNoTracking().Where(f => f.At >= since).OrderByDescending(f => f.At).ToListAsync(ct);
        // Limited reader: only the triggers of the datacenters whose nodes they read in full (a trigger names its sources).
        var scope = access.Scope(Capabilities.NodesMaintenance);
        return
        [
            .. firings.Where(f => rows.ContainsKey(f.AlertId) && (scope.IsEverything || (f.DatacenterId is { } dc && scope.CoversDatacenter(dc))))
                .Select(f => new LogAlertFiring(f.AlertId, rows[f.AlertId].Pattern, rows[f.AlertId].Severity, f.At, f.Count, f.Sources, f.DatacenterId))
        ];
    }

    public async Task<int> CountFiringsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Triggers are only shown to whoever reads the nodes in full (ListAsync): the figure on the tiles follows the same scope.
        if (!access.Scope(Capabilities.NodesMaintenance).IsEverything)
            return 0;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LogAlertFirings.CountAsync(f => f.At >= from && f.At <= to, ct);
    }

    public async Task EvaluateAsync(ILogsService logs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(logs);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rules = await db.LogAlerts.AsNoTracking().Where(a => a.Enabled).ToListAsync(ct);
        if (rules.Count == 0)
            return;
        var wanted = rules.Any(r => r.Sources.Length == 0) ? [] : rules.SelectMany(r => Split(r.Sources)).ToHashSet(StringComparer.Ordinal);
        var window = TimeSpan.FromMinutes(rules.Max(r => r.Minutes));
        var reads = await logs.ReadNodesAsync(wanted, window, ct);
        var timeout = JournauxLimits.RegexTimeout(settings);
        var now = time.GetUtcNow();
        foreach (var rule in rules)
        {
            var sources = Split(rule.Sources);
            var levels = Levels(rule.Levels);
            var match = LogAlertRules.Matcher(rule.Pattern, rule.IsRegex, timeout);
            var hits = reads.Where(r => sources.Count == 0 || sources.Contains(r.Source.Id))
                .SelectMany(r => r.Entries.Where(e => (levels.Count == 0 || levels.Contains(e.Level)) && match(e.Message)).Select(e => (r.Source, e.At)))
                .ToList();
            if (!LogAlertRules.ShouldFire(hits.Select(h => h.At), rule.Threshold, rule.Minutes, rule.LastFiredAt, now))
                continue;
            var recent = hits.Where(h => h.At > now.AddMinutes(-rule.Minutes)).ToList();
            if (recent.Count == 0)
                continue;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Only this date is written: the reading was long, and what was changed meanwhile stays. Paused or deleted since: it no longer fires.
            if (await db.LogAlerts.Where(a => a.Id == rule.Id && a.Enabled).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastFiredAt, (DateTimeOffset?)now), ct) == 0)
                continue;
            // One trigger per datacenter: filed under its own (Health), notified unless that datacenter's cut-off is in progress.
            var perDatacenter = recent.GroupBy(h => h.Source.DatacenterId, StringComparer.Ordinal)
                .Select(g => (Datacenter: g.First().Source.DatacenterName, Id: g.Key, Count: g.Count(), Names: string.Join(", ", g.Select(h => h.Source.Name).Distinct(StringComparer.Ordinal))))
                .ToList();
            foreach (var group in perDatacenter)
                db.LogAlertFirings.Add(new LogAlertFiringRow { AlertId = rule.Id, At = now, Count = group.Count, Sources = TextRules.Cut(group.Names, 1000), DatacenterId = group.Id });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            foreach (var group in perDatacenter)
                await NotifyAsync(rule, group.Count, group.Names, group.Datacenter, ct);
        }
    }

    private async Task NotifyAsync(LogAlertRow rule, int count, string names, string datacenter, CancellationToken ct)
    {
        try
        {
            if (await events.IsSilencedAsync(datacenter, ct))
                return;
            var configured = await notificationRules.ConfiguredAsync(ct);
            var targets = Systems(rule.Systems).Where(configured.Contains).ToList();
            if (targets.Count == 0)
                return;
            var number = rule.Id.ToString(CultureInfo.InvariantCulture);
            await notifications.SendEventAsync(targets,
                () => new NotificationText(
                    F(Messages.Logs_Alert_Title, rule.Id, rule.Pattern, count, rule.Minutes),
                    F(Messages.Logs_Alert_Sources, names), Messages.Logs_Alert_Link),
                new NotificationLink(AuditEntityTypes.LogAlert, number, Link(rule.Id)), AppUser.System);
        }
        // Channel down: the notification is lost, the trigger remains (bell, Health).
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Alerte des Journaux n° {Number} non envoyée", rule.Id);
        }
    }

    /// <summary>"See the lines" link of an alert.</summary>
    internal static string Link(int number) => $"/logs?alert={number.ToString(CultureInfo.InvariantCulture)}";

    private void Validate(LogAlertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var timeout = JournauxLimits.RegexTimeout(settings);
        if (LogAlertRules.Problem(request, timeout) is { } problem)
            throw ApiException.Validation(problem);
    }

    private static void Apply(LogAlertRow row, LogAlertRequest request)
    {
        row.IsRegex = request.IsRegex;
        row.Sources = string.Join(',', request.Sources.Distinct(StringComparer.Ordinal));
        row.Levels = string.Join(',', request.Levels.Distinct());
        row.Threshold = request.Threshold;
        row.Minutes = request.Minutes;
        row.Severity = request.Severity;
        row.Systems = string.Join(',', request.Systems.Distinct());
        row.Enabled = request.Enabled;
    }

    private Task LogAsync(AppUser user, string action, LogAlertRow row, string detail, OperationCode? code) =>
        audit.LogAsync(user, action, AuditEntityTypes.LogAlert, row.Id.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = row.Pattern, Success = true, Code = code, Detail = AuditDetail.Of(detail, row.Pattern) });

    private static LogAlertDto ToDto(LogAlertRow row, IEnumerable<LogAlertFiringRow> firings) => new()
    {
        Number = row.Id, Pattern = row.Pattern, IsRegex = row.IsRegex, Sources = [.. Split(row.Sources)], Levels = [.. Levels(row.Levels)],
        Threshold = row.Threshold, Minutes = row.Minutes, Severity = row.Severity, Systems = [.. Systems(row.Systems)], Enabled = row.Enabled,
        Firings = [.. firings.Select(f => new LogAlertFiringDto(f.At, f.Count, f.Sources))]
    };

    private static HashSet<string> Split(string list) => [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static HashSet<LogLineLevel> Levels(string list) => [.. Split(list).Select(v => Enum.TryParse<LogLineLevel>(v, out var l) ? (LogLineLevel?)l : null).OfType<LogLineLevel>()];

    private static IReadOnlyList<IntegrationType> Systems(string list) =>
        [.. Split(list).Select(v => Enum.TryParse<IntegrationType>(v, out var s) ? (IntegrationType?)s : null).OfType<IntegrationType>()];

    private static string Key(LogAlertRow r) => $"{r.Pattern}|{r.IsRegex}|{r.Sources}|{r.Levels}|{r.Threshold}|{r.Minutes}|{r.Severity}|{r.Systems}";
}

/// <summary>Background re-reading of the pattern alerts, at the configured interval ("Logs: pattern alerts reread").</summary>
internal sealed class LogAlertScheduler(ILogAlertService alerts, IServiceProvider services, ISettingsService settings, ILogger<LogAlertScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(60, settings.GetInteger(JournauxSettings.AlertSeconds))), stoppingToken);
                await using var scope = services.CreateAsyncScope();
                await alerts.EvaluateAsync(scope.ServiceProvider.GetRequiredService<ILogsService>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Alertes des Journaux : relecture en échec");
            }
        }
    }
}
