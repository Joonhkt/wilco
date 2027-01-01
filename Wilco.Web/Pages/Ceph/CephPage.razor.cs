using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Wilco.Services;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Ceph;

/// <summary>Ceph page of a datacenter: state, loading and actions (the markup stays in CephPage.razor, the calculations in CephPageRules).</summary>
public sealed partial class CephPage
{
    private CephOsdActionDialog? _OsdDialog;
    private CephSitesDialog? _SitesDialog;
    private CephAlignDialog? _AlignDialog;
    private CephPauseDialog? _PauseDialog;
    private CephCleanupDialog? _CleanupDialog;
    private CephAlertsDialog? _AlertsDialog;
    private CephQuotaDialog? _QuotaDialog;
    private CephNetworkDialog? _NetworkDialog;

    private Task OpenNetworkAsync(CephNetworkEncryptionDto network) => _NetworkDialog?.ShowAsync(network) ?? Task.CompletedTask;
    private double _QuotaWarning = 0.8;

    private Task ShowQuotaAsync(CephPoolDto pool) => _QuotaDialog?.ShowAsync(pool) ?? Task.CompletedTask;

    private CephPoolCreateDialog? _PoolCreateDialog;
    private CephCrushRuleDialog? _CrushRuleDialog;
    private CephFsCreateDialog? _FsCreateDialog;
    private CephPoolEditDialog? _PoolEditDialog;
    private CephDestroyDialog? _DestroyDialog;

    /// <summary>CephFS of a pool created by Proxmox ("nom_data", "nom_metadata", usage cephfs): its trash icon destroys the CephFS; otherwise null.</summary>
    private static string? CephFsOf(CephPoolDto pool) =>
        !pool.Applications.Contains("cephfs", StringComparer.Ordinal) ? null
        : pool.Name.EndsWith("_metadata", StringComparison.Ordinal) ? pool.Name[..^"_metadata".Length]
        : pool.Name.EndsWith("_data", StringComparison.Ordinal) ? pool.Name[..^"_data".Length]
        : null;

    /// <summary>Pools expected from a "New pool" or "New CephFS" launched from here: their line is highlighted in green as soon as they appear.</summary>
    private readonly HashSet<string> _NewPools = new(StringComparer.Ordinal);

    private Task OpenPoolCreateAsync() => _PoolCreateDialog?.ShowAsync() ?? Task.CompletedTask;

    private Task OpenFsCreateAsync() => _FsCreateDialog?.ShowAsync() ?? Task.CompletedTask;

    /// <summary>Creation launched: followed like an action on an OSD (Ceph reread at the end of the job), its pools highlighted.</summary>
    private async Task OnCreateLaunchedAsync((JobDto Job, IReadOnlyList<string> Pools) launched)
    {
        _NewPools.Clear();
        _NewPools.UnionWith(launched.Pools);
        await OnOsdJobLaunchedAsync(launched.Job);
    }

    private static IReadOnlyList<SelectOption<string>> AutoscaleOptions =>
        [new("on", T("Activé")), new("warn", T("Avertir seulement")), new("off", T("Désactivé"))];

    /// <summary>Autoscaler mode in plain words, as in the list (a system pool or without the right showed "on"); unknown mode as is.</summary>
    private static string AutoscaleLabel(string? mode) => AutoscaleOptions.FirstOrDefault(option => option.Value == mode)?.Label ?? mode ?? "—";

    private async Task OpenAlertsAsync()
    {
        if (_AlertsDialog is not null)
            await _AlertsDialog.ShowAsync();
    }

    /// <summary>Pause flags set (noout, norebalance…), taken from the flags read with Ceph.</summary>
    private static IReadOnlyList<string> PauseFlags(CephOverviewDto o) => [.. o.Flags.Select(f => f.Name).Where(CephPauseRules.All.Contains)];

    private static bool IsPaused(CephOverviewDto o) => CephPauseRules.IsPaused(o.Flags.Select(f => f.Name).ToList());

    private string _FlagToSet = "";

    /// <summary>Flags that can still be set one by one (those that are not already).</summary>
    private static IReadOnlyList<SelectOption<string>> FlagOptions(CephOverviewDto o) =>
        [.. CephPauseRules.Settable.Where(name => o.Flags.All(f => f.Name != name)).Select(name => new SelectOption<string>(name, name))];

    /// <summary>Set (<paramref name="set" />) or remove a single flag, through the flags window.</summary>
    private async Task OpenFlagAsync(string flag, bool set)
    {
        if (_PauseDialog is not null && !string.IsNullOrEmpty(flag))
            await _PauseDialog.ShowAsync(!set, flag);
    }

