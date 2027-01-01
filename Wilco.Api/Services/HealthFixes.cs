using System.Collections.Concurrent;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health item targeted by an action: who acts, the block (datacenter or PBS) and the finding as the last result gives it;
///     <paramref name="Light" />: light reading of the row, without logs or machine.
/// </summary>
public sealed record HealthFixContext(AppUser User, string TargetId, HealthFindingDto Finding, bool Auto = false, string? Shown = null, bool Light = false)
{
    public string Check => Finding.Check ?? "";
    public string? Subject => Finding.Subject;
}

/// <summary>What the diagnosis found: the cause, then the chosen action (null: none for this cause) and what blocks it.</summary>
public sealed record HealthFixDiagnosis(string Cause, string? Gesture = null, string? Icon = null, string? TargetLabel = null, string? Blocker = null,
    IReadOnlyList<HealthFixComparisonDto>? Comparisons = null, string? Shown = null, HealthFixCorosyncDto? Corosync = null, bool Deletion = false,
    HealthFixReclaimDto? Reclaim = null, bool RootTotp = false, bool OtherAccounts = false, int OtherAccountsCount = 0, IReadOnlyList<string>? Zones = null,
    HealthFixZfsDto? Zfs = null, HealthFixWearDto? Wear = null, HealthFixRealmDto? Realm = null, HealthFixStorageNodesDto? StorageNodes = null,
    IReadOnlyList<HealthFixRepoRowDto>? Repos = null, HealthFixQDeviceDto? QDevice = null, int Migrations = 0, bool NoMaintenanceKey = false,
    HealthFixArrivalDto? Arrival = null, HealthFixPoolSitesDto? PoolSites = null, HealthFixZfsArcDto? ZfsArc = null,
    HealthFixLeftOffDto? LeftOff = null);

/// <summary>
///     Right of the action that a fix takes up: the roles and function of the original page, on top of "Node maintenance"
///     on the datacenter of the item. Without it, Health would open a back door (URL of a datacenter, migration of a VM).
/// </summary>
public sealed record HealthFixRight(string Roles, string Function);

/// <summary>
///     Health action for one or more items (identifiers of <c>HealthCheckIds</c>): read-only diagnosis, then the action. Every write
///     to Proxmox goes through <c>ProxmoxClient.SendAsync</c> (arming veto), a VM through <c>GuestOperationsService.ExecuteAsync</c>, a long
///     action through <c>JobRunner</c>; the action is audited under its own operation code.
/// </summary>
public interface IHealthFix
{
    /// <summary>Checks fixed by this action.</summary>
    IReadOnlyCollection<string> Checks { get; }

    /// <summary>Safe and reversible: may run on its own at detection ("Safe actions done on their own").</summary>
    bool IsSafeAuto { get; }

    /// <summary>Deletes something: never done on its own, whatever <see cref="IsSafeAuto" /> says.</summary>
    bool IsDeletion { get; }

    /// <summary>The action already exists elsewhere (dialog or page): Health opens it directly, <see cref="ApplyAsync" /> is never called.</summary>
    bool IsExisting => false;

    /// <summary>Right of the action taken up by the fix, checked again before running it; null: "Node maintenance" is enough.</summary>
    HealthFixRight? Right => null;

    /// <summary>
    ///     The diagnosis reads the machines (SSH ping, IPMI, logs): the light reading of the row does not run it, only the dialog does.
    /// </summary>
    bool IsHeavyRead => false;

    Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct);

    Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct);
}

/// <summary>Registry of the actions, by check; a single action per check (the first registered).</summary>
public sealed class HealthFixRegistry(IEnumerable<IHealthFix> fixes)
{
    private readonly Dictionary<string, IHealthFix> _ByCheck = fixes
        .SelectMany(f => f.Checks.Select(c => (Check: c, Fix: f)))
        .GroupBy(p => p.Check, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Fix, StringComparer.Ordinal);

