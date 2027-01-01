using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Connectors;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public interface IHealthService
{
    /// <summary>
    ///     Last result, limited to what the person sees (no call to Proxmox); <paramref name="refresh" />: first reruns all
    ///     the checks (manual run, which joins the one in progress) and waits for its end. Kept for the existing callers:
    ///     prefer <see cref="GetLastAsync" /> and <see cref="RefreshAsync" />.
    /// </summary>
    Task<HealthReportDto> GetReportAsync(AppUser user, bool refresh, CancellationToken ct);

    /// <summary>Last kept result (in memory, restored from the database at startup), limited to what the person sees: no call to Proxmox.</summary>
    Task<HealthReportDto> GetLastAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Reruns all the checks, or those of one datacenter / PBS server (<paramref name="targetId" />): joins the run in
    ///     progress if it covers it, otherwise goes right after it; waits for the end and returns the new result. "All" means the blocks
    ///     the person sees: a restricted caller only reruns their own.
    /// </summary>
    Task<HealthReportDto> RefreshAsync(AppUser user, string? targetId, CancellationToken ct);

    /// <summary>
    ///     Summary per visible datacenter / PBS server (items by severity, date of the last check, link to the filtered Health
    ///     page): for the dashboard widget and the Datacenters page, which never rerun the checks.
    /// </summary>
    Task<IReadOnlyList<HealthSummaryDto>> GetSummaryAsync(AppUser user, CancellationToken ct);

    /// <summary>Run in progress (progress), last complete run and next automatic run, without filter (scheduler).</summary>
    HealthStatusDto GetStatus();

    /// <summary>
    ///     State seen by the person: for a restricted caller (some datacenters, or not the PBS), runs reduced to their blocks
    ///     (progress and counters recomputed, requester hidden if the run touched something else).
    /// </summary>
    Task<HealthStatusDto> GetStatusAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Latest runs (headers), most recent first: <paramref name="count" /> at most (0: all the kept ones). For a
    ///     restricted caller: runs outside their scope hidden, the others reduced to their blocks.
    /// </summary>
    Task<IReadOnlyList<HealthRunDto>> GetHistoryAsync(AppUser user, int count, CancellationToken ct);

    /// <summary>Automatic run of all the checks (scheduler): at startup or at the interval.</summary>
    Task RunAutomaticAsync(HealthTrigger trigger, CancellationToken ct);

    /// <summary>
    ///     Reruns in the background the checks of a datacenter after an action that changes the checked state (lock removed, node added or removed,
    ///     maintenance finished, VM deleted): without waiting, one run at a time, without changing the scheduled deadline.
    /// </summary>
    void RefreshAfterChange(string datacenterId);

    /// <summary>End of the last check of this datacenter or PBS server if it found it unreachable, otherwise null.</summary>
    DateTimeOffset? UnreachableAt(string targetId);

    /// <summary>End of the last check of this datacenter if it found a failed or stopped service, otherwise null.</summary>
    DateTimeOffset? ServiceFailedAt(string targetId);

    /// <summary>Restores the last result kept in the database (only once; reads and runs wait for it).</summary>
    Task InitializeAsync(CancellationToken ct);

    /// <summary>
    ///     All the findings of the last result, without filter or ignored alerts (notification engine), with their texts in each
    ///     language: <see cref="HealthTexts.InLanguage(HealthFindingDto, string)" /> at the time of writing them.
    /// </summary>
    Task<IReadOnlyList<HealthFindingDto>> CurrentFindingsAsync(CancellationToken ct);

    /// <summary>Findings of the last result removed by an ignored alert in force: never "restored" for the engine, rows kept hidden in the bell.</summary>
    Task<IReadOnlyList<HealthFindingDto>> IgnoredFindingsAsync(CancellationToken ct);

    /// <summary>Blocks of the last result (datacenter or PBS and their findings), without filter or ignored alerts: safe actions done on their own.</summary>
    Task<IReadOnlyList<HealthSectionDto>> CurrentSectionsAsync(CancellationToken ct);

    /// <summary>A new result has just been recorded (the next deadline may have changed).</summary>
    event Action? ResultChanged;

    /// <summary>
    ///     "Ignore" decisions in force then the most recent finished ones (setting), limited to what the person sees ("everywhere":
    ///     visible to all).
    /// </summary>
    Task<IReadOnlyList<HealthDecisionDto>> GetDecisionsAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Ignores an alert of the last result (found by its key): on its object ("Node maintenance" on its datacenter), or its
    ///     check type everywhere (<paramref name="everywhereAllowed" />: administrator). Traced in the audit.
    /// </summary>
    Task<HealthDecisionDto> IgnoreAsync(AppUser user, HealthIgnoreRequest request, bool everywhereAllowed, CancellationToken ct);

    /// <summary>
    ///     Pauses the alert with key <paramref name="key" /> for <paramref name="duration" /> (fallback URL of a node that is off): same
    ///     "Ignore" decision on this object, reason "planned", which raises the alert at its deadline if the cause is still there.
    /// </summary>
    Task<HealthDecisionDto> PauseAsync(AppUser user, string key, TimeSpan duration, CancellationToken ct);

    /// <summary>
    ///     DR capacity: accepts as a known risk a VM that would stay stopped if its host went down ("Ignore" decision of Health,
    ///     check <see cref="PraView.Check" />), mandatory reason. Same rights as ignoring an alert of its datacenter; traced in the audit.
    /// </summary>
    Task<HealthDecisionDto> IgnorePraRiskAsync(AppUser user, PraIgnoreRequest request, CancellationToken ct);

    /// <summary>Reactivates an ignored alert (end of the decision in force), same rights as to ignore it. Traced in the audit.</summary>
    Task<HealthDecisionDto> ReactivateAsync(AppUser user, long id, bool everywhereAllowed, CancellationToken ct);
}