    private async Task OpenPauseAsync(bool resume)
    {
        if (_PauseDialog is not null)
            await _PauseDialog.ShowAsync(resume);
    }

    private CephOsdBatchDialog? _OsdBatchDialog;

    /// <summary>Nodes that have a free disk (read once per datacenter, and after an OSD is added); null: not read yet or unreadable.</summary>
    private int? _FreeDiskNodes;

    private string? _FreeDisksFor;

    /// <summary>Free disks of the nodes: "Add disks" greyed out, with the reason, when there are none.</summary>
    /// <summary>Encryption of the OSDs (dm-crypt, SED of their disk), read once per datacenter and after an OSD is added or removed.</summary>
    private CephEncryptionDto? _Encryption;

    private string? _EncryptionFor;

    private async Task LoadEncryptionAsync(string id)
    {
        _EncryptionFor = id;
        _Encryption = null;
        var response = await _Api.GetCephEncryptionAsync(id);
        if (id == Id)
            _Encryption = response.Data ?? new CephEncryptionDto { Errors = response.Error is { } error ? [error.Message] : [] };
    }

    /// <summary>A visible line (not only on hover) when the OSD encryption could not be read: how many, and why.</summary>
    private string? UnreadEncryptionNote
    {
        get
        {
            if (_Encryption is not { } read)
                return null;
            var unread = DiskSedRules.Unread(read.Osds);
            if (unread.Count == 0)
                return null;
            // The reason of each node, not only that of the unreadable node ("pve-demo1, pve-demo2: neither nvme…").
            var reasons = read.Errors.Concat(unread.Where(o => o.Sed?.Reason is { } r && r != DiskSedReason.None).GroupBy(o => o.Sed!.Reason)
                .Select(g => T("{0} : {1}", ObjectList.Values(g.Select(o => o.Host).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), DiskEncryptionBadge.ReasonText(g.Key))))
                .ToList();
            var reason = reasons.Count > 0 ? string.Join(Words.Semicolon, reasons) : null;
            return reason is null ? T("Chiffrement pas lu pour {0} OSD.", unread.Count) : T("Chiffrement pas lu pour {0} OSD : {1}", unread.Count, reason);
        }
    }

    /// <summary>Encryption read for an OSD, null as long as it is not.</summary>
    private CephOsdEncryptionDto? EncryptionOf(CephOsdDto osd) => _Encryption?.Osds.FirstOrDefault(o => o.OsdId == osd.Id);

    private async Task LoadFreeDisksAsync(string id)
    {
        _FreeDisksFor = id;
        // Render before the answer: never the count of another datacenter.
        _FreeDiskNodes = null;
        var response = await _Api.GetCephSetupPlanAsync(id);
        if (id == Id)
            _FreeDiskNodes = response.Data is { } plan ? CephOsdBatchRules.Nodes(plan).Count : null;
    }

    /// <summary>Reason to grey out "Add disks": a Ceph operation in progress, or no free disk; null: active.</summary>
    private string? AddDisksReason(CephOverviewDto overview) =>
        CephOsdBatchRules.Refusals(overview) is { Count: > 0 } refusals ? T("Pas maintenant : {0}", string.Join(Words.Semicolon, refusals))
        : _FreeDiskNodes == 0 ? T("Aucun disque libre sur les nœuds")
        : null;

    private async Task OpenOsdBatchAsync()
    {
        if (_OsdBatchDialog is not null)
            await _OsdBatchDialog.ShowAsync();
    }

    private async Task OpenSitesAsync()
    {
        if (_SitesDialog is not null)
            await _SitesDialog.ShowAsync();
    }

    /// <summary>OSD whose "⋯" menu is open.</summary>
    /// <summary>OSD jobs launched from here: Ceph reread when they end (the state of the OSD changes after the action).</summary>
    private readonly HashSet<string> _OsdJobs = new(StringComparer.Ordinal);

    /// <summary>Configure Ceph, restart or recreate an OSD: node maintenance on this datacenter; never in "View as".</summary>
    private bool CanManageCeph => _Access.CanOnDatacenter(Capabilities.NodesMaintenance, Id);

    private async Task AlignAsync(string node)
    {
        if (_AlignDialog is not null)
            await _AlignDialog.ShowAsync(node);
    }

    private async Task OsdActionAsync(CephOsdDto osd, CephOsdAction action)
    {
        if (_OsdDialog is not null)
            await _OsdDialog.ShowAsync(osd, action);
    }

    /// <summary>Label of an OSD line icon (tooltip, and screen reader with the OSD name).</summary>
    private static string OsdActionLabel(CephOsdAction action) => action switch
    {
        CephOsdAction.Recreate => T("Recréer"),
        CephOsdAction.Stop => T("Arrêter"),
        CephOsdAction.Start => T("Démarrer"),
        CephOsdAction.Remove => T("Retirer"),
        CephOsdAction.Out => T("Sortir du cluster"),
        CephOsdAction.In => T("Remettre dans le cluster"),
        _ => T("Redémarrer@@osd")
    };