    public IHealthFix? Find(string? check) => check is not null && _ByCheck.TryGetValue(check, out var fix) ? fix : null;

    public IReadOnlyCollection<string> Checks => _ByCheck.Keys;
}

/// <summary>
///     Items whose action already exists and acts in 2 clicks from the item button (repositories, NTP, DNS, maintenance,
///     rebalance, Ceph, PBS…). The registry knows them for the diagnosis; never done on their own.
/// </summary>
public sealed class ExistingHealthGestures(IToolsService? tools = null) : IHealthFix
{
    /// <summary>Migrations that the "Rebalance RAM" tool proposes, per datacenter, kept one minute (one reading per VM from Proxmox).</summary>
    private readonly AsyncTtlCache<(int Moves, string? Busy)> _Moves = new(TimeProvider.System);

    public static readonly IReadOnlyCollection<string> ExistingChecks =
    [
        "node-reboot", "node-updates", "sdn-pending", "host-versions", "host-clock", "host-dns",
        "host-dns-differ", "network-names", "backup-job-disabled", "vm-locked", "vm-duplicate-name", "vm-qemu-outdated", "node-swap", "node-ram-assigned",
        "capacity-n1", "capacity-ram-imbalance", "capacity-not-relocatable", "governor", "ceph-noout", "ceph-flags", "ceph.recent_crash",
        "pbs-datastore-full", "pbs-full-soon"
    ];