/// <summary>
///     "Health" page: what needs a look, named and clickable. The checks
///     run at startup then every N hours (<see cref="HealthScheduler" />) or on demand, never at reading
///     (HealthService.Runs.cs). Each datacenter / PBS server, and in each one each check, is isolated: an unexpected exception
///     gives "check not possible: reason" (and a log) without preventing the rest. Thresholds: Settings page (<see cref="HealthSettings" />).
/// </summary>
internal sealed partial class HealthService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IBackupInventoryReader backupReader,
    IToolsService tools,
    IPbsService pbs,
    IPbsWriterService pbsWriters,
    INodeTuningService tuning,
    ISettingsService settings,
    IHealthRunRepository runs,
    IHealthDecisionRepository decisions,
    IAuditService audit,
    IHubNotifier hub,
    INotificationService notifications,
    INotificationRulesService notificationRules,
    IHostApplicationLifetime lifetime,
    IAccessContext access,
    IGatusClient gatus,
    IWebCertificateStore webCertificate,
    UsagePeakCache peaks,
    IRelocationStore relocations,
    IIpmiCertificateStore ipmiCertificates,
    IManagementCardProbe cardProbe,
    TimeProvider time,
    ILogger<HealthService> logger,
    CephPoolQuotaReader? cephQuotas = null,
    IEnumerable<IHealthContribution>? contributions = null,
    IAuditRepository? auditLog = null,
    Wilco.Api.Services.PublicAddress.IPublicAddress? publicAddress = null,
    IReverseProxyService? reverseProxies = null,
    IHaPutBackStore? haPutBacks = null,
    IEtatWilcoService? etatWilco = null,
    Wilco.Api.Services.Connexion.IDepartedTasks? departedTasks = null,
    Wilco.Api.Portail.Annuaire.IClientDirectoryProvisioner? clientDirectory = null,
    Wilco.Api.Integrations.ITestMailboxProbe? testMailbox = null,
    ITaskArchiveStore? taskArchive = null,
    CephLatencyCache? cephLatency = null,
    IReportHistory? reportHistory = null,
    IDiskEncryptionService? diskEncryption = null,
    IWallService? walls = null,
    ICoffreSecours? vaultRescue = null,
    IBackupsReportService? backupsReport = null) : IHealthService
{
    /// <summary>Family of the items about the entry URLs (main and fallback) of a datacenter or PBS.</summary>
    private static string EntryPointCategory => Messages.Sante_Category_EntryPoint;

    // Thresholds read at each check: a change in the Settings page applies at the next run.
    private double StorageWarning => settings.GetInteger(HealthSettings.StorageWarningPercent) / 100.0;

    /// <summary>Never below the warning threshold.</summary>
    private double StorageCritical => Math.Max(StorageWarning, settings.GetInteger(HealthSettings.StorageCriticalPercent) / 100.0);

    /// <summary>RAM of a node: same advised value as the dashboard line.</summary>

    private double NodeCpuWarning => settings.GetInteger(HealthSettings.NodeCpuPercent) / 100.0;

    /// <summary>RAM gap between nodes beyond which a rebalancing is suggested.</summary>
    private double RamImbalanceInfo => settings.GetInteger(HealthSettings.RamImbalancePoints) / 100.0;

    private int BackupMaxAgeDays => (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays);

    /// <summary>Age (h) of a late backup: the red threshold of the badge of a VM page, shared.</summary>
    private int BackupLateHours => (int)settings.GetInteger(FicheVmSettings.BackupCriticalHours);
    private int CertificateWarningDays => (int)settings.GetInteger(HealthSettings.CertificateWarningDays);

    /// <summary>Never above the warning threshold.</summary>
    private int CertificateCriticalDays => (int)Math.Min(CertificateWarningDays, settings.GetInteger(HealthSettings.CertificateCriticalDays));

    private int FailedTasksHours => (int)settings.GetInteger(HealthSettings.FailedTasksHours);

    /// <summary>
    ///     Link to the inventory filtered on the VMs of an item (links "/datacenters/{dc}/vms/{vmid}" of its elements), if they
    ///     are all in the same datacenter.
    /// </summary>
    internal static string? InventoryLink(IReadOnlyList<HealthItemDto> items)
    {
        var vms = items.Select(i => i.Link is null ? null : GuestLinkRegex().Match(i.Link)).Where(m => m is { Success: true })
            .Select(m => (Dc: m!.Groups[1].Value, VmId: m.Groups[2].Value)).Distinct().ToList();
        if (vms.Count == 0 || vms.Select(v => v.Dc).Distinct(StringComparer.Ordinal).Count() > 1)
            return null;
        // The datacenter stays as it is in the links (address name, already escaped): the inventory accepts the name as well as the identifier.
        return $"/inventory?dc={vms[0].Dc}&ids={string.Join(',', vms.Select(v => v.VmId))}";
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^/datacenters/([^/?]+)/vms/(\d+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex GuestLinkRegex();

    /// <summary>Node page ("/datacenters/{dc}/nodes/{nœud}"), at the wanted tab (summary by default).</summary>
    internal static string NodeLink(string datacenterId, string node, string? tab = null) => AppLinks.Node(datacenterId, node, tab);

    /// <summary>
    ///     Secondary link of a "Node" item (the main one leads to the node page): badge to the inventory limited to the node, to act
    ///     on its VMs (bulk actions). Its link is not that of a VM: it does not go into <see cref="InventoryLink" />.
    /// </summary>
    internal static HealthItemDto NodeInventoryItem(string datacenterId, string node) => new()
    {
        Label = string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeInventory, node),
        Link = AppLinks.NodeInventory(datacenterId, node),
        Note = Messages.Sante_NodeInventoryNote
    };

    /// <summary>
    ///     All the checks of a datacenter. The overview (reachable or not) conditions the rest: if it throws, the
    ///     whole block is "impossible" (<see cref="CheckTargetAsync" />); then each check is isolated.
    /// </summary>
    private async Task<(List<HealthFindingDto> Findings, List<LocalText> Skipped)> CheckDatacenterAsync(DatacenterRecord dc, CancellationToken ct)
    {
        var findings = new List<HealthFindingDto>();
        var skipped = new List<LocalText>();
        var guard = new CheckGuard(dc.Name, skipped, logger, ct);
        var link = AppLinks.Datacenter(dc.Id);

        // Texts written in each language from the same readings (HealthTexts): Health runs in the background, with nobody behind it.
        void Add(AlertId alert, HealthSeverity severity, Func<string> category, Func<string> title, Func<string?>? detail = null, string? target = null,
            Func<IReadOnlyList<HealthItemDto>>? items = null, double? value = null) =>
            findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
            {
                Severity = severity, Category = category(), Title = title(), Detail = detail?.Invoke(), DatacenterName = dc.Name, Link = target ?? link,
                Items = items?.Invoke() ?? [], Check = alert.Check, Subject = alert.Subject, Value = value
            }));

        // Whole-application items (carried by the first datacenter): read before reachability, otherwise they would disappear (as
        // fixed) as long as this datacenter does not answer, at the very moment Health is read.
        await guard.RunAsync(() => "Gatus", () => CheckGatusAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Category_Certificates, () => CheckWebCertificateAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Category_Certificates, () => CheckClientDirectorySecretAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Check_PublicUrl, () => CheckPublicUrlAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Check_TestMailbox, () => CheckTestMailboxAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Category_ReverseProxy, () => CheckReverseProxyApiAsync(dc, findings, ct));
        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, () => CheckWilcoStateAsync(dc, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, () => CheckStoppedTasksAsync(dc, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, () => CheckVaultRescueAsync(dc, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, () => CheckReportHistoryAsync(dc, Add, ct));

        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, async () => findings.AddRange(await CheckAutomaticTasksAsync(dc, ct)));

        var overview = await inventory.GetOverviewAsync(dc.Id, AppUser.System, ct);
        if (!overview.Health.Reachable)
        {
            // A single critical "unreachable since", the previous items kept and marked "data from", actions suspended.
            var previous = PreviousSection(dc.Id);
            var since = HealthUnreachableRules.Since(previous, Now());
            Add(new(HealthCheckIds.DatacenterUnreachable), HealthSeverity.Critical, () => Messages.Sante_Category_Datacenter,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_UnreachableSince, dc.Name, DisplayFormat.DateTimeMinutes(since)),
                () => overview.Health.Error?.Message,
                ProxmoxValidator.IsUnverified(dc.VerifyTls, dc.TlsFingerprint, dc.TlsCaCertificate) ? AppLinks.AcceptCertificate(dc.Id) : null);
            return (HealthUnreachableRules.Carry(findings, previous, since, HealthCheckIds.AppWide), skipped);
        }

        if (overview.Health.Quorate == false)
            Add(new(HealthCheckIds.QuorumLost), HealthSeverity.Critical, () => Messages.Sante_Category_Datacenter,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_QuorumLost, overview.Health.ClusterName));

        await guard.RunAsync(() => Messages.Sante_Check_EntryPoints, async () => findings.AddRange(await CheckEntryPointsAsync(dc, link, ct)));
        guard.Run(() => Messages.Sante_Check_Nodes, () => CheckNodes(dc, overview.Nodes, Add));
        guard.Run(() => Messages.Sante_Check_NodeStats, () => CheckNodeStats(dc, overview.Nodes, Add));
        guard.Run(() => Messages.Sante_Check_NodePeaks, () => CheckNodePeaks(dc, overview.Nodes, Add, skipped));
        // A "pbs" storage that writes to a PBS declared here has no fill item of its own: that of the PBS datastore is enough
        // (otherwise the same alert came up once from the PBS and once from each datacenter that writes to it).
        var onKnownPbs = await StoragesOnKnownPbsAsync(dc.Id, ct);
        guard.Run(() => Messages.Sante_Check_Storages, () => CheckStorages(overview.Storages.Where(s => !onKnownPbs.Contains(s.Storage)).ToList(), Add));
        guard.Run(() => Messages.Sante_Check_Ha, () =>
        {
            foreach (var ha in overview.HaResources.Where(h => h.CrmState is "error" or "fence" or "recovery"))
                Add(new(HealthCheckIds.HaError, ha.Sid), HealthSeverity.Critical, () => Messages.Sante_Category_Ha,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_HaError, ha.Sid, ha.CrmState), () => ha.Node, $"{link}/vms/{ha.VmId}?tab=ha");
        });

        // VM taken out of HA by wilco and not put back: excluding put-backs in progress in this process (maintenance migration).
        if (haPutBacks is not null)
            await guard.RunAsync(() => Messages.Sante_Check_HaPutBack, async () =>
            {
                foreach (var pending in (await haPutBacks.ListAsync(dc.Id, ct)).Where(p => !haPutBacks.Held(p.DatacenterId, p.VmId)))
                    Add(new(HealthCheckIds.HaPutBack, pending.Options.Sid), HealthSeverity.Critical, () => Messages.Sante_Category_Ha,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_HaPutBack, pending.Options.Sid,
                            DisplayFormat.DateTimeMinutes(pending.CreatedAt)), () => pending.UserEmail, $"{link}/vms/{pending.VmId}?tab=ha");
            });

        var reader = clients.CreateReader(dc);
        IReadOnlyList<GuestSummary> guests = [];
        await guard.RunAsync(() => Messages.Sante_Check_Locks, async () =>
        {
            guests = await inventory.GetGuestsAsync(dc, ct);
            foreach (var locked in UnexplainedLocks(guests, await RunningTasksAsync(reader, guests, ct), await KeptAfterRelocationAsync(dc, guests, ct)))
                Add(new(HealthCheckIds.VmLocked, locked.VmId.ToString(CultureInfo.InvariantCulture)), HealthSeverity.Warning, () => Messages.Sante_Category_Vm,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Locked, locked.Name, locked.VmId, locked.Lock),
                    locked.Lock == GuestLockRules.Rollback ? () => Messages.Lock_RollbackHalfway : null, $"{link}/vms/{locked.VmId}");
        });
        guard.Run(() => Messages.Sante_Check_DuplicateNames, () => CheckDuplicateNames(link, guests, Add));
        await guard.RunAsync(() => Messages.Sante_Check_Token, () => CheckTokenExpiryAsync(reader, dc, Add, ct));
        // Module checks (IHealthContribution, registered by default), each isolated.
        foreach (var contribution in contributions ?? [])
            await guard.RunAsync(() => contribution.Name, () => contribution.CheckDatacenterAsync(dc, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Snapshots, () => CheckOldSnapshotsAsync(reader, dc, guests, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_BackupExclusions, () => CheckBackupExclusionsAsync(reader, dc, guests, Add, skipped, ct));

        guard.Run(() => Messages.Sante_Check_Balloon, () => CheckBalloon(dc, overview.Nodes, guests, Add));
        guard.Run(() => Messages.Sante_Check_RamAssigned, () => CheckRamAssigned(dc, overview.Nodes, guests, Add));

        CapacityReportDto? capacity = null;
        await guard.RunAsync(() => Messages.Sante_Check_Capacity, async () =>
        {
            capacity = await tools.CapacityAsync(dc.Id, ct);
            CheckCapacity(dc, capacity, NodeStatsRules.Unreadable(overview.Nodes).Count > 0, Add);
        });

        await CheckResilienceAsync(dc, overview.Nodes, guests, capacity, Add, skipped, guard, ct);

        await guard.RunAsync(() => Messages.Sante_Check_Tasks, () => CheckTasksAsync(reader, dc, guests, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Backups, () => CheckBackupsAsync(reader, dc, overview.Nodes, guests, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_BackupJobs, () => CheckBackupJobsAsync(reader, dc, overview.Nodes, guests, overview.Storages, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Certificates, () => CheckCertificatesAsync(reader, dc, overview.Nodes, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_NodeIoWait, () => CheckIoWaitAsync(reader, dc, overview.Nodes, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Ceph, () => CheckCephAsync(dc, overview.Nodes, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Governor, () => CheckGovernorAsync(dc, overview.Nodes, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_DiskEncryption, () => CheckDiskEncryptionAsync(dc, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_SshScript, () => CheckSshScriptAsync(dc, overview.Nodes, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_Services,
            () => CheckNodeServicesAsync(reader, dc, overview.Nodes, overview.Health.ClusterName is not null, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_SdnPending, () => CheckSdnPendingAsync(reader, dc, Add, skipped, ct));
        await guard.RunAsync(() => Messages.Sante_Check_SdnAudit, () => CheckSdnAuditAsync(reader, dc, overview.Nodes, Add, logger, ct));
        // Host consistency, PBS storages and 2FA (HealthService.Hotes.cs).
        await guard.RunAsync(() => Messages.Sante_Check_Hosts, () => CheckHostsAsync(reader, dc, overview.Nodes, Add, skipped, guard, ct));
        await guard.RunAsync(() => Messages.Sante_Check_PbsStorages, () => CheckPbsStoragesAsync(reader, dc, overview.Nodes, overview.Storages, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_TwoFactor, () => CheckTwoFactorAsync(reader, dc, Add, skipped, ct));
        // The cards first: a reading that sees another certificate notes it, and the next item shows it from this pass on.
        await guard.RunAsync(() => Messages.Sante_Check_ManagementCards, () => CheckManagementCardsAsync(dc, Add, ct));
        await guard.RunAsync(() => Messages.Sante_Check_IpmiCertificate, () => CheckIpmiCertificatesAsync(dc, Add, ct));
        return (findings, skipped);
    }

    /// <summary>
    ///     "IPMI certificate changed": the IPMI presented a certificate other than the retained one, the connection was refused before
    ///     sending the password (noted and audited by <see cref="IIpmiCertificateStore" />). Critical; action <see cref="IpmiCertificateAcceptFix" />.
    /// </summary>
    private async Task CheckIpmiCertificatesAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        foreach (var row in await ipmiCertificates.ChangedAsync(dc.Id, ct))
        {
            add(new(HealthCheckIds.IpmiCertificate, row.Node), HealthSeverity.Critical, () => Messages.Sante_Category_Hardware,
                () => Messages.Sante_Ipmi_Certificate_Title, () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_Ipmi_Certificate_Detail, row.Node), NodeLink(dc.Id, row.Node));
        }
    }

    /// <summary>
    ///     "Management card unreachable": one power reading per registered card (Redfish or IPMI), without retaining or
    ///     writing anything; on error, one warning per node (address, password, cable) with the Test button of the page. A card whose
    ///     certificate has changed already has its item (<see cref="HealthCheckIds.IpmiCertificate" />): no duplicate.
    /// </summary>
    private async Task CheckManagementCardsAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        var changed = (await ipmiCertificates.ChangedAsync(dc.Id, ct)).Select(r => r.Node).ToHashSet(StringComparer.Ordinal);
        var results = await cardProbe.ProbeAsync(dc, changed, ct);
        foreach (var (node, error) in results.Where(r => r.Error is not null).OrderBy(r => r.Node, StringComparer.Ordinal))
            add(new(HealthCheckIds.ManagementCard, node), HealthSeverity.Warning, () => Messages.Sante_Category_Hardware,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_ManagementCard_Title, node),
                () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_ManagementCard_Detail, error), NodeLink(dc.Id, node));
    }

    /// <summary>
    ///     "Gatus unreachable": a single item for the whole application, carried by the first block of the page but without a datacenter
    ///     name ("Gatus" category, common); its action is "Read again" (<see cref="GatusReadFix" />) and the link to the setting. Never blocks
    ///     the rest.
    /// </summary>
    private async Task CheckGatusAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc) || await gatus.CheckHealthAsync(ct) is not { } finding)
            return;
        findings.Add(HealthTexts.InEachLanguage(() => finding with { Title = Messages.Health_Gatus_Down, DatacenterName = null }));
    }

    /// <summary>
    ///     HTTPS certificate of the interface (passed on by the interface itself, never probed by the API): "Interface self-signed" (warning) and
    ///     "expiry close" (at the certificate thresholds of Health, critical below the critical threshold or once expired). A single set of items for
    ///     the whole application, carried by the first block like Gatus; the link leads to Administration › Certificates (import or enable ACME).
    /// </summary>
    private async Task CheckWebCertificateAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc) || await webCertificate.GetAsync(ct) is not { } state)
            return;
        var now = Now();
        var days = WebCertificateRules.DaysLeft(state.NotAfter, now);
        string Date() => state.NotAfter.ToString("d", CultureInfo.CurrentCulture);
        void Add(string check, HealthSeverity severity, Func<string> title, Func<string> detail) =>
            findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
            {
                Severity = severity, Check = check, Category = Messages.Sante_Category_Certificates, Title = title(), Detail = detail(), Link = "/certificates"
            }));

        foreach (var kind in WebCertificateRules.Evaluate(state, now, CertificateWarningDays))
            switch (kind)
            {
                case WebCertificateFinding.SelfSigned:
                    Add(HealthCheckIds.WebCertificateSelfSigned, HealthSeverity.Warning, () => Messages.Health_WebCertificate_SelfSigned,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_WebCertificate_SelfSigned_Detail, state.Subject));
                    break;
                case WebCertificateFinding.Expired:
                    Add(HealthCheckIds.WebCertificateExpiry, HealthSeverity.Critical, () => Messages.Health_WebCertificate_Expired,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_WebCertificate_Expired_Detail, state.Subject, Date()));
                    break;
                default:
                    Add(HealthCheckIds.WebCertificateExpiry, days < CertificateCriticalDays ? HealthSeverity.Critical : HealthSeverity.Warning,
                        () => Messages.Health_WebCertificate_Expiring,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_WebCertificate_Expiring_Detail, state.Subject,
                            Words.N(days, Messages.Words_Day, Messages.Words_Days), Date()));
                    break;
            }
    }

    /// <summary>
    ///     Secret of the client portal application (client directory): warning N days before its end (setting, 30 by default),
    ///     critical once expired. A single item for the whole application, carried by the first block like Gatus; the link leads to the card.
    /// </summary>
    private async Task CheckClientDirectorySecretAsync(DatacenterRecord dc, List<HealthFindingDto> findings, CancellationToken ct)
    {
        if (clientDirectory is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc)
            || await clientDirectory.StateAsync(ct) is not { HasClientSecret: true, SecretExpiresAt: { } end })
            return;
        var days = (int)Math.Floor((end - Now()).TotalDays);
        if (days > settings.GetInteger(PortailSettings.DirectorySecretWarningDays))
            return;
        string Date() => end.ToString("d", CultureInfo.CurrentCulture);
        findings.Add(HealthTexts.InEachLanguage(() => new HealthFindingDto
        {
            Severity = days < 0 ? HealthSeverity.Critical : HealthSeverity.Warning, Check = HealthCheckIds.PortailDirectorySecret,
            Category = Messages.Sante_Category_Certificates,
            Link = $"{SettingsPageRules.GroupLink(SettingGroups.Security)}#{SettingsPageRules.SectionAnchor(Text.T("Portail client"))}",
            Title = days < 0 ? Messages.Health_PortailAnnuaire_SecretExpired : Messages.Health_PortailAnnuaire_SecretExpiring,
            Detail = days < 0
                ? string.Format(CultureInfo.CurrentCulture, Messages.Health_PortailAnnuaire_SecretExpired_Detail, Date())
                : string.Format(CultureInfo.CurrentCulture, Messages.Health_PortailAnnuaire_SecretExpiring_Detail, Math.Max(0, days), Date()),
        }));
    }

    /// <summary>A PBS server: state, datastores, GC and jobs, then its entry nodes if it has several.</summary>
    private async Task<(List<HealthFindingDto> Findings, List<LocalText> Skipped)> CheckPbsServerAsync(DatacenterRecord server, CancellationToken ct)
    {
        var findings = new List<HealthFindingDto>();
        var skipped = new List<LocalText>();
        var guard = new CheckGuard(server.Name, skipped, logger, ct);
        await guard.RunAsync(() => Messages.Sante_Check_WilcoState, async () => findings.AddRange(await CheckAutomaticTasksAsync(server, ct)));
        var overview = await pbs.GetOverviewAsync(server.Id, AppUser.System, refresh: true, ct);
        var previous = overview.Reachable ? null : PreviousSection(server.Id);
        var since = HealthUnreachableRules.Since(previous, Now());
        guard.Run(() => Messages.Sante_Check_Pbs, () => findings.AddRange(HealthTexts.InEachLanguage(() => CheckPbs([overview], since))));
        // Token rights and group owners (HealthService.Pbs.cs): each check isolated like the others.
        guard.Run(() => Messages.Sante_Check_Pbs, () =>
        {
            skipped.AddRange(PbsAccessSkipped([overview]));
            findings.AddRange(HealthTexts.InEachLanguage(() => CheckPbsAccess([overview])));
        });
        await guard.RunAsync(() => Messages.Sante_Check_Pbs, async () => findings.AddRange(await CheckPbsOwnersAsync([overview], ct)));
        await guard.RunAsync(() => Messages.Sante_Check_Pbs, async () => findings.AddRange(await CheckPbsSizeDropsAsync([overview], ct)));
        if (overview is { Reachable: true })
            await guard.RunAsync(() => Messages.Sante_Check_Certificates, async () => findings.AddRange(await CheckPbsDefaultCertificateAsync(server, skipped, ct)));
        if (overview is { Reachable: true } && server.FallbackUrls.Count > 0)
            await guard.RunAsync(() => Messages.Sante_Check_EntryPoints, async () => findings.AddRange(await CheckEntryPointsAsync(server, AppLinks.Pbs(server.Id), ct)));
        // Old SSH key script on the PBS: counted as on the nodes, version read at the last contact.
        await guard.RunAsync(() => Messages.Sante_Check_SshScript, async () =>
        {
            var joined = await tuning.ScriptVersionsAsync(server.Id, ct);
            if (joined.TryGetValue(NodeSshRules.PbsNode, out var version))
                findings.AddRange(HealthTexts.InEachLanguage(() => PbsSshScriptFinding(server, version) is { } finding ? [finding] : []));
        });
        return (overview.Reachable ? findings : HealthUnreachableRules.Carry(findings, previous, since), skipped);
    }

    public DateTimeOffset? UnreachableAt(string targetId) =>
        PreviousSection(targetId) is { } last && last.Findings.Any(HealthUnreachableRules.IsUnreachable) ? last.FinishedAt : null;

    public DateTimeOffset? ServiceFailedAt(string targetId) =>
        PreviousSection(targetId) is { } last && last.Findings.Any(f => f.Check == HealthCheckIds.ServiceFailed) ? last.FinishedAt : null;

    /// <summary>Block of this datacenter or PBS at the previous check (kept in memory), null if there is none.</summary>
    private HealthSectionDto? PreviousSection(string targetId)
    {
        lock (_StateLock)
            return _Sections.GetValueOrDefault(targetId);
    }

    private void CheckNodes(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add)
    {
        // Single RAM threshold: that of the datacenter if it has one, otherwise that of the Settings; critical at the second threshold.
        var ram = settings.RamThresholds(dc);
        var cpuWarning = NodeCpuWarning;
        foreach (var node in nodes)
        {
            // Main link: the node page; the inventory limited to the node stays within reach through a badge.
            var nodeLink = NodeLink(dc.Id, node.Name);
            Func<IReadOnlyList<HealthItemDto>> inventory = () => [NodeInventoryItem(dc.Id, node.Name)];
            if (!node.Online)
            {
                add(new(HealthCheckIds.NodeOffline, node.Name), HealthSeverity.Critical, () => Messages.Sante_Category_Node,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeOffline, node.Name),
                    null, nodeLink, inventory);
            }
            else
            {
                var mem = DisplayFormat.Ratio(node.MemUsed, node.MemTotal);
                if (RamThresholdRules.Severity(mem, ram) is { } severity)
                    add(new(HealthCheckIds.NodeRam, node.Name), severity, () => Messages.Sante_Category_Node,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeRam, node.Name, DisplayFormat.Percent(mem)),
                        null, nodeLink, inventory);
                if (node.CpuUsage >= cpuWarning)
                    add(new(HealthCheckIds.NodeCpu, node.Name), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeCpu, node.Name,
                        DisplayFormat.Percent(node.CpuUsage)), null, nodeLink, inventory);
            }
        }
    }

    /// <summary>
    ///     Assigned RAM (RamAssignedRules): node whose running VMs have more configured RAM than its physical RAM (threshold in settings,
    ///     100 % by default). One warning per node, its largest VMs listed.
    /// </summary>
    private void CheckRamAssigned(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, AddFinding add)
    {
        if (guests.Count == 0)
            return;
        var percent = (int)settings.GetInteger(HealthSettings.NodeRamAssignedPercent);
        foreach (var over in RamAssignedRules.Over(nodes, guests, percent / 100.0))
            add(new(HealthCheckIds.NodeRamAssigned, over.Node), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
                () => RamAssignedRules.Title(over, percent),
                () => RamAssignedRules.Detail(over), NodeLink(dc.Id, over.Node),
                () => [.. over.Largest.Select(g => new HealthItemDto { Label = g.Name, Link = AppLinks.Guest(dc.Id, g.VmId), Note = DisplayFormat.Bytes(g.MemTotal) })],
                over.Ratio);
    }

    /// <summary>
    ///     Online nodes that Proxmox returns without statistics (neither CPU nor RAM): the token does not have <c>Sys.Audit</c> on
    ///     <c>/nodes/&lt;nœud&gt;</c>, most often because of an ACL left on <c>/nodes</c>. One warning per datacenter, nodes
    ///     listed, cause and commands of the remedy in detail; it leads to the API tokens guide.
    /// </summary>
    private static void CheckNodeStats(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add)
    {
        var unreadable = NodeStatsRules.Unreadable(nodes);
        if (unreadable.Count == 0)
            return;
        add(new(HealthCheckIds.NodeStats), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeStatsUnreadable, unreadable.Count, nodes.Count(n => n.Online)),
            () => NodeStatsRules.Detail(dc.TokenId, unreadable[0].Name), TokenLink(dc),
            () => unreadable.Select(n => new HealthItemDto { Label = n.Name, Link = NodeLink(dc.Id, n.Name), Note = Messages.Sante_NodeStatsNote }).ToList());
    }

    /// <summary>
    ///     Peaks of the period (NodePeakRules): online node whose CPU, RAM or system disk exceeded its threshold, even if it has come back down.
    ///     Read in the histories kept in the background (UsagePeakCache): no extra reading from Proxmox; not read yet (just after a
    ///     startup), the check is reported as not done and their reading requested.
    /// </summary>
    private void CheckNodePeaks(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, List<LocalText> skipped)
    {
        if (!settings.GetBoolean(HealthSettings.NodePeakEnabled))
            return;
        var online = nodes.Where(n => n is { Online: true, StatsUnavailable: false }).ToList();
        if (online.Count == 0)
            return;
        if (peaks.Request(dc.Id) is not { } history)
        {
            lock (skipped)
                skipped.Add(LocalText.Format(() => Messages.Health_NodePeakSkipped, dc.Name));
            return;
        }

        var thresholds = new NodePeakThresholds(settings.GetInteger(HealthSettings.NodePeakCpuPercent) / 100.0,
            settings.GetInteger(HealthSettings.NodePeakRamPercent) / 100.0, settings.GetInteger(HealthSettings.NodePeakDiskPercent) / 100.0);
        var hours = (int)Math.Max(1, settings.GetInteger(HealthSettings.NodePeakHours));
        var since = time.GetUtcNow().AddHours(-hours).ToUnixTimeSeconds();
        foreach (var node in online.OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            if (!history.Nodes.TryGetValue(node.Name, out var series))
                continue;
            foreach (var breach in NodePeakRules.Breaches(series.Cpu, series.Mem, series.Root, thresholds, since))
                add(new(HealthCheckIds.NodePeak(breach.Metric), node.Name), HealthSeverity.Warning, () => Messages.Sante_Category_Node,
                    () => NodePeakRules.Title(node.Name, breach, hours), () => NodePeakRules.Detail(breach, thresholds), NodeLink(dc.Id, node.Name),
                    () => [NodeInventoryItem(dc.Id, node.Name)]);
        }
    }

    /// <summary>API tokens guide (Infrastructure), opened on the datacenter token.</summary>
    internal static string TokenLink(DatacenterRecord dc) =>
        string.IsNullOrWhiteSpace(dc.TokenId) ? "/infrastructure?tab=token" : $"/infrastructure?tab=token&pve={Uri.EscapeDataString(dc.TokenId)}";

    /// <summary>"pbs" storages of the datacenter that write to a PBS server declared in wilco (same host and port, or same fingerprint).</summary>
    private async Task<IReadOnlySet<string>> StoragesOnKnownPbsAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            var servers = await pbsServers.GetAllAsync(ct);
            if (servers.Count == 0)
                return new HashSet<string>(StringComparer.Ordinal);
            var writers = await pbsWriters.GetWritersAsync(false, ct);
            return writers.Writers
                .Where(w => w.Dto.DatacenterId == datacenterId && servers.Any(server => PbsWriterMatcher.Matches(server, w.Dto.Server, w.Port, w.Fingerprint)))
                .Select(w => w.Dto.Storage).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Matching impossible: each storage keeps its item, as before.
            logger.LogDebug(ex, "Santé : stockages PBS de {Datacenter} non rapprochés", datacenterId);
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Active storages, a shared storage counts once.</summary>
    private void CheckStorages(IReadOnlyList<StorageSummary> storages, AddFinding add)
    {
        var (warning, critical) = (StorageWarning, StorageCritical);
        foreach (var storage in storages.Where(s => s is { Active: true, Total: > 0 }).GroupBy(s => s.Shared ? s.Storage : $"{s.Node}/{s.Storage}")
                     .Select(g => g.First()))
        {
            var used = DisplayFormat.Ratio(storage.Used, storage.Total);
            if (used >= warning)
            {
                add(new(HealthCheckIds.StorageFull, storage.Shared ? storage.Storage : $"{storage.Node}/{storage.Storage}"),
                    used >= critical ? HealthSeverity.Critical : HealthSeverity.Warning, () => Messages.Sante_Category_Storage,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_StorageFull, storage.Storage, storage.Shared ? Messages.Sante_StorageShared : storage.Node,
                        DisplayFormat.Percent(used)), () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_StorageFree, DisplayFormat.Bytes(storage.Total - storage.Used)));
            }
        }
    }

    /// <summary>
    ///     N+1 (calculation basis: "N+1 calculation basis" setting) of the relocatable VMs, with the figures of each node; in used RAM,
    ///     an information item if the configured RAM would not fit. Quorum loss and VMs that cannot be relocated have their own item
    ///     (<see cref="CheckResilienceAsync" />). RAM gap between nodes: information. An online node with unknown RAM (unreadable
    ///     statistics) suspends the N+1 items: only <see cref="CheckNodeStats" /> speaks.
    /// </summary>
    private void CheckCapacity(DatacenterRecord dc, CapacityReportDto capacity, bool blind, AddFinding add)
    {
        var reportLink = AppLinks.Pra(dc.Id);
        HealthItemDto NodeItem(NodeCapacityDto n, string note) => new() { Label = n.Node, Link = NodeLink(dc.Id, n.Node), Note = note };

        string Basis() => capacity.Basis == CapacityBasis.Used ? Messages.Sante_Basis_Used : Messages.Sante_Basis_Configured;
        // Sentences of the capacity report rewritten in the current language: those of the report are only written in French. A node whose
        // loss is not absorbed has at least one VM to relocate.
        string Loss(NodeCapacityDto n) => CapacityCalculator.LossSummary(n.Node, capacity.Basis == CapacityBasis.Used ? n.LossUsedMem : n.LossToAbsorb,
            capacity.Basis, Math.Max(1, n.Placements.Count), n.UnknownUsedGuests, n.Receivers, n.Unplaced, capacity.ReservePercent, n.RamFits);
        string Note(NodeCapacityDto n) =>
            CapacityCalculator.BasisNote(n.Node, capacity.Basis, n.RamFitsUsed, n.RamFitsConfigured, n.LossUsedMem, n.LossToAbsorb) ?? Loss(n);
        // The missing RAM, in figures, and the three ways to remedy it; enough free RAM but badly spread: rebalance.
        string Missing(NodeCapacityDto n)
        {
            var missing = CapacityShortageRules.Missing(capacity.Basis == CapacityBasis.Used ? n.LossUsedMem : n.LossToAbsorb, n.Receivers.Select(r => r.Free));
            return missing > 0
                ? " " + string.Format(CultureInfo.CurrentCulture, Messages.Sante_N1_Missing, DisplayFormat.Bytes(missing))
                : " " + Messages.Sante_N1_Misplaced;
        }

        // Online node without known RAM (unreadable statistics, blind): N+1 is worth nothing, the "Node statistics unreadable" item says so.
        List<NodeCapacityDto> notAbsorbed = blind ? [] : capacity.Nodes.Where(n => n is { Online: true, RamFits: false }).ToList();
        if (notAbsorbed.Count > 0)
        {
            add(new(HealthCheckIds.CapacityNodeLoss), HealthSeverity.Warning, () => Messages.Sante_Category_Capacity,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeLoss, Basis(), capacity.ReservePercent),
                () => string.Join(" · ", notAbsorbed.Select(n => Loss(n) + Missing(n))), reportLink, () => notAbsorbed.Select(n => NodeItem(n, Loss(n) + Missing(n))).ToList());
        }

        var configuredOnly = capacity.Basis == CapacityBasis.Used && !blind
            ? capacity.Nodes.Where(n => n is { Online: true, RamFits: true, RamFitsConfigured: false }).ToList()
            : [];
        if (configuredOnly.Count > 0)
        {
            add(new(HealthCheckIds.CapacityNodeLossConfigured), HealthSeverity.Info, () => Messages.Sante_Category_Capacity, () => Messages.Sante_NodeLossConfigured, null,
                reportLink, () => configuredOnly.Select(n => NodeItem(n, Note(n))).ToList());
        }

        var ratios = capacity.Nodes.Where(n => n is { Online: true, MemTotal: > 0 }).Select(n => DisplayFormat.Ratio(n.MemUsed, n.MemTotal)).ToList();
        if (ratios.Count > 1 && ratios.Max() - ratios.Min() > RamImbalanceInfo)
        {
            add(new(HealthCheckIds.CapacityRamImbalance), HealthSeverity.Info, () => Messages.Sante_Category_Capacity,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_RamImbalance,
                DisplayFormat.Points(ratios.Max() - ratios.Min())), null, reportLink);
        }
    }

    /// <summary>
    ///     Entry nodes of an access point that has fallback URLs: each URL is tried (GET version, without failover). A URL that does not
    ///     answer while the access point answers is a warning: the main one down (the application has moved to a
    ///     fallback URL), or a fallback URL that would be of no use the day a failover is needed. Everything down: the
    ///     "unreachable" item already says so.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> CheckEntryPointsAsync(DatacenterRecord endpoint, string link, CancellationToken ct)
    {
        if (endpoint.FallbackUrls.Count == 0)
            return await SingleEntryPointAsync(endpoint, link, ct);

        var reader = clients.CreateReader(endpoint);
        var probes = await reader.ProbeEntryPointsAsync(EntryPointProbeTimeout, ct);
        if (probes.All(p => p.Error is not null))
            return [];

        return HealthTexts.InEachLanguage(() => probes.Where(p => p.Error is not null).Select(p => new HealthFindingDto
        {
            Severity = HealthSeverity.Warning,
            Check = HealthCheckIds.EntryPoint,
            Subject = p.Url,
            Category = EntryPointCategory,
            Title = p.Index == 0
                ? string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Health_PrimaryDown, p.Url, reader.ActiveUrl)
                : string.Format(CultureInfo.CurrentCulture, Messages.PointsEntree_Health_FallbackDown, p.Url),
            Detail = p.Error,
            DatacenterName = endpoint.Name,
            Link = link
        }));
    }

    /// <summary>
    ///     Datacenter of several nodes without any fallback URL: if the entry node restarts (maintenance), wilco has no access any more.
    ///     Information, with the link to the datacenter page where the fallback URL is configured.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> SingleEntryPointAsync(DatacenterRecord endpoint, string link, CancellationToken ct)
    {
        // Pinned CA or fingerprint: the connector goes through the other cluster members by default.
        var membersAsDoors = !string.IsNullOrWhiteSpace(endpoint.TlsCaCertificate) || !string.IsNullOrEmpty(endpoint.TlsFingerprint);
        if (endpoint.Kind != EndpointKind.Pve || membersAsDoors || (await inventory.GetNodesAsync(endpoint, ct)).Count < 2)
            return [];

        return [HealthTexts.InEachLanguage(() => new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.EntryPointSingle,
            Subject = endpoint.ApiUrl,
            Category = EntryPointCategory,
            Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_EntryDoorSingle, endpoint.Name),
            Detail = Messages.Health_EntryDoorSingle_Detail,
            DatacenterName = endpoint.Name,
            Link = link
        })];
    }

    /// <summary>Maximum elements listed per item (failed tasks of a busy day): setting.</summary>
    private int MaxItems => (int)settings.GetInteger(HealthSettings.MaxItems);

    /// <summary>Timeout of the check of an entry node (GET version on each URL): setting.</summary>
    private TimeSpan EntryPointProbeTimeout => TimeSpan.FromSeconds(settings.GetInteger(HealthSettings.EntryPointProbeSeconds));

    /// <summary>
    ///     Adds an item; its texts are functions, called once per language (<see cref="HealthTexts.InEachLanguage(Func{HealthFindingDto})" />):
    ///     nothing but text inside.
    /// </summary>
    internal delegate void AddFinding(AlertId alert, HealthSeverity severity, Func<string> category, Func<string> title, Func<string?>? detail = null,
        string? target = null, Func<IReadOnlyList<HealthItemDto>>? items = null, double? value = null);

    /// <summary>
    ///     Reason of a failure for "Checks not done", rewritten in each language when the error comes from Proxmox
    ///     (<see cref="ApiException.Text" />); otherwise the message as is.
    /// </summary>
    internal static LocalText Reason(Exception ex) => ex is ApiException api ? api.Text : ex.Message;

    /// <summary>A VM whose answer is unlike any other (unexpected error): said in "Checks not done", the other VMs are judged.</summary>
    private void SkipGuest(List<LocalText> skipped, DatacenterRecord dc, GuestSummary guest, Func<string> check, Exception ex)
    {
        logger.LogError(ex, "Santé de {Target} : vérification « {Check} » impossible pour {Guest}", dc.Name, LanguageScope.Render(Languages.French, check), guest.Name);
        lock (skipped)
            skipped.Add(LocalText.Format(() => Messages.Sante_CheckFailed, $"{dc.Name}, {guest.Name}", new LocalText(check), Reason(ex)));
    }

    /// <summary>Check that produces an item and object concerned (null: the whole block): the stable key of the alert.</summary>
    internal readonly record struct AlertId(string Check, string? Subject = null);

    /// <summary>
    ///     Isolation of the checks of a block: an unexpected exception (unreadable response, bug) marks the check
    ///     "impossible" in "Checks not done", with an error log, and the following ones still run.
    /// </summary>
    private sealed class CheckGuard(string target, List<LocalText> skipped, ILogger logger, CancellationToken ct)
    {
        public void Run(Func<string> check, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Fail(check, ex);
            }
        }

        public async Task RunAsync(Func<string> check, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Fail(check, ex);
            }
        }

        private void Fail(Func<string> check, Exception ex)
        {
            logger.LogError(ex, "Santé de {Target} : vérification « {Check} » impossible", target, LanguageScope.Render(Languages.French, check));
            lock (skipped)
                skipped.Add(LocalText.Format(() => Messages.Sante_CheckFailed, target, new LocalText(check), Reason(ex)));
        }
    }

    /// <summary>
    ///     VMs locked without a task in progress on them: a lock set by a running backup or clone is normal, only that of
    ///     an interrupted operation is an item to handle (pure core). A clone carries the source number: any clone in progress
    ///     explains a "clone" lock. A backup job of several VMs (vzdump without number) explains the "backup" locks of its node.
    ///     A hibernated VM ("suspended" lock, <see cref="GuestLockRules.IsBusyLock" />) is stopped on purpose: nothing to report.
    /// </summary>
    internal static IEnumerable<GuestSummary> UnexplainedLocks(IEnumerable<GuestSummary> guests, IEnumerable<PveTaskListItem> tasks,
        IReadOnlySet<int>? keptAfterRelocation = null)
    {
        var running = tasks.Where(t => t.EndTime is null && string.IsNullOrEmpty(t.Status)).ToList();
        var busy = running.Select(t => int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) ? vmId : -1).ToHashSet();
        var cloning = running.Any(t => t.Type == "qmclone");
        var backupNodes = running.Where(t => t.Type == "vzdump" && !int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(t => t.Node ?? "").ToHashSet(StringComparer.Ordinal);
        return guests.Where(g => GuestLockRules.IsBusyLock(g.Lock) && !busy.Contains(g.VmId) && !(cloning && g.Lock == "clone")
                                 && !(g.Lock == "backup" && backupNodes.Contains(g.Node))
                                 && !(g.Lock == "migrate" && keptAfterRelocation?.Contains(g.VmId) == true));
    }

    /// <summary>
    ///     Originals kept stopped after a relocation (expected "migrate" lock, reminder in progress) on this datacenter; read only
    ///     if a VM there carries this lock; unreadable: none (each lock is then reported).
    /// </summary>
    private async Task<IReadOnlySet<int>> KeptAfterRelocationAsync(DatacenterRecord dc, IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        if (guests.All(g => g.Lock != "migrate"))
            return new HashSet<int>();
        try
        {
            return (await relocations.KeptAsync(ct)).Where(r => (r.KeptOnSource ? r.SourceId : r.DestinationId) == dc.Id).Select(r => r.KeptVmId).ToHashSet();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Santé : déménagements de {Datacenter} illisibles, verrous « migrate » signalés", dc.Name);
            return new HashSet<int>();
        }
    }

    /// <summary>Cluster tasks, read only if a VM is locked; unreadable: none (each lock is then reported).</summary>
    private static async Task<IReadOnlyList<PveTaskListItem>> RunningTasksAsync(ProxmoxClient reader, IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        if (guests.All(g => g.Lock is null))
            return [];
        try
        {
            return await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        }
        catch (ApiException)
        {
            return [];
        }
    }

    private async Task CheckTasksAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<GuestSummary> guests, AddFinding add, List<LocalText> skipped,
        CancellationToken ct)
    {
        try
        {
            var hours = FailedTasksHours;
            var since = time.GetUtcNow().AddHours(-hours).ToUnixTimeSeconds();
            var live = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
            // /cluster/tasks only keeps the most recent ones of the cluster: on an active cluster, an error from a few hours ago drops out of it while
            // the Tasks page shows it (archive). The failures of the archive over the window therefore complete the live reading.
            IReadOnlyList<TaskDto> archived = taskArchive is null
                ? []
                : await taskArchive.PageAsync(new TaskArchiveQuery([dc], null, (int)Math.Max(1, settings.GetInteger(TasksSettings.QueryMaxTasks)))
                {
                    After = DateTimeOffset.FromUnixTimeSeconds(since).AddHours(-hours), State = TaskState.Error
                }, ct);
            var failed = FailedTaskRules.Failed(live, archived, since);
            if (failed.Count > 0)
            {
                var names = guests.ToDictionary(g => g.VmId, g => g.Name);
                // VM deleted since: its last known name rather than its number ("Shut down 108").
                foreach (var task in failed)
                {
                    if (int.TryParse(task.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var gone) && !names.ContainsKey(gone)
                        && inventory.KnownGuestName(dc.Id, gone) is { } known)
                        names[gone] = known;
                }

                // A single task: "See the log"; several: the Tasks page, each element opening its log.
                var max = MaxItems;
                var shown = failed.OrderByDescending(t => t.EndTime).Take(max).ToList();
                var numbers = await OperationNumbersAsync(shown, ct);
                add(new(HealthCheckIds.TasksFailed), HealthSeverity.Warning, () => Messages.Sante_Category_Tasks,
                    // A single one: named in the title ("Failed task in the last 24 h: Shut down lyon-win-test-01 (114)").
                    () => failed.Count == 1
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_TaskFailedOne, TaskItem(dc, failed[0], names, time.LocalTimeZone).Label, hours)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Sante_TasksFailed, failed.Count, hours), null,
                    failed.Count == 1 && failed[0].Upid is { } single ? TaskLinks.Href(dc.Id, single) : "/tasks",
                    () => shown.Select(t => TaskItem(dc, t, names, time.LocalTimeZone) with { OperationNumber = t.Upid is { } u && numbers.TryGetValue(u, out var n) ? n : null }).ToList());
            }
        }
        catch (ApiException ex)
        {
            skipped.Add(LocalText.Format(() => Messages.Sante_Skipped_Tasks, dc.Name, ex.Text));
        }
    }

    /// <summary>Operation numbers of the failed tasks started by wilco (audit entry that carries the UPID); empty if unreadable: the link is missing,
    /// nothing else.</summary>
    private async Task<IReadOnlyDictionary<string, string>> OperationNumbersAsync(IReadOnlyList<PveTaskListItem> tasks, CancellationToken ct)
    {
        var upids = tasks.Select(t => t.Upid).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (auditLog is null || upids.Count == 0)
            return new Dictionary<string, string>();
        try
        {
            return await auditLog.FindNumbersByUpidsAsync(upids, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug("N° des tâches en échec illisibles : {Message}", ex.Message);
            return new Dictionary<string, string>();
        }
    }

    /// <summary>Failed task ("Backup web-demo1 (122)"): link to its log, otherwise to the task list.</summary>
    private static HealthItemDto TaskItem(DatacenterRecord dc, PveTaskListItem task, Dictionary<int, string> names, TimeZoneInfo zone)
    {
        var type = TaskDisplay.TypeLabel(task.Type) ?? task.Type;
        var link = task.Upid is { } upid ? TaskLinks.Href(dc.Id, upid) : "/tasks";
        // On each row: the short cause (in French) and the full date of the end.
        var date = task.EndTime is { } end
            ? TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(end), zone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
            : null;
        var detail = string.Join(" · ", new[] { TaskDisplay.ShortCause(task.Status), date }.Where(x => !string.IsNullOrEmpty(x)));
        if (int.TryParse(task.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) && names.TryGetValue(vmId, out var name))
            return new HealthItemDto { Label = $"{type} {name} ({vmId})", Link = link, Note = task.Status, Detail = detail.Length > 0 ? detail : null };
        return new HealthItemDto { Label = $"{type} {task.Id} ({task.Node})", Link = link, Note = task.Status, Detail = detail.Length > 0 ? detail : null };
    }

    /// <summary>
    ///     Running VMs without a recent backup (setting, 7 days), then those whose last backup is more than 48 h old (red threshold of
    ///     a VM page), all backup storages combined (excluding templates, lab and the "nobackup" tag).
    /// </summary>
    private async Task CheckBackupsAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests,
        AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        try
        {
            var latest = BackupInventoryRules.LatestByVm(await backupReader.ReadAsync(reader, dc.Id, nodes, [.. guests.Select(g => g.VmId)], ct));

            var maxAge = BackupMaxAgeDays;
            var lateHours = BackupLateHours;
            // The VM of a declared PBS server (same name) is the PBS itself: not cited, as on its page and in the backup report.
            var pbsNames = (await pbsServers.GetAllAsync(ct)).Select(s => s.Name);
            // Test VMs (prefixes left out of the coverage): not cited, as on their page.
            var skippedPrefixes = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes));
            var (missing, late) = BackupPolicy.Classify(guests, latest, time.GetUtcNow(), lateHours, maxAge, pbsNames, skippedPrefixes);
            var jobs = await ReadJobsAsync(reader, ct);
            if (missing.Count > 0)
            {
                add(new(HealthCheckIds.BackupsMissing), HealthSeverity.Warning, () => Messages.Sante_Category_Backups,
                    () => missing.Count == 1
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Health_NoBackupOne, maxAge)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Health_NoBackup, missing.Count, maxAge), null, AppLinks.Inventory(dc.Id),
                    () => BackupItems(dc, missing, latest, jobs));
            }

            // Late backup: same reading (no extra call), threshold of the red badge of a VM page (48 h).
            if (late.Count > 0)
            {
                add(new(HealthCheckIds.BackupsLate), HealthSeverity.Warning, () => Messages.Sante_Category_Backups,
                    () => late.Count == 1
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Health_LateBackupOne, lateHours)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Health_LateBackup, late.Count, lateHours), null, AppLinks.Inventory(dc.Id),
                    () => BackupItems(dc, late, latest, jobs, withReason: true));
            }

            // To check: only copy on a shared storage without a proven owner (same rule and same reading as Reports › Backups);
            // the reading by number above counts it as backed up, never true: an orange item, with "Back up now" (note of the VM name).
            if (backupsReport is not null)
            {
                var uncertain = (await backupsReport.GetAsync(false, ct)).UncertainOwner.Where(u => u.DatacenterId == dc.Id).Select(u => u.VmId).ToHashSet();
                var toCheck = guests.Where(g => uncertain.Contains(g.VmId) && !missing.Contains(g) && !late.Contains(g)).ToList();
                if (toCheck.Count > 0)
                {
                    add(new(HealthCheckIds.BackupsToCheck), HealthSeverity.Warning, () => Messages.Sante_Category_Backups,
                        () => BackupProtectionRules.ToCheckText(toCheck.Count), null, AppLinks.Inventory(dc.Id), () => BackupItems(dc, toCheck, latest, jobs));
                }
            }
        }
        catch (ApiException ex)
        {
            skipped.Add(LocalText.Format(() => Messages.Sante_Skipped_Backups, dc.Name, ex.Text));
        }
    }

    /// <summary>
    ///     Disabled scheduled backup (GET /cluster/backup, "enabled=0"): its VMs are no longer backed up by it, warning.
    ///     Unreadable list (missing right): said in "Checks not done" (VMs without a backup are reported separately). Same
    ///     reading: fleecing whose storage is missing on a host.
    /// </summary>
    private async Task CheckBackupJobsAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests,
        IReadOnlyList<StorageSummary> storages, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        JsonElement jobs;
        try
        {
            jobs = await reader.GetAsync<JsonElement>("cluster/backup", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Santé de {Datacenter} : sauvegardes programmées illisibles ({Message})", dc.Name, ex.Message);
            skipped.Add(LocalText.Format(() => Messages.Sante_CheckFailed, dc.Name, new LocalText(() => Messages.Sante_Check_BackupJobs), ex.Text));
            return;
        }

        var all = jobs.ValueKind != JsonValueKind.Array
            ? []
            : jobs.EnumerateArray().Where(j => j.ValueKind == JsonValueKind.Object).Select(ClusterConfigParsers.BackupJob)
                .Where(j => j.Id.Length > 0).OrderBy(j => j.Id, StringComparer.Ordinal).ToList();
        var link = AppLinks.Datacenter(dc.Id, "backups");
        AddAll(add, () => all.Select(j => FleecingFinding(dc, j, guests, nodes, storages)).OfType<HealthFindingDto>());
        var disabled = all.Where(j => !j.Enabled).ToList();
        if (disabled.Count == 0)
            return;
        var max = MaxItems;
        add(new(HealthCheckIds.BackupJobDisabled), HealthSeverity.Warning, () => Messages.Sante_Category_Backups,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_BackupJobDisabled, disabled.Count), () => Messages.Health_BackupJobDisabledDetail, link,
            () => [.. disabled.Take(max).Select(j => new HealthItemDto { Label = j.Id, Link = $"{link}&job={Uri.EscapeDataString(j.Id)}", Note = BackupJobRules.Schedule(j.Schedule) })]);
    }

    /// <summary>
    ///     "Fleecing: storage missing on a host" item of a scheduled backup (pure core): a host added later to the pool
    ///     or the datacenter does not have the storage (or the folder) of the fleecing; warning with the action, one badge per host; null
    ///     otherwise.
    /// </summary>
    internal static HealthFindingDto? FleecingFinding(DatacenterRecord dc, BackupJobDto job, IEnumerable<GuestSummary> guests,
        IReadOnlyCollection<NodeSummary> nodes, IReadOnlyCollection<StorageSummary> storages)
    {
        var gaps = FleecingRules.Gaps(job, guests, nodes, storages);
        if (gaps.Count == 0)
            return null;
        var storage = job.FleecingStorage!;
        var link = AppLinks.Datacenter(dc.Id, "backups");
        var name = string.IsNullOrWhiteSpace(job.Comment) ? job.Id : job.Comment.Trim();
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Warning,
            Check = HealthCheckIds.BackupFleecing,
            Subject = job.Id,
            Category = Messages.Sante_Category_Backups,
            Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_FleecingGap, name, storage, string.Join(", ", gaps.Select(g => g.Host))),
            Detail = gaps.Any(g => !g.Inactive)
                ? Messages.Health_FleecingGapDetail
                : Messages.Health_FleecingGapDetailInactive,
            DatacenterName = dc.Name,
            Link = link,
            Items =
            [
                .. gaps.Select(g => new HealthItemDto
                    { Label = g.Host, Link = link, Note = g.Inactive ? Messages.Health_FleecingGapInactive : Messages.Health_FleecingGapAbsent })
            ]
        };
    }

    /// <summary>Scheduled backups of the datacenter (to know whether a VM of the item is already in one); unreadable: null, the item stays without
    /// that precision.</summary>
    private static async Task<IReadOnlyList<BackupJobDto>?> ReadJobsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var jobs = await reader.GetAsync<JsonElement>("cluster/backup", ct: ct);
            return jobs.ValueKind != JsonValueKind.Array ? [] : [.. jobs.EnumerateArray().Where(j => j.ValueKind == JsonValueKind.Object).Select(ClusterConfigParsers.BackupJob).Where(j => j.Id.Length > 0)];
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Badges of the VMs of a backup check: link to their Backups tab, date of the last one.</summary>
    private static List<HealthItemDto> BackupItems(DatacenterRecord dc, IReadOnlyList<GuestSummary> guests, Dictionary<int, long> latest,
        IReadOnlyList<BackupJobDto>? jobs, bool withReason = false) =>
        [
            .. guests.Select(g =>
            {
                var plan = jobs is null ? null : BackupCoverageRules.ForGuest(g, jobs);
                // In an active job: when it will run (next run announced by Proxmox), to know how long the VM stays without a copy.
                var next = plan is { State: GuestPlanState.Covered } ? plan.Covering.Select(j => j.NextRun).Min() : null;
                var note = latest.GetValueOrDefault(g.VmId) is > 0 and var last
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_BackupLast, DisplayFormat.DateAt(DateTimeOffset.FromUnixTimeSeconds(last)))
                    : Messages.Sante_BackupNone;
                // For a late VM, the cause read in the jobs (outside any job, disabled job, schedule).
                if (withReason && jobs is not null) note += $" ({BackupLateRules.Reason(g, jobs)})";
                return new HealthItemDto
                {
                    Label = $"{g.Name} ({g.VmId})",
                    Link = AppLinks.Guest(dc.Id, g.VmId, "backups"),
                    InJob = plan is null ? null : plan.State == GuestPlanState.Covered,
                    Note = next is { } at ? note + " · " + string.Format(CultureInfo.CurrentCulture, Messages.Sante_BackupNext, DisplayFormat.DateAt(at)) : note
                };
            })
        ];

    /// <summary>
    ///     Same name (GuestNameRules): one warning per name carried by several VMs of the datacenter, each as a badge to its page; a
    ///     remark (information) when templates are among them and fewer than 2 VMs remain.
    /// </summary>
    private static void CheckDuplicateNames(string link, IReadOnlyList<GuestSummary> guests, AddFinding add)
    {
        foreach (var duplicate in GuestNameRules.Duplicates(guests))
        {
            var numbers = string.Join(", ", duplicate.Guests.Select(g => g.VmId.ToString(CultureInfo.InvariantCulture)));
            add(new(HealthCheckIds.VmDuplicateName, duplicate.Name.ToLowerInvariant()), duplicate.Remark ? HealthSeverity.Info : HealthSeverity.Warning,
                () => Messages.Sante_Category_Vm,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_DuplicateName, duplicate.Name, duplicate.Guests.Count, numbers),
                () => Messages.Health_DuplicateNameDetail, $"{link}/vms/{duplicate.Guests[0].VmId}",
                () => [.. duplicate.Guests.Select(g => new HealthItemDto { Label = $"{g.Name} ({g.VmId})", Link = $"{link}/vms/{g.VmId}", Note = g.Node })]);
        }
    }

    /// <summary>
    ///     I/O wait (NodeHealthRules): average of the last hour of the history of an online node (rrddata "hour", AVERAGE) at least
    ///     at the threshold (setting, 20 % by default): warning. Unreadable history: check not done for this node.
    /// </summary>
    private async Task CheckIoWaitAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes,
        AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        var warning = settings.GetInteger(HealthSettings.NodeIoWaitPercent) / 100.0;
        var swapWarning = settings.GetInteger(HealthSettings.NodeSwapPercent) / 100.0;
        var since = time.GetUtcNow().AddHours(-1).ToUnixTimeSeconds();
        foreach (var node in nodes.Where(n => n is { Online: true, StatsUnavailable: false }).OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            try
            {
                var samples = await reader.GetAsync<List<PveNodeRrdSample>>($"nodes/{node.Name}/rrddata",
                    new Dictionary<string, string?> { ["timeframe"] = "hour", ["cf"] = "AVERAGE" }, ct);
                var average = NodeHealthRules.AverageIoWait(samples, since);
                if (NodeHealthRules.IoWaitSeverity(average, warning) is { } severity)
                    add(new(HealthCheckIds.NodeIoWait, node.Name), severity, () => Messages.Sante_Category_Node,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeIoWait, node.Name, DisplayFormat.Percent(average!.Value)),
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeIoWaitDetail, DisplayFormat.Percent(warning)),
                        NodeLink(dc.Id, node.Name), () => [NodeInventoryItem(dc.Id, node.Name)]);
                var swap = NodeHealthRules.SwapRatio(samples);
                if (NodeHealthRules.SwapSeverity(swap, swapWarning) is { } swapSeverity)
                    add(new(HealthCheckIds.NodeSwap, node.Name), swapSeverity, () => Messages.Sante_Category_Node,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeSwap, node.Name, DisplayFormat.Percent(swap!.Value)),
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeSwapDetail, DisplayFormat.Percent(swapWarning)),
                        NodeLink(dc.Id, node.Name), () => [NodeInventoryItem(dc.Id, node.Name)]);
            }
            catch (ApiException ex)
            {
                skipped.Add(LocalText.Format(() => Messages.Sante_Skipped_NodeIoWait, dc.Name, node.Name, ex.Text));
            }
        }
    }

    private async Task CheckCertificatesAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes,
        AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (warningDays, criticalDays) = (CertificateWarningDays, CertificateCriticalDays);
        foreach (var node in nodes.Where(n => n.Online))
        {
            try
            {
                var certificates = await reader.GetAsync<List<PveCertificate>>($"nodes/{node.Name}/certificates/info", ct: ct);
                // The interface certificate is pveproxy-ssl.pem if it exists (custom / ACME certificate), otherwise pve-ssl.pem.
                var served = certificates.FirstOrDefault(c => c.Filename == "pveproxy-ssl.pem") ?? certificates.FirstOrDefault(c => c.Filename == "pve-ssl.pem");
                if (served?.NotAfter is not { } notAfter)
                    continue;
                var expires = DateTimeOffset.FromUnixTimeSeconds(notAfter);
                var days = (expires - now).TotalDays;
                if (days < warningDays)
                {
                    add(new(HealthCheckIds.Certificate, node.Name), days < criticalDays ? HealthSeverity.Critical : HealthSeverity.Warning,
                        () => Messages.Sante_Category_Certificates,
                        () => string.Format(CultureInfo.CurrentCulture, days < 0 ? Messages.Health_CertExpired : Messages.Health_CertExpiring, node.Name,
                            DisplayFormat.DateTime(expires)), () => served.Subject, NodeLink(dc.Id, node.Name));
                }

                // Default certificate (pve-ssl.pem served, nothing imported nor from ACME): the Certificates page calls it "Self-signed", so does Health.
                if (served.Filename == "pve-ssl.pem")
                    add(new(HealthCheckIds.NodeCertificateDefault, node.Name), HealthSeverity.Info, () => Messages.Sante_Category_Certificates,
                        () => string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeCertificateDefault, node.Name), () => Messages.Health_NodeCertificateDefault_Detail,
                        "/certificates");
            }
            catch (ApiException ex)
            {
                skipped.Add(LocalText.Format(() => Messages.Sante_Skipped_Certificate, dc.Name, node.Name, ex.Text));
            }
        }
    }

    private IEnumerable<HealthFindingDto> CheckPbs(IReadOnlyList<PbsOverviewDto> servers, DateTimeOffset? unreachableSince = null)
    {
        var (warning, critical) = (StorageWarning, StorageCritical);
        var (now, fullSoonDays) = (time.GetUtcNow(), settings.GetInteger(HealthSettings.PbsFullSoonDays));
        foreach (var server in servers)
        {
            var link = AppLinks.Pbs(server.Server.Id);
            HealthFindingDto Finding(AlertId alert, HealthSeverity severity, string title, string? detail = null) =>
                new()
                {
                    Severity = severity, Category = Messages.Sante_Category_Pbs, Title = title, Detail = detail, DatacenterName = server.Server.Name, Link = link,
                    Check = alert.Check, Subject = alert.Subject
                };

            if (!server.Reachable)
            {
                yield return Finding(new(HealthCheckIds.PbsUnreachable), HealthSeverity.Critical,
                    unreachableSince is { } since
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Health_UnreachableSince, server.Server.Name, DisplayFormat.DateTimeMinutes(since))
                        : string.Format(CultureInfo.CurrentCulture, Messages.Health_Unreachable, server.Server.Name),
                    PbsReachRules.Sentence(PbsReachRules.Classify(server.Error?.Code, server.Error?.Message, server.Error?.TechnicalDetails)) is { } cause
                        ? $"{cause}\n{server.Error?.Message}"
                        : server.Error?.Message) with
                    {
                        Link = ProxmoxValidator.IsUnverified(server.Server.VerifyTls, server.Server.TlsFingerprint, server.Server.TlsCaCertificate)
                            ? AppLinks.AcceptCertificate(server.Server.Id)
                            : link
                    };
                continue;
            }

            foreach (var store in server.Datastores)
            {
                var used = DisplayFormat.Ratio(store.Used, store.Total);
                if (used >= warning)
                {
                    yield return Finding(new(HealthCheckIds.PbsDatastoreFull, store.Name), used >= critical ? HealthSeverity.Critical : HealthSeverity.Warning,
                        string.Format(CultureInfo.CurrentCulture, Messages.Health_StorageFull, store.Name, Messages.Health_PbsStorageKind, DisplayFormat.Percent(used)),
                        store.EstimatedFull is { } full ? string.Format(CultureInfo.CurrentCulture, Messages.Health_PbsFullDate, DisplayFormat.DateTime(full)) : null);
                }
                // Not yet filled to the threshold, but PBS sees it full soon (already filled: the date is in the item above).
                else if (PbsSummary.FullSoonDays(store.EstimatedFull, now, fullSoonDays) is { } left)
                {
                    yield return Finding(new(HealthCheckIds.PbsFullSoon, store.Name), HealthSeverity.Warning,
                        string.Format(CultureInfo.CurrentCulture, Messages.Health_PbsFullSoon, store.Name, left, store.EstimatedFull!.Value.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)),
                        Messages.Health_PbsFullSoonDetail);
                }

                if (PbsSummary.GcFailed(store) || PbsSummary.GcWarned(store))
                    yield return Finding(new(HealthCheckIds.PbsGc, store.Name), HealthSeverity.Warning,
                        string.Format(CultureInfo.CurrentCulture, PbsSummary.GcWarned(store) ? Messages.Health_PbsGcWarned : Messages.Health_PbsGc, store.Name),
                        store.LastGcStatus);
            }

            // The GC job of a datastore already reported by its failed GC does not make a second item (same rule as PbsSummary.Failures).
            var gcFailed = server.Datastores.Where(d => PbsSummary.GcFailed(d) || PbsSummary.GcWarned(d)).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var job in server.Jobs.Where(j => (j.Failed || j.Warned) && !(j.Type == "gc" && gcFailed.Contains(j.Store ?? j.Id))))
            {
                yield return Finding(new(HealthCheckIds.PbsJob, $"{job.Type}/{job.Id}"), HealthSeverity.Warning,
                    string.Format(CultureInfo.CurrentCulture, job.Warned ? Messages.Health_PbsJobWarned : Messages.Health_PbsJob, job.Type, job.Id),
                    job.LastRunState);
            }
        }

    }
}