    private static string OsdActionIcon(CephOsdAction action) => action switch
    {
        CephOsdAction.Recreate => "bi-recycle",
        CephOsdAction.Stop => CommandIcons.Shutdown,
        CephOsdAction.Start => CommandIcons.Start,
        CephOsdAction.Remove => CommandIcons.Delete,
        CephOsdAction.Out => "bi-box-arrow-right",
        CephOsdAction.In => "bi-box-arrow-in-left",
        _ => CommandIcons.Reboot
    };

    /// <summary>Action colour (ActionTones, the same as on the VM page): Start green, Stop red, Restart yellow; Recreate and Remove erase the disk: red.</summary>
    private static string OsdActionCss(CephOsdAction action) => ActionTones.Css(action switch
    {
        CephOsdAction.Start or CephOsdAction.In => ActionTone.Green,
        CephOsdAction.Stop or CephOsdAction.Recreate or CephOsdAction.Remove => ActionTone.Red,
        _ => ActionTone.Yellow
    });

    private async Task OnOsdJobLaunchedAsync(JobDto job)
    {
        _OsdJobs.Add(job.Id);
        await RefreshAsync();
    }

    /// <summary>Flag tasks (Ceph maintenance, end of maintenance) launched from here: Ceph reread when they end, when the flags have changed.</summary>
    private readonly HashSet<string> _FlagTasks = new(StringComparer.Ordinal);

    private void OnFlagsTaskLaunched(TaskDto task)
    {
        // The chosen flag is set: it is no longer to be chosen.
        _FlagToSet = "";
        if (!task.IsFinished)
            _FlagTasks.Add(task.Upid);
    }

    // Sets read and written on the render thread only (the hub events arrive on another thread).
    private void OnTaskUpdated(TaskDto task)
    {
        if (!task.IsFinished)
            return;
        _ = InvokeAsync(async () =>
        {
            if (!_FlagTasks.Remove(task.Upid))
                return;
            await RefreshAsync();
            StateHasChanged();
        });
    }

    private void OnJobUpdated(JobDto job)
    {
        if (!job.IsFinished)
            return;
        _ = InvokeAsync(async () =>
        {
            if (!_OsdJobs.Remove(job.Id))
                return;
            // Free disks reread: an added OSD has taken some, a removed OSD has given some back.
            _FreeDisksFor = null;
            _EncryptionFor = null;
            await RefreshAsync();
            StateHasChanged();
            await RereadUntilHealthyAsync();
        });
    }

    /// <summary>
    ///     After an action on an OSD: the end of the job comes before the return of the PGs; the page rereads Ceph at the configured interval
    ///     as long as it has not come back healthy, for the configured duration at most ("Ceph page: re-read after an action" settings).
    ///     Stopped when leaving the page or changing datacenter.
    /// </summary>
    private async Task RereadUntilHealthyAsync()
    {
        var reread = _Reread.Renew();
        var id = Id;
        var since = DateTimeOffset.UtcNow;
        var every = TimeSpan.FromSeconds(Math.Max(5, await _Settings.GetIntegerAsync(FicheDatacenterSettings.CephAfterActionSeconds)));
        var maxMinutes = await _Settings.GetIntegerAsync(FicheDatacenterSettings.CephAfterActionMinutes);
        try
        {
            while (_Overview is { Available: true } current && id == Id
                   && CephPageRules.KeepRereading(CephHealthLevel.Of(current), since, DateTimeOffset.UtcNow, maxMinutes))
            {
                await Task.Delay(every, reread);
                if (id != Id || _Loading)
                    continue;
                await LoadAsync(true);
                StateHasChanged();
            }
        }
        catch (OperationCanceledException)
        {
            // Page left, another datacenter or a new action.
        }
    }

    private readonly CtsSlot _Reread = new();

    public void Dispose()
    {
        _Hub.JobUpdated -= OnJobUpdated;
        _Hub.TaskUpdated -= OnTaskUpdated;
        _Reread.Dispose();
    }

    private const string DetailOsds = AppLinks.CephOsdsAction;
    private const string DetailMonitors = "mon";
    private const string DetailPgs = AppLinks.CephPgAction;
    private const string DetailCapacity = "capacity";
    private const string DetailFlags = "flags";
    private const string DetailPools = AppLinks.CephPoolsAction;
    private const string DetailRules = "rules";
    private const string DetailChecks = "checks";
    private const string DetailLog = "log";