    public IReadOnlyCollection<string> Checks => ExistingChecks;
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsExisting => true;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var solution = HealthSolutionRules.For(context.Finding.Check, context.Finding.Items);
        var blocker = HealthSolutionRules.IsRebalance(context.Check) ? await RebalanceBlockerAsync(context.TargetId, ct) : null;
        return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), solution?.Label, solution?.Icon, Blocker: blocker);
    }

    /// <summary>The "Rebalance RAM" tool has nothing to propose: the action is greyed. An impossible reading leaves the action (the tool will say
    /// it).</summary>
    private async Task<string?> RebalanceBlockerAsync(string datacenterId, CancellationToken ct)
    {
        if (tools is null)
            return null;
        try
        {
            // Short (20 s): a bulk action in progress (maintenance, evacuation…) refuses the rebalancing, and the reason must disappear with it.
            var read = await _Moves.GetOrAddAsync(datacenterId, TimeSpan.FromSeconds(20), async token =>
            {
                var preview = await tools.PreviewAsync(datacenterId, ToolIds.Rebalance, null, false, false, token);
                return (preview.Items.Count, preview.Blocked);
            }, ct);
            return HealthSolutionRules.RebalanceBlocker(read.Moves, read.Busy);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    public Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        throw new InvalidOperationException("Geste existant : ouvert par le bouton du point, jamais par api/health/fix.");
}

/// <summary>Diagnosis and action of an item ("Set up" dialog), and safe actions done on their own.</summary>
public interface IHealthFixService
{
    /// <summary>Diagnosis of an item the person sees; null: the item is no longer in the last result (or not visible to them).</summary>
    /// <remarks>
    ///     <c>light</c>: light reading of the row, in the background: kept 30 s, and without the items whose diagnosis reads the machines (null for them).
    /// </remarks>
    Task<HealthFixDto?> DiagnoseAsync(AppUser user, string targetId, string check, string? subject, CancellationToken ct, string? shown = null,
        bool light = false);

    /// <summary>
    ///     Light diagnoses of all the rows of a block that ask for one (one call instead of one per item); same
    ///     readings as <see cref="DiagnoseAsync" /> in light mode, three at a time. Items without a light diagnosis are absent.
    /// </summary>
    Task<IReadOnlyList<HealthFixDto>> DiagnoseRowsAsync(AppUser user, string targetId, CancellationToken ct);

    /// <summary>Action of an item, then the Health of the block rerun; null: unknown item, without an action, or existing action (opened
    /// elsewhere).</summary>
    Task<OperationResult?> ApplyAsync(AppUser user, string targetId, string check, string? subject, CancellationToken ct, string? shown = null);

    /// <summary>Safe actions done on their own on the last result (setting, time window), audited, with a report.</summary>
    Task<int> RunSafeFixesAsync(CancellationToken ct);

    /// <summary>"Set up root 2FA", step 1: secret drawn, node chosen; null: item absent.</summary>
    Task<RootTotpSecretDto?> StartRootTotpAsync(AppUser user, string targetId, CancellationToken ct);

    /// <summary>"Set up root 2FA", step 2: code checked again, TOTP set up, recovery codes created; null: item absent.</summary>
    Task<RootTotpResultDto?> ApplyRootTotpAsync(AppUser user, string targetId, RootTotpRequest request, CancellationToken ct);
}

internal sealed class HealthFixService(
    HealthFixRegistry registry,
    IHealthService health,
    HealthAfterChange afterChange,
    ISettingsService settings,
    IAuditService audit,
    INotificationService notifications,
    TimeProvider time,
    IAccessContext access,
    IArmingService arming,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    ILogger<HealthFixService> logger) : IHealthFixService
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _LastAuto = new(StringComparer.Ordinal);
    private readonly AsyncTtlCache<HealthFixDto?> _Light = new(TimeProvider.System);

    /// <summary>Cause read in the finding when the action says no more: its detail, otherwise its title.</summary>
    internal static string CauseOf(HealthFindingDto finding) => string.IsNullOrWhiteSpace(finding.Detail) ? finding.Title : finding.Detail;

    private async Task<HealthFixContext?> FindAsync(AppUser user, string targetId, string check, string? subject, CancellationToken ct)
    {
        var report = await health.GetLastAsync(user, ct);
        var finding = report.Sections.FirstOrDefault(s => s.Id == targetId)?.Findings
            .FirstOrDefault(f => f.Check == check && string.Equals(f.Subject ?? "", subject ?? "", StringComparison.Ordinal));
        return finding is null ? null : new HealthFixContext(user, targetId, finding);
    }

    public Task<HealthFixDto?> DiagnoseAsync(AppUser user, string targetId, string check, string? subject, CancellationToken ct, string? shown = null,
        bool light = false)
    {
        if (!light)
            return ReadAsync(user, targetId, check, subject, shown, ct);
        if (registry.Find(check)?.IsHeavyRead == true)
            return Task.FromResult<HealthFixDto?>(null);
        // "View as": read with the rights of the person viewed, never served from (nor kept with) those of the one who looks.
        if (access.Current is { ViewAs: true })
            return ReadAsync(user, targetId, check, subject, shown, ct, light: true);
        // One reading per person, item and 30 s: the opening and the end of each check reread all the items.
        return _Light.GetOrAddAsync($"{user.Id}|{targetId}|{check}|{subject}", TimeSpan.FromSeconds(30), token => ReadAsync(user, targetId, check, subject, shown, token, light: true), ct);
    }

    public async Task<IReadOnlyList<HealthFixDto>> DiagnoseRowsAsync(AppUser user, string targetId, CancellationToken ct)
    {
        var report = await health.GetLastAsync(user, ct);
        var findings = report.Sections.FirstOrDefault(s => s.Id == targetId)?.Findings
            .Where(f => f.Check is not null && HealthSolutionRules.NeedsDiagnosis(f.Check, f.Items)).ToList() ?? [];
        var read = new HealthFixDto?[findings.Count];
        // Three at a time, as the page did item by item; a diagnosis in error is the only one missing, as with its previous call.
        await Parallel.ForEachAsync(Enumerable.Range(0, findings.Count), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct },
            async (i, token) =>
            {
                try
                {
                    read[i] = await DiagnoseAsync(user, targetId, findings[i].Check!, findings[i].Subject, token, light: true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Santé : diagnostic léger de {Check} illisible", findings[i].Check);
                }
            });
        return [.. read.OfType<HealthFixDto>()];
    }

    private async Task<HealthFixDto?> ReadAsync(AppUser user, string targetId, string check, string? subject, string? shown, CancellationToken ct,
        bool light = false)
    {
        if (await FindAsync(user, targetId, check, subject, ct) is not { } context)
            return null;
        // Account restricted to pools or VMs: it sees the items of its VMs, never the diagnosis (readings of the whole datacenter).
        if (!access.Scope(Capabilities.Infrastructure).CoversDatacenter(targetId) && !await IsPbsAsync(targetId, ct))
            return null;
        var fix = registry.Find(check);
        var diagnosis = fix is null ? new HealthFixDiagnosis(CauseOf(context.Finding)) : await fix.DiagnoseAsync(context with { Shown = shown, Light = light }, ct);
        return new HealthFixDto
        {
            Check = check, Subject = subject, TargetId = targetId, Cause = diagnosis.Cause, Gesture = diagnosis.Gesture, Icon = diagnosis.Icon,
            TargetLabel = diagnosis.TargetLabel, Blocker = diagnosis.Blocker, Existing = fix?.IsExisting == true,
            Deletion = fix?.IsDeletion == true || diagnosis.Deletion, SafeAuto = fix is { IsSafeAuto: true, IsDeletion: false } && !diagnosis.Deletion, Comparisons = diagnosis.Comparisons ?? [], Shown = diagnosis.Shown,
            Corosync = diagnosis.Corosync, Reclaim = diagnosis.Reclaim, Zfs = diagnosis.Zfs, Wear = diagnosis.Wear, Realm = diagnosis.Realm, StorageNodes = diagnosis.StorageNodes,
            Repos = diagnosis.Repos ?? [], QDevice = diagnosis.QDevice, RootTotp = diagnosis.RootTotp, OtherAccounts = diagnosis.OtherAccounts,
            OtherAccountsCount = diagnosis.OtherAccountsCount, Zones = diagnosis.Zones ?? [], Migrations = diagnosis.Migrations,
            NoMaintenanceKey = diagnosis.NoMaintenanceKey, Arrival = diagnosis.Arrival,
            PoolSites = diagnosis.PoolSites, ZfsArc = diagnosis.ZfsArc, LeftOff = diagnosis.LeftOff
        };
    }

    public async Task<OperationResult?> ApplyAsync(AppUser user, string targetId, string check, string? subject, CancellationToken ct, string? shown = null)
    {
        if (registry.Find(check) is not { IsExisting: false } fix || await FindAsync(user, targetId, check, subject, ct) is not { } context)
            return null;
        EnsureAllowed(user, targetId, fix, subject);
        // Console of the action: output of the script commands run by the action, returned folded in the dialog.
        var console = HealthFixOutput.Start();
        OperationResult result;
        try
        {
            result = await fix.ApplyAsync(context with { Shown = shown }, ct);
        }
        finally
        {
            // Console closed before Health is rerun in the background: its safe actions done on their own do not inherit this action's console.
            HealthFixOutput.Stop();
        }

        // Item fixed: it disappears at the rerun check; a job reruns Health itself when it ends (HealthAfterChange.AfterJob).
        afterChange.Request(targetId);
        return console.Text is { } output ? result with { Output = output } : result;
    }

    public async Task<RootTotpSecretDto?> StartRootTotpAsync(AppUser user, string targetId, CancellationToken ct)
    {
        if (registry.Find(HealthCheckIds.TwoFactor) is not AccountTwoFactorFix fix || await FindAsync(user, targetId, HealthCheckIds.TwoFactor, null, ct) is not { } context)
            return null;
        EnsureAllowed(user, targetId, fix);
        return await fix.StartRootTotpAsync(context, ct);
    }

    public async Task<RootTotpResultDto?> ApplyRootTotpAsync(AppUser user, string targetId, RootTotpRequest request, CancellationToken ct)
    {
        if (registry.Find(HealthCheckIds.TwoFactor) is not AccountTwoFactorFix fix || await FindAsync(user, targetId, HealthCheckIds.TwoFactor, null, ct) is not { } context)
            return null;
        EnsureAllowed(user, targetId, fix);
        var result = await fix.ApplyRootTotpAsync(context, request, ct);
        afterChange.Request(targetId);
        return result;
    }

    /// <summary>
    ///     The item is read with "Infrastructure"; the action requires "Node maintenance" on THIS datacenter (the datacenter is in the
    ///     query, which the function filter does not check), then the right of the action taken up.
    /// </summary>
    private void EnsureAllowed(AppUser user, string targetId, IHealthFix fix, string? subject = null)
    {
        // A PBS item: the id is that of the server, never of a datacenter; the PBS right is checked on THIS server (or the datastore of the GC
        // or owner item), not "Node maintenance".
        if (fix.Right is { Function: Capabilities.PbsOperate } pbsRight)
        {
            var operate = access.Scope(Capabilities.PbsOperate);
            var covered = operate.CoversPbs(targetId)
                          || (fix is PbsGcFix or PbsOwnerFix && !string.IsNullOrEmpty(subject) && operate.CoversDatastore(targetId, subject));
            if (!pbsRight.Roles.Split(',').Any(role => user.Roles.Contains(role, StringComparer.Ordinal)) || !covered
                || !access.Scope(Capabilities.Pbs).IsEverything)
                throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied,
                    FunctionCatalog.Find(Capabilities.PbsOperate)?.Label ?? Capabilities.PbsOperate, targetId));
            return;
        }

        if (!access.Scope(Capabilities.NodesMaintenance).CoversDatacenter(targetId))
            throw ApiException.Forbidden(Denied(Capabilities.NodesMaintenance, targetId));
        if (fix.Right is { } right && !Covers(user, access, right, targetId))
            throw ApiException.Forbidden(Denied(right.Function, targetId));
    }

    /// <summary>Right of an action taken up: one of its roles, and its function on THIS datacenter (not the role alone).</summary>
    internal static bool Covers(AppUser user, IAccessContext access, HealthFixRight right, string datacenterId) =>
        right.Roles.Split(',').Any(role => user.Roles.Contains(role, StringComparer.Ordinal)) && access.Scope(right.Function).CoversDatacenter(datacenterId);

    private async Task<bool> IsPbsAsync(string targetId, CancellationToken ct) => await pbsServers.GetAsync(targetId, ct) is not null;

    private static string Denied(string function, string targetId) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(function)?.Label ?? function,
            string.Format(CultureInfo.CurrentCulture, Messages.Roles_Scope_Datacenter, targetId));

    public async Task<int> RunSafeFixesAsync(CancellationToken ct)
    {
        if (!settings.GetBoolean(HealthSettings.SafeFixesAuto))
            return 0;
        // Done on its own, outside any dialog: no console (nor that of an action from which this background flow may have started).
        HealthFixOutput.Stop();
        var window = TimeSpan.FromHours(settings.GetInteger(HealthSettings.SafeFixesWindowHours));
        var lines = new List<string>();
        var sections = await health.CurrentSectionsAsync(ct);
        var waits = await datacenters.GetAutomaticWaitsAsync(ct);
        foreach (var section in sections.Where(s => !waits.ContainsKey(s.Id)))
        {
            foreach (var finding in section.Findings)
            {
                if (finding.Check is not { } check || registry.Find(check) is not { IsExisting: false } fix)
                    continue;
                var key = HealthAutoFixRules.Key(section.Id, check, finding.Subject);
                var now = time.GetUtcNow();
                if (!HealthAutoFixRules.ShouldRun(true, fix.IsSafeAuto, fix.IsDeletion, _LastAuto.TryGetValue(key, out var last) ? last : null, now, window))
                    continue;
                _LastAuto[key] = now;
                lines.Add(await RunOneAsync(fix, new HealthFixContext(AppUser.System, section.Id, finding, Auto: true), section.Name,
                    await SystemArmedAsync(section, ct), ct));
            }
        }

        if (lines.Count > 0)
            await ReportAsync(lines);
        return lines.Count;
    }

    /// <summary>
    ///     Would the veto let the system user through on this block? Same reading as the veto (protection read again, block gone = Production):
    ///     armed by default in Test, never armed in Production.
    /// </summary>
    private async Task<bool> SystemArmedAsync(HealthSectionDto section, CancellationToken ct)
    {
        IEndpointRepository repository = section.Kind == HealthSectionKind.Pbs ? pbsServers : datacenters;
        return await repository.GetAsync(section.Id, ct) is { } current && arming.IsArmed(AppUser.System.Id, current);
    }

    /// <summary>
    ///     A safe action done on its own: diagnosis, action, audit and report line. Production block without arming: the veto would
    ///     refuse it, it is not attempted (nor audited as failed) and the line says to do it from Health.
    /// </summary>
    private async Task<string> RunOneAsync(IHealthFix fix, HealthFixContext context, string targetName, bool armed, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        var gesture = context.Check;
        string? error = null;
        if (!armed)
        {
            try
            {
                gesture = (await fix.DiagnoseAsync(context, ct)).Gesture ?? gesture;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Santé : diagnostic illisible ({Check} sur {Target})", context.Check, context.TargetId);
            }

            return string.Format(CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Line, targetName, context.Finding.Title, gesture, Messages.Sante_AutoFix_NotArmed);
        }

        try
        {
            var diagnosis = await fix.DiagnoseAsync(context, ct);
            gesture = diagnosis.Gesture ?? gesture;
            // A reason not to act (token without rights, full datastore, full target): neither action nor failed audit, the line says so.
            if (diagnosis.Blocker is { } blocker)
                return string.Format(CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Line, targetName, context.Finding.Title, gesture,
                    string.Format(CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Blocked, blocker));
            await fix.ApplyAsync(context, ct);
            afterChange.Request(context.TargetId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = ex.Message;
            logger.LogWarning(ex, "Santé : geste sûr fait seul en échec ({Check} sur {Target})", context.Check, context.TargetId);
        }

        await audit.LogAsync(AppUser.System, AuditActions.HealthAutoFix, AuditEntityTypes.HealthAlert, HealthAutoFixRules.Key(context.TargetId, context.Check, context.Subject),
            new AuditContext
            {
                EntityName = context.Finding.Title, Success = error is null, Duration = time.GetUtcNow() - started,
                Details = error is null ? $"auto : {gesture}" : $"auto : {gesture} : {error}"
            });
        return string.Format(CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Line, targetName, context.Finding.Title, gesture,
            error is null ? Messages.Sante_AutoFix_Done : Messages.Sante_AutoFix_Failed);
    }

    private async Task ReportAsync(IReadOnlyList<string> lines)
    {
        try
        {
            await notifications.NotifyItAsync(() => new NotificationText(string.Format(CultureInfo.CurrentCulture, Messages.Sante_AutoFix_Subject, lines.Count),
                string.Join("\n", lines)), null, false, new NotificationLink("health", null, "/health"), AppUser.System);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Santé : compte rendu des gestes sûrs faits seuls impossible");
        }
    }
}

/// <summary>At each new Health result: safe actions done on their own (one run at a time).</summary>
internal sealed class HealthSafeFixer(IHealthService health, IHealthFixService fixes, IHostApplicationLifetime lifetime, ILogger<HealthSafeFixer> logger)
    : IHostedService
{
    private int _Running;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        health.ResultChanged += OnResult;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        health.ResultChanged -= OnResult;
        return Task.CompletedTask;
    }

    private void OnResult() => _ = RunAsync(lifetime.ApplicationStopping);

    private async Task RunAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _Running, 1) == 1)
            return;
        try
        {
            await fixes.RunSafeFixesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Santé : gestes sûrs faits seuls impossibles");
        }
        finally
        {
            Volatile.Write(ref _Running, 0);
        }
    }
}