    private static IReadOnlyList<(string, string)> _Commands =>
    [
        ("ceph -s", T("Statut du cluster : santé, moniteurs, managers, OSD, PG, capacité, E/S en cours.")),
        ("ceph health detail", T("Vérifications actives et leurs lignes de détail (ce que montrent les cartes Alertes).")),
        ("ceph df detail", T("Capacité brute, puis par pool : données stockées, utilisé, %USED, MAX AVAIL.")),
        ("ceph osd df tree", T("OSD par nœud : classe, poids, occupation, nombre de PG, état.")),
        ("ceph osd perf", T("Latences commit / apply de chaque OSD.")),
        ("ceph osd pool ls detail", T("Pools : size / min_size, pg_num, règle CRUSH, applications.")),
        ("ceph osd pool autoscale-status", T("Ce que vise l'autoscaler pour chaque pool (colonne NEW PG_NUM).")),
        ("ceph osd crush rule dump", T("Règles CRUSH : bucket de départ et classe de périphérique.")),
        ("ceph quorum_status -f json-pretty", T("Moniteurs et quorum.")),
        ("ceph mgr stat", T("Manager actif et managers en attente.")),
        ("ceph pg stat", T("Répartition des PG par état.")),
        (T("ceph osd dump | grep flags"), T("Flags posés (noout, norebalance, nobackfill, norecover).")),
        ("pvesh get /nodes/<nœud>/ceph/status", T("La même lecture à travers l'API Proxmox, comme le fait cette page."))
    ];

    private CephOverviewDto? _Overview;
    private CephCapacityThresholds _Thresholds = CephCapacityThresholds.Default;
    private long _SlowOsdMs = SettingRules.DefaultInteger(FicheDatacenterSettings.CephSlowOsdMs);
    private DatacenterDto? _Datacenter;
    private ErrorDetail? _Error;
    private bool _Loading;
    private bool _PartialOnly;
    private string? _LoadedId;
    private string _Detail = DetailOsds;

    /// <summary>Datacenter, taken from the address ("/datacenters/{Id}/ceph") or given by the datacenter page.</summary>
    [Parameter]
    public string Id { get; set; } = "";

    /// <summary>Address by name ("/datacenters/dc-a"): the datacenter is found before any loading; the id always works.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        Id = await _Routes.DatacenterIdAsync(Id);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>In the Ceph tab of the datacenter page; otherwise (old address), redirect to that tab.</summary>
    [Parameter]
    public bool Embedded { get; set; }

    /// <summary>"events": opens "Clear past events" on arrival (link of the Health page), only once; "resume": "End the Ceph maintenance"; "reseau": "Encrypt the Ceph network".</summary>
    [Parameter]
    public string? Action { get; set; }

    private bool _ActionDone;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Action == "events" && !_ActionDone && _AlertsDialog is not null && _Overview is { Available: true } && !_Access.IsViewingAs)
        {
            _ActionDone = true;
            await _AlertsDialog.ShowAsync();
        }
        else if (Action == HealthText.NetworkAction && !_ActionDone && _NetworkDialog is not null && _Overview is { Available: true, Network: { } network })
        {
            _ActionDone = true;
            await _NetworkDialog.ShowAsync(network);
        }
        else if (Action == "resume" && !_ActionDone && _PauseDialog is not null && _Overview is { Available: true } o && IsPaused(o) && !_Access.IsViewingAs)
        {
            _ActionDone = true;
            await _PauseDialog.ShowAsync(true);
        }
        else if (Action == AppLinks.CephPauseAction && !_ActionDone && _PauseDialog is not null && _Overview is { Available: true } p && !_Access.IsViewingAs)
        {
            // "Pause" tile of Tools › Ceph, Ceph menu of a node: the pause, or its end if Ceph is already in it.
            _ActionDone = true;
            await _PauseDialog.ShowAsync(IsPaused(p));
        }
        else if (Action is { } cleanup && (cleanup == AppLinks.CephCleanupAction || cleanup.StartsWith(AppLinks.CephCleanupAction + ":", StringComparison.Ordinal))
                 && !_ActionDone && _CleanupDialog is not null && _Overview is { Available: true } && !_Access.IsViewingAs)
        {
            // Health "Clean up", "Make room" tile, Ceph menu of a node ("cleanup:nœud": its monitor first).
            _ActionDone = true;
            await _CleanupDialog.ShowAsync(cleanup.Length > AppLinks.CephCleanupAction.Length ? cleanup[(AppLinks.CephCleanupAction.Length + 1)..] : null);
        }
        else if (Action is AppLinks.CephPgAction or AppLinks.CephOsdsAction or AppLinks.CephPoolsAction && !_ActionDone && _Overview is { Available: true })
        {
            // Tiles of Tools › Ceph, Ceph menu of a node: the tab of the action opened, scrolled into view.
            _ActionDone = true;
            _Detail = Action;
            StateHasChanged();
            await _Js.TryVoidAsync("scrollHelper.scrollToElement", "ceph-detail");
        }
    }

    protected override async Task OnInitializedAsync()
    {
        _Hub.JobUpdated += OnJobUpdated;
        _Hub.TaskUpdated += OnTaskUpdated;
        // Prerender (F5, typed address): the page and the spinner right away, the settings once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        // Colour thresholds of the capacity: those of the Health page (public settings), the default if the API does not answer.
        _Thresholds = CephCapacityThresholds.From(await _Settings.GetValuesAsync());
        _QuotaWarning = await _Settings.GetIntegerAsync(CephSettings.PoolQuotaWarningPercent) / 100.0;
        _SlowOsdMs = await _Settings.GetIntegerAsync(FicheDatacenterSettings.CephSlowOsdMs);
        _SparkMinutes = LiveAverage.Minutes(await _Settings.GetIntegerAsync(DirectSettings.TileCurveMinutes));
    }

    /// <summary>Duration displayed by the small live curves ("Live tile curve" setting).</summary>
    private int _SparkMinutes = 2;

    protected override async Task OnParametersSetAsync()
    {
        if (!Embedded)
        {
            // Old address (bookmark, shared link): the Ceph tab of the page, anchor included.
            var hash = new Uri(_Navigation.Uri).Fragment;
            _Navigation.NavigateTo(AppLinks.Ceph(Id) + hash, replace: true);
            return;
        }

        // Prerender (F5, typed address): the spinner alone, Ceph is read once the page is interactive.
        if (!RendererInfo.IsInteractive)
        {
            _Loading = true;
            return;
        }

        if (Id == _LoadedId)
            return;
        _LoadedId = Id;
        _Reread.Cancel();
        // Read of the previous datacenter still running: it will not finish here (another datacenter), the spinner stops with it.
        (_Overview, _Datacenter, _Error, _Loading) = (null, null, null, false);
        _IgnoredRules = [];
        // Tab already seen in this circuit: the last view right away, reread in the background by LoadAsync.
        _Overview = _Kept.For(_ViewAs.Target, Id);
        // Ceph covers the whole datacenter: whoever only sees a pool or some VMs of it does not request it (the API would refuse).
        await _Access.EnsureLoadedAsync();
        _PartialOnly = !_Access.ReadsWholeDatacenter(Id);
        if (_PartialOnly)
            return;

        // The full datacenter (active URL of the links to the Proxmox interface, breadcrumb name), read during Ceph.
        var datacenterTask = _Api.GetDatacenterAsync(Id);
        var cephTask = LoadAsync(false);
        if (await datacenterTask is { Success: true, Data: { } dc } && dc.Id == Id)
        {
            _Datacenter = dc;
            _Ui.SetDatacenterName(dc.Id, dc.Name);
        }

        await cephTask;
        await LoadIgnoredAsync(Id);
    }

    /// <summary>Health "Ignore" rules that cover Ceph here: a reader without the right on Health sees none (no reminder, no error).</summary>
    private async Task LoadIgnoredAsync(string id)
    {
        var response = await _Api.GetHealthDecisionsAsync();
        if (id != Id)
            return;
        _IgnoredRules = response is { Success: true, Data: { } decisions } ? HealthAlertRules.CephIgnored(decisions, id) : [];
        StateHasChanged();
    }

    private IReadOnlyList<HealthDecisionDto> _IgnoredRules = [];

    /// <summary>Number of the last Ceph read: the answer of an older read is never shown.</summary>
    private readonly RequestSequence _LoadSequence = new();

    /// <summary>
    ///     Ceph view: the last read (done in the background), right away; older than the setting, reread in the background (spinning icon)
    ///     and the page updates. <paramref name="refresh" /> ("Reread Ceph") always rereads.
    /// </summary>
    private async Task LoadAsync(bool refresh, int retry = 0)
    {
        if (_PartialOnly)
            return;
        _Loading = true;
        _Error = null;
        StateHasChanged();
        var id = Id;
        var shown = _Overview?.CheckedAt;
        // Who asks: "View as" can change during the reading, and what was read stays kept for the one who asked.
        var viewer = _ViewAs.Target;
        var request = _LoadSequence.Next();
        var response = await _Api.GetCephOverviewAsync(id, refresh);
        // Answer of a read sent before moving to another datacenter, or overtaken by a more recent reread: discarded.
        if (id != Id || !_LoadSequence.IsCurrent(request))
            return;
        (_Overview, _Error) = response.Success ? (response.Data, null) : (_Overview, response.Error);
        if (_Overview is not null)
        {
            _Ui.SetDatacenterName(_Overview.Datacenter.Id, _Overview.Datacenter.Name);
            // The chosen tab and flag must still exist in the read: no more alerts, no more "Checks" tab; flag set, no longer in the list.
            _Detail = CephPageRules.KeptChoice(_Detail, DetailTabs(_Overview).Select(t => t.Key), DetailOsds);
            _FlagToSet = CephPageRules.KeptChoice(_FlagToSet, FlagOptions(_Overview).Select(o => o.Value), "");
        }

        if (response is { Success: true, Data: { } kept })
            _Kept.Keep(viewer, id, kept);
        _Loading = false;
        // The view is displayed as soon as it is read; free disks (ceph/setup, ~0.7 s) and encryption (~0.3 s)
        // are then read together, instead of one after the other before the first display (the encryption badge has its "reading" state).
        var extras = new List<Task>();
        if (_Overview is { Available: true } && CanManageCeph && _FreeDisksFor != id)
            extras.Add(LoadFreeDisksAsync(id));
        if (_Overview is { Available: true } && _EncryptionFor != id)
            extras.Add(LoadEncryptionAsync(id));
        if (extras.Count > 0)
        {
            StateHasChanged();
            await Task.WhenAll(extras);
            StateHasChanged();
        }
        // Reread slower than two node timeouts (stopped node): the API served the last view and rereads in the background; the page asks for it
        // again to show the fresh one as soon as it is ready, twice at most.
        if (refresh && retry < 2 && shown is { } before && response.Data is { } served && served.CheckedAt <= before)
        {
            await LoadAsync(true, retry + 1);
            return;
        }

        // Page opening: the in-memory read is shown right away, then reread in the background (the OSD state of 50 s ago is not the current one).
        if (!refresh && response.Data is { } read && CephPageRules.RereadsOnOpen(read.CheckedAt, DateTimeOffset.UtcNow))
            await LoadAsync(true);
    }

    /// <summary>"Apply" of a pool: pg_num changed (confirmation with the targeted datacenter, arming), then Ceph reread.</summary>
    private async Task ApplyPgAsync(DatacenterRef datacenter, CephPoolDto pool, int pgNum)
    {
        var result = await _Runner.RunAsync(new ConfirmDialogRequest(
                T("Passer {0} de {1} à {2} PG ?", pool.Name, pool.PgNum, pgNum),
                T("Rééquilibrage progressif des données du pool : Ceph déplace des placement groups entre les OSD, avec des E/S ralenties le temps du backfill. ")
                + T("Attendez HEALTH_OK avant un autre changement."),
                T("Appliquer"),
                Target: new OperationTarget(datacenter, T("pool Ceph {0}", pool.Name), Passkey: PasskeyPlan.ForAudit(AuditActions.CephPool)),
                Icon: "bi-diagram-3"),
            () => _Api.ApplyCephPgAsync(datacenter.Id, pool.Name, pgNum), T("PG de {0} à {1}", pool.Name, pgNum));
        if (result is not null)
            await LoadAsync(true);
    }

    /// <summary>Autoscaler of a pool (on, warn only, off): confirmation with the targeted datacenter, arming, then Ceph reread.</summary>
    private async Task SetAutoscaleAsync(DatacenterRef datacenter, CephPoolDto pool, string mode)
    {
        if (mode == pool.Autoscale)
            return;
        var result = await _Runner.RunAsync(new ConfirmDialogRequest(
                T("Autoscaler de {0} : {1} ?", pool.Name, AutoscaleLabel(mode)),
                mode == "on" ? T("Ceph réglera seul le nombre de PG du pool et déplacera des données quand il le juge utile.")
                    : mode == "warn" ? T("Ceph ne change plus les PG du pool : il avertit seulement (POOL_TOO_FEW_PGS, POOL_TOO_MANY_PGS).")
                    : T("Ceph ne surveille plus le nombre de PG du pool."),
                T("Appliquer"),
                Target: new OperationTarget(datacenter, T("pool Ceph {0}", pool.Name), Passkey: PasskeyPlan.ForAudit(AuditActions.CephPool)),
                Icon: "bi-diagram-3"),
            () => _Api.SetCephAutoscaleAsync(datacenter.Id, pool.Name, mode), T("Autoscaler de {0}", pool.Name));
        await LoadAsync(true);
    }

    /// <summary>"Check": deep scrub of a PG or a pool (confirmation, arming); refused by the API if noscrub or nodeep-scrub is set.</summary>
    private async Task ScrubAsync(CephOverviewDto overview, string? pg, string? pool)
    {
        var blocked = CephPoolRules.ScrubBlockedBy(overview.Flags.Select(f => f.Name));
        var name = pg ?? pool ?? "";
        var result = await _Runner.RunAsync(new ConfirmDialogRequest(
                T("Vérifier {0} (deep scrub) ?", name),
                (blocked is null ? "" : T("Le flag {0} est posé : Ceph refusera. ", blocked)) + T("Ceph relit toutes les copies et compare leurs sommes de contrôle : lecture lourde, E/S ralenties le temps de la vérification."),
                T("Vérifier"),
                Target: new OperationTarget(overview.Datacenter, pg is not null ? T("PG Ceph {0}", pg) : T("pool Ceph {0}", name), Passkey: PasskeyPlan.ForAudits([AuditActions.CephPg, AuditActions.CephScrub], count: 1)),
                Icon: "bi-search"),
            () => _Api.ScrubCephAsync(overview.Datacenter.Id, new CephScrubRequest { Pg = pg, Pool = pool }), T("Vérification de {0}", name));
        if (result is not null)
            await LoadAsync(true);
    }

    /// <summary>"Repair" a damaged PG: ceph pg repair (confirmation with the command, arming), then Ceph reread.</summary>
    private async Task RepairPgAsync(CephOverviewDto overview, string pg)
    {
        var result = await _Runner.RunAsync(new ConfirmDialogRequest(
                T("Réparer le PG {0} ?", pg),
                T("Commande lancée sur un nœud : ceph pg repair {0}. Ceph recopie la copie saine sur les copies abîmées ; la tâche tourne en fond.", pg),
                T("Réparer"),
                Target: new OperationTarget(overview.Datacenter, T("PG Ceph {0}", pg), Passkey: PasskeyPlan.ForAudits([AuditActions.CephPg, AuditActions.CephScrub], count: 1)),
                Icon: "bi-wrench-adjustable"),
            () => _Api.RepairCephPgAsync(overview.Datacenter.Id, new CephPgRepairRequest { Pg = pg }), T("Réparation du PG {0}", pg));
        if (result is not null)
            await LoadAsync(true);
    }

    /// <summary>"Reread Ceph", "Retry": Ceph reread right away.</summary>
    private Task RefreshAsync() => LoadAsync(true);

    // All the tabs by default, a small icon in front.
    private static IEnumerable<(string Key, string Label, string Icon)> DetailTabs(CephOverviewDto o)
    {
        yield return (DetailOsds, "OSD", "bi-device-hdd");
        yield return (DetailPools, T("Pools"), "bi-database");
        yield return (DetailRules, T("Règles CRUSH"), "bi-diagram-3");
        if (o.Checks.Count > 0)
            yield return (DetailChecks, T("Vérifications"), "bi-clipboard-check");
        yield return (DetailMonitors, T("Moniteurs et managers"), "bi-eye");
        yield return (DetailPgs, T("Placement groups"), "bi-grid-3x3-gap");
        yield return (DetailCapacity, T("Capacité"), "bi-pie-chart");
        // Always there: without a flag set, the tab says "No flag set" and offers the way to set some.
        yield return (DetailFlags, T("Flags"), "bi-flag");
        yield return (DetailLog, T("Journal"), "bi-journal-text");
    }

    /// <summary>Colour of a usage (raw capacity, pool, OSD): Health thresholds; green below (never the orange of the warning).</summary>
    private string CapacityTone(double ratio) => _Thresholds.Severity(ratio) switch
    {
        HealthSeverity.Critical => "bad",
        HealthSeverity.Warning => "warn",
        _ => "ok"
    };

    /// <summary>Ceph message and its detail lines, on hovering the card.</summary>
    private static string CheckTitle(CephCheckDto check) =>
        string.Join("\n", new[] { $"{(check.Muted ? T("En sourdine · ") : "")}{check.Message}" }.Concat(check.Details.Take(12))
            .Append(check.Details.Count > 12 ? T("… et {0}", Words.N(check.Details.Count - 12, T("autre ligne"), T("autres lignes"))) : "").Where(l => l.Length > 0));

    private static string MonitorsTitle(CephOverviewDto o)
    {
        var inQuorum = o.Monitors.Where(m => m.InQuorum).Select(m => m.Name).ToList();
        var standbys = o.Managers.Standbys.Count > 0 ? o.Managers.Standbys.Count : o.Managers.StandbyCount;
        return T("Moniteurs dans le quorum : {0} · manager actif ", (inQuorum.Count == 0 ? T("aucun") : ObjectList.Values(inQuorum))) +
               T("{0}, {1} en attente", (o.Managers.Active is { Length: > 0 } active ? active : T("aucun")), standbys);
    }

    private static string PgTitle(CephOverviewDto o)
    {
        var others = o.Pgs.States.Where(s => !CephPgStates.IsClean(s.State)).Select(s => $"{s.Count} {s.State}").ToList();
        return T("Placement groups active+clean : {0} / {1}{2}", o.Pgs.Clean, o.Pgs.Total, (others.Count > 0 ? $" ({ObjectList.Values(others)})" : ""));
    }

    private string DetailFileName() => _Detail switch
    {
        DetailMonitors => "ceph-moniteurs", DetailPools => "ceph-pools", DetailRules => "ceph-regles-crush", _ => "ceph-osd"
    };

    /// <summary>CSV of the list of the open tab (OSDs of all hosts with the host as a column, monitors, pools, CRUSH rules).</summary>
    private string DetailCsv(CephOverviewDto o) => _Detail switch
    {
        DetailMonitors => CsvExport.Build(o.Monitors,
        [
            new CsvColumn<CephMonDto>(T("Moniteur"), m => m.Name),
            new CsvColumn<CephMonDto>(T("Rang"), m => m.Rank),
            new CsvColumn<CephMonDto>(T("Adresse"), m => m.Address),
            new CsvColumn<CephMonDto>(T("Quorum"), m => m.InQuorum ? T("dans le quorum") : T("hors quorum"))
        ]),
        DetailPools => CsvExport.Build(o.Pools,
        [
            new CsvColumn<CephPoolDto>(T("Pool"), p => p.Name),
            new CsvColumn<CephPoolDto>(T("interne"), p => p.System),
            new CsvColumn<CephPoolDto>(T("Type"), p => p.Type),
            new CsvColumn<CephPoolDto>(T("Réplicas"), p => $"{p.Size} / {p.MinSize}"),
            new CsvColumn<CephPoolDto>(T("PG"), p => p.PgNum),
            new CsvColumn<CephPoolDto>(T("Autoscaler"), p => p.Autoscale),
            new CsvColumn<CephPoolDto>(T("Quota"), p => p.QuotaBytes is { } quota ? DisplayFormat.Bytes(quota) : ""),
            new CsvColumn<CephPoolDto>(T("Utilisé"), p => DisplayFormat.Bytes(CephPoolRules.NetUsed(p))),
            new CsvColumn<CephPoolDto>(T("% utilisé"), p => DisplayFormat.Percent(p.PercentUsed)),
            new CsvColumn<CephPoolDto>(T("Disponible max"), p => p.MaxAvailable is { } max ? DisplayFormat.Bytes(max) : ""),
            new CsvColumn<CephPoolDto>(T("Règle CRUSH"), p => p.CrushRule),
            new CsvColumn<CephPoolDto>(T("Classe"), p => p.DeviceClass)
        ]),
        DetailRules => CsvExport.Build(o.CrushRules,
        [
            new CsvColumn<CephCrushRuleDto>(T("Règle"), r => r.Name),
            new CsvColumn<CephCrushRuleDto>(T("En clair"), r => CephCrushRuleRules.Describe(r)),
            new CsvColumn<CephCrushRuleDto>(T("Type"), r => r.Type),
            new CsvColumn<CephCrushRuleDto>(T("Racine"), r => r.Readable ? r.Root : null),
            new CsvColumn<CephCrushRuleDto>(T("Une copie par"), r => r.Readable ? r.Domain : null),
            new CsvColumn<CephCrushRuleDto>(T("Disques"), r => r.Readable ? r.DeviceClass ?? T("tous") : null),
            new CsvColumn<CephCrushRuleDto>(T("Pools"), r => string.Join(' ', r.Pools))
        ]),
        _ => CsvExport.Build(o.Hosts.SelectMany(h => h.Osds.Select(osd => (Host: h.Name, Osd: osd))),
        [
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Hôte"), r => r.Host),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("OSD"), r => r.Osd.Name),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Classe"), r => r.Osd.DeviceClass),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("État"), r => $"{r.Osd.Status} / {(r.Osd.In ? "in" : "out")}"),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Occupation"), r => r.Osd.UsedRatio is { } used ? DisplayFormat.Percent(used) : ""),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Taille"), r => r.Osd.Total is { } size ? DisplayFormat.Bytes(size) : ""),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("PG"), r => r.Osd.Pgs),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Latence"), r => Latency(r.Osd)),
            new CsvColumn<(string Host, CephOsdDto Osd)>(T("Poids"), r => CephPageRules.Weight(r.Osd))
        ])
    };

    private static string Latency(CephOsdDto osd) => CephPageRules.LatencyText(osd);

    /// <summary>What each flag does, in plain words; failing that, the description given by Proxmox.</summary>
    private static string FlagText(CephFlagDto flag) => CephFlagTexts.Of(flag.Name, flag.Description);
}
