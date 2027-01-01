using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Wilco.Pages.Pbs;
using Wilco.Pages.Vms;
using Wilco.Services;
using Wilco.Shared.Components.Dialog;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Tools;

/// <summary>Action planner › schedule: state, loading and actions (the markup stays in ActionPlannerFormPage.razor).</summary>
public sealed partial class ActionPlannerFormPage
{
    /// <summary>Offered types: those that have at least one schedulable action (cluster, PBS and Docker to come).</summary>
    private static readonly PlanTargetKind[] TargetKinds = [.. Enum.GetValues<PlanTargetKind>().Where(k => PlannableActions.Offered(k).Count > 0)];

    /// <summary>Account limited to pools or VMs of the chosen datacenter: its VMs only, and the actions it has on them.</summary>
    private bool OnPart => _Form is not null && !_Access.CanOnDatacenter(Capabilities.NodesMaintenance, _Form.DatacenterId) && _Access.PlansOnPart(_Form.DatacenterId);

    private IReadOnlyList<PlanTargetKind> Kinds => OnPart ? [PlanTargetKind.Vm] : TargetKinds;

    private IEnumerable<PlannableAction> Offered => PlannableActions.Offered(_Form!.TargetKind)
        .Where(a => !OnPart || ActionScheduleRules.Functions(a.Step!.Value).All(f => _Access.HoldsInDatacenter(f, _Form.DatacenterId)));

    private void ToggleNode(string node, bool on)
    {
        if (on)
            _Form!.NodeNames.Add(node);
        else
            _Form!.NodeNames.Remove(node);
    }

    private static readonly DayOfWeek[] WeekDays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private ActionPlannerForm? _Form;
    private IReadOnlyList<DatacenterDto> _Datacenters = [];
    private IReadOnlyList<GuestSummary> _Guests = [];
    private IReadOnlyDictionary<int, string?> _AgentGaps = new Dictionary<int, string?>();
    private IReadOnlyDictionary<int, IReadOnlyList<string>> _Vnets = new Dictionary<int, IReadOnlyList<string>>();
    private string? _ClusterName;
    private IReadOnlyList<string> _Nodes = [];
    private IReadOnlyList<(string Id, string Name)> _PbsServers = [];
    private IReadOnlyDictionary<string, DatacenterProtection> _PbsProtection = new Dictionary<string, DatacenterProtection>();
    private IReadOnlyList<(string Id, string Name)> _DockerHosts = [];
    private IReadOnlyList<string> _Storages = [];
    private IReadOnlyList<PbsOverviewDto> _PbsOverviews = [];

    private IEnumerable<string> PbsStores => _PbsOverviews.FirstOrDefault(p => p.Server.Id == _Form?.TargetId)?.Datastores.Select(d => d.Name) ?? [];

    private static string GroupLabel(PbsGroupRef g) => string.IsNullOrEmpty(g.Namespace) ? $"{g.BackupType}/{g.BackupId}" : $"{g.Namespace} › {g.BackupType}/{g.BackupId}";

    /// <summary>Settings of the actions whose window chooses them (CPU profile, backup job, PBS groups): on one line.</summary>
    private static string Summary(ActionStepEdit step) => step.Kind switch
    {
        ActionStepKind.NodeGovernor => string.IsNullOrEmpty(step.Governor) ? T("Profil à choisir") : step.Governor,
        ActionStepKind.BackupJobSwitch => string.IsNullOrEmpty(step.BackupJob) ? T("Job à choisir") : $"{step.BackupJob} : {(step.JobEnabled ? T("activer") : T("couper"))}",
        _ => string.IsNullOrEmpty(step.Storage) || step.Groups.Count == 0 ? T("Groupes à choisir")
            : $"{step.Storage} : {ObjectList.Values(step.Groups.Take(3).Select(GroupLabel))}{(step.Groups.Count > 3 ? T(" et {0} de plus", step.Groups.Count - 3) : "")}"
    };

    private IReadOnlyList<string> _DiskStorages = [];
    private IReadOnlyList<string> _BackupJobs = [];
    private ErrorDetail? _Error;
    private int _FromInventory;
    private bool _Ready;
    private bool _Busy;
    private bool _LoadingGuests;
    private int? _LoadedFor = -1;
    // Saved name and datacenter: Delete targets the schedule being removed, not the name being typed (kept draft included).
    private string? _StoredName;
    private string? _StoredDatacenterId;

    /// <summary>Schedule to edit; none: new.</summary>
    [Parameter]
    public int? Id { get; set; }

    /// <summary>Pre-filled datacenter (from the Inventory).</summary>
    [SupplyParameterFromQuery(Name = "dc")]
    public string? Dc { get; set; }

    /// <summary>Pre-filled VMs, separated by commas (from the Inventory).</summary>
    [SupplyParameterFromQuery(Name = "vms")]
    public string? Vms { get; set; }

    /// <summary>Day chosen in the planner's calendar ("2026-10-27").</summary>
    [SupplyParameterFromQuery(Name = "day")]
    public string? Jour { get; set; }

    /// <summary>Time chosen in the calendar ("14:30").</summary>
    [SupplyParameterFromQuery(Name = "hour")]
    public string? Heure { get; set; }

    private string? _AppliedSlot;

    private int Key => Id ?? 0;

    /// <summary>VMs handled at the same time (public setting "planificateur.actions.paralleles").</summary>
    private int _Parallel = (int)SettingRules.DefaultInteger(ActionPlannerSettings.Parallelism);

    private string DatacenterName => _Datacenters.FirstOrDefault(d => d.Id == _Form?.DatacenterId)?.Name ?? "";

    private ActionScheduleRequest Request => _Form!.ToRequest(TimeZoneInfo.Local);

    /// <summary>Subtitle of the action sequence: "one VM / one node / one server after the other" according to the target.</summary>
    private string StepsHint()
    {
        var count = Words.N(_Form!.Steps.Count, T("action"), T("actions"));
        if (ActionScheduleRules.RunsVmChains(_Form.TargetKind, _Form.Steps.Select(s => s.Kind)))
            return _Parallel == 1
                ? T("{0} par VM, une VM à la fois ; un échec arrête cette VM seulement", count)
                : T("{0} par VM, {1} VM à la fois ; un échec arrête cette VM seulement", count, _Parallel);
        return _Form.TargetKind switch
        {
            PlanTargetKind.Node => T("{0}, un nœud après l'autre, arrêt à la première erreur", count),
            PlanTargetKind.Pbs or PlanTargetKind.Docker => T("{0}, un serveur après l'autre, arrêt à la première erreur", count),
            _ => T("{0}, l'une après l'autre, arrêt à la première erreur", count)
        };
    }

    private string? _Problem => _Form is null ? null : ActionScheduleRules.Validate(Request, DateTimeOffset.Now);

    /// <summary>No datacenter, or nothing ticked in "Target" (no VM, no node…): there is nothing to arm yet, the button is greyed with this reason.</summary>
    private string? _NoTarget => _Form is null ? null
        : string.IsNullOrWhiteSpace(Request.DatacenterId) ? Entities.Resources.Messages.ActionPlanner_Validation_Datacenter
        : PlanTargetRules.Validate(Request.TargetKind, Request.VmIds, Request.NodeNames, Request.TargetId, Request.DatacenterId);

    private DateTimeOffset? _Next => _Form is null || _Problem is not null ? null : ActionScheduleRules.Next(Request.When, DateTimeOffset.Now, TimeZoneInfo.Local);

    /// <summary>
    ///     Schedule on a PBS server: "Arm and schedule arms the DC AND the PBS", with a single code or a single passkey signature; null otherwise.
    /// </summary>
    private OperationTarget? PbsTarget =>
        Target is not null && _Form!.TargetKind == PlanTargetKind.Pbs && _Form.TargetId is { } id && _PbsServers.FirstOrDefault(p => p.Id == id) is { Name: { } name }
            ? new OperationTarget(new DatacenterRef(id, name, _PbsProtection.GetValueOrDefault(id, DatacenterProtection.Production)), name, EndpointKind.Pbs, ArmingRequired: !IsOnlyRenamed)
            : null;

    /// <summary>The schedule as it was opened, null when a save has to approve it (new, or waiting to be saved).</summary>
    private ActionScheduleRequest? _Approved;

    /// <summary>Only its name changes: free, what was approved stays.</summary>
    private bool IsOnlyRenamed => _Approved is { } approved && Request is var request && approved.Name != request.Name
                                  && JsonSerializer.Serialize(approved with { Name = request.Name }) == JsonSerializer.Serialize(request);

    /// <summary>Target card of the bottom bar: datacenter, VMs and nodes; armed when it is saved, for all its runs.</summary>
    private OperationTarget? Target
    {
        get
        {
            var dc = _Datacenters.FirstOrDefault(d => d.Id == _Form?.DatacenterId);
            if (dc is null)
                return null;
            var nodes = _Guests.Where(g => _Form!.VmIds.Contains(g.VmId)).Select(g => g.Node).Distinct().Order().ToList();
            var scope = _Form!.TargetKind == PlanTargetKind.Node && _Form.NodeNames.Count == 0 ? T("Aucun objet choisi")
                : _Form.TargetKind == PlanTargetKind.Node
                ? _Form.Steps.Any(s => NodeGuests(s.Kind) is not null)
                    ? T("Toutes les VM de {0}", ObjectList.Values(_Form.NodeNames.Order(StringComparer.Ordinal)))
                    : ObjectList.Values(_Form.NodeNames.Order(StringComparer.Ordinal))
                : _Form.TargetKind == PlanTargetKind.Cluster ? T("Le cluster du datacenter")
                : _Form.TargetKind is PlanTargetKind.Pbs or PlanTargetKind.Docker
                    ? _PbsServers.Concat(_DockerHosts).FirstOrDefault(o => o.Id == _Form.TargetId).Name ?? T("Aucun objet choisi")
                : _Form.TargetKind != PlanTargetKind.Vm ? T("Tout le datacenter")
                : nodes.Count == 0
                ? Words.N(_Form!.VmIds.Count, "VM", T("VM@@pluriel"))
                : T("{0} sur {1}", Words.N(_Form!.VmIds.Count, "VM", T("VM@@pluriel")), ObjectList.Values(nodes));
            return new OperationTarget(new DatacenterRef(dc.Id, dc.Name, dc.Protection), scope, ArmingRequired: !IsOnlyRenamed,
                Detail: IsOnlyRenamed ? null : T("Armement demandé à l'enregistrement, valable pour tous ses passages"), Passkey: PasskeyPlan.ForActionPlanRuns(_Form.Steps.Select(s => s.Kind)), PasskeyJob: "plan");
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        var key = Id ?? -1;
        if (_LoadedFor == key && _Form is not null && string.IsNullOrEmpty(Vms))
            return;
        await _Access.EnsureLoadedAsync();
        // Prerendering (F5, typed address): the page and the spinner right away, the readings once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        _LoadedFor = key;
        _Parallel = (int)Math.Max(1, await _PublicSettings.GetIntegerAsync(ActionPlannerSettings.Parallelism));
        _Datacenters = [.. ((await _Api.GetDatacentersAsync()).Data ?? []).Where(d => _Access.CanPlan(d.Id))];
        if (Id is { } id)
        {
            var response = await _Api.GetActionScheduleAsync(id);
            if (!response.Success || response.Data is null)
            {
                _Error = response.Error;
                return;
            }

            if (response.Data.Link is { } link)
            {
                _Navigation.NavigateTo(link);
                return;
            }

            _Form = _Draft.Get(Key) ?? ActionPlannerForm.From(response.Data, TimeZoneInfo.Local, DateTimeOffset.Now);
            (_StoredName, _StoredDatacenterId) = (response.Data.Name, response.Data.DatacenterId);
            _Approved = response.Data.IsToSave ? null : ActionPlannerForm.From(response.Data, TimeZoneInfo.Local, DateTimeOffset.Now).ToRequest(TimeZoneInfo.Local);
        }
        // "dc" of the address: the route name ("labo") or the identifier.
        else if (!string.IsNullOrEmpty(Vms) && (RouteNames.DatacenterId(Dc) ?? Dc) is { } dcId && _Datacenters.Any(d => d.Id == dcId))
        {
            _Form = new ActionPlannerForm { DatacenterId = dcId };
            _Form.VmIds.UnionWith(ActionPlannerForm.ParseVmIds(Vms));
            _FromInventory = _Form.VmIds.Count;
            Defaults(_Form);
        }
        else
        {
            _Form = _Draft.Get(Key);
            if (_Form is null)
            {
                _Form = new ActionPlannerForm { DatacenterId = _Datacenters.Count == 1 ? _Datacenters[0].Id : "" };
                Defaults(_Form);
            }
        }

        if (Id is null && PlanningAgendaRules.ParseSlot(Jour, Heure) is { } slot && _AppliedSlot != $"{Jour}|{Heure}")
        {
            _AppliedSlot = $"{Jour}|{Heure}";
            (_Form.Repeat, _Form.Day) = (ActionRepeat.Once, slot.Day);
            _Form.RunTime = slot.Time ?? _Form.RunTime;
        }

        _Draft.Set(Key, _Form);
        if (!string.IsNullOrEmpty(_Form.DatacenterId))
            await LoadDatacenterAsync(_Form.DatacenterId);
    }

    /// <summary>Suggested day and times: tomorrow 22:00 for a one-off, 03:00 for a repetition.</summary>
    private static void Defaults(ActionPlannerForm form)
    {
        form.Day = DateOnly.FromDateTime(DateTime.Now.AddDays(1));
        form.RunTime = new TimeOnly(22, 0);
        form.Time = new TimeOnly(3, 0);
        form.DayOfMonth = 1;
    }

    private async Task SelectDatacenterAsync(string id)
    {
        if (_Form is null || _Form.DatacenterId == id)
            return;
        _Form.DatacenterId = id;
        _Form.VmIds.Clear();
        _Form.NodeNames.Clear();
        _FromInventory = 0;
        foreach (var step in _Form.Steps)
            (step.TargetNode, step.Storage) = (null, null);
        await LoadDatacenterAsync(id);
    }

    /// <summary>VMs (excluding templates), nodes and backup storages of the chosen datacenter.</summary>
    private async Task LoadDatacenterAsync(string id)
    {
        if (OnPart && _Form!.TargetKind != PlanTargetKind.Vm)
            _Form.SetTarget(PlanTargetKind.Vm);
        _LoadingGuests = true;
        // Eight independent readings: started together, awaited afterwards (same result, one wait instead of eight).
        var dashboardTask = _Api.GetDashboardAsync(id);
        var storagesTask = _Api.GetBackupStoragesAsync(id);
        var backupJobsTask = _Api.GetBackupJobsAsync(id);
        var pbsServersTask = _Api.GetPbsOverviewsAsync();
        var dockerTask = _Api.GetDockerAsync();
        var overviewTask = _Api.GetDatacenterOverviewAsync(id);
        var vnetsTask = _Api.GetGuestVnetsAsync(id);
        var gapsTask = _Api.GetGuestAgentGapsAsync(id);
        var dashboard = await dashboardTask;
        var storages = await storagesTask;
        var backupJobs = await backupJobsTask;
        var pbsServers = await pbsServersTask;
        var docker = await dockerTask;
        var overview = await overviewTask;
        var vnets = await vnetsTask;
        var gaps = await gapsTask;
        if (_Form?.DatacenterId != id)
            return;
        // Planner objects: the PBS servers, and the Docker hosts of the chosen datacenter.
        _PbsProtection = (pbsServers.Data ?? []).ToDictionary(p => p.Server.Id, p => p.Server.Protection, StringComparer.Ordinal);
        _PbsOverviews = pbsServers.Data ?? [];
        _PbsServers = [.. (pbsServers.Data ?? []).Select(p => (p.Server.Id, p.Server.Name)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
        _DockerHosts = [.. (docker.Data?.Hosts ?? []).Where(h => h.DatacenterId == id)
            .Select(h => (h.VmId.ToString(CultureInfo.InvariantCulture), h.VmName)).OrderBy(h => h.VmName, StringComparer.CurrentCultureIgnoreCase)];
        _ClusterName = overview.Data?.Health.ClusterName;
        _Vnets = (vnets.Data ?? []).ToDictionary(g => g.VmId, g => g.Vnets);
        _AgentGaps = (gaps.Data ?? []).ToDictionary(g => g.VmId, string? (g) => g.Gap);
        _LoadingGuests = false;
        _Error = dashboard.Success ? null : dashboard.Error;
        _Guests = [.. (dashboard.Data?.Guests ?? []).Where(g => g.DatacenterId == id && !g.IsTemplate).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
        _Nodes = [.. (dashboard.Data?.Nodes ?? []).Where(n => n.DatacenterId == id).Select(n => n.Name).Order()];
        _Storages = [.. (storages.Data ?? []).Select(s => s.Storage).Order()];
        _BackupJobs = [.. (backupJobs.Data?.Jobs ?? []).Select(j => j.Id).Order(StringComparer.Ordinal)];
        // Disk storages: those the page offers for a VM of the datacenter (choice checked again by Proxmox along the way).
        var disks = _Guests.Count > 0 ? (await _Api.GetDiskTargetStoragesAsync(id, _Guests[0].VmId)).Data ?? [] : [];
        // Another datacenter chosen during this reading: its storages and selection are not touched.
        if (_Form?.DatacenterId != id)
            return;
        _DiskStorages = [.. disks.Select(s => s.Storage).Distinct(StringComparer.Ordinal).Order()];
        if (dashboard.Success)
            _Form.VmIds.IntersectWith(_Guests.Select(g => g.VmId));
    }

    private BulkSnapshotDialog? _SnapshotDialog;
    private BulkMigrationDialog? _MigrationDialog;
    private GuestPackagesDialog? _PackagesDialog;
    private NodeGovernorDialog? _GovernorDialog;
    private PlannerChangeDialog? _JobDialog;
    private PbsGroupsDialog? _GroupsDialog;
    private GuestDisksMoveDialog? _MoveDialog;
    private GuestBackupDialog? _BackupDialog;
    private DatacenterRef? _SampleDc;
    private IReadOnlyList<GuestSummary> _Sample = [];
    private GuestDetailDto? _SampleDetail;
    private GuestBackupsDto? _SampleBackups;
    private ActionStepKind _BackupKind = ActionStepKind.Backup;

    /// <summary>"Confirm the action" of a window: the action and its settings join the sequence.</summary>
    private void AddEdit(ActionStepEdit edit)
    {
        if (_Form is not null && _Form.CanAdd(edit.Kind))
            _Form.Steps.Add(edit);
    }

    /// <summary>VMs used as an example for the action's window: those of the target (checked VMs, VMs of the nodes), otherwise those of the datacenter.</summary>
    private IReadOnlyList<GuestSummary> SampleGuests()
    {
        var chosen = _Form!.TargetKind == PlanTargetKind.Node ? _Guests.Where(g => _Form.NodeNames.Contains(g.Node)) : _Guests.Where(g => _Form.VmIds.Contains(g.VmId));
        var list = chosen.ToList();
        return [.. (list.Count > 0 ? list : _Guests).Take(20)];
    }

    /// <summary>Adds the action: its existing window opens in scheduling mode, an action without settings is added directly.</summary>
    private async Task AddStepAsync(ActionStepKind kind)
    {
        // CPU profile, backup job, PBS groups: their window does not depend on an example VM.
        switch (kind)
        {
            case ActionStepKind.NodeGovernor when _GovernorDialog is not null:
                await _GovernorDialog.ShowAsync();
                return;
            case ActionStepKind.BackupJobSwitch when _JobDialog is not null:
                await _JobDialog.ShowScheduleAsync();
                return;
            case ActionStepKind.PbsVerifyGroups when _GroupsDialog is not null:
                await _GroupsDialog.ShowScheduleAsync();
                return;
        }

        var dc = _Datacenters.FirstOrDefault(d => d.Id == _Form?.DatacenterId);
        var sample = _Form is null || dc is null ? [] : SampleGuests();
        if (dc is null || sample.Count == 0 || kind is not (ActionStepKind.Snapshot or ActionStepKind.Migrate or ActionStepKind.PackagesUpdate or ActionStepKind.MoveDisks or ActionStepKind.Backup or ActionStepKind.BackupUncovered))
        {
            AddStep(kind);
            return;
        }

        _SampleDc = new DatacenterRef(dc.Id, dc.Name, dc.Protection);
        _Sample = sample;
        switch (kind)
        {
            case ActionStepKind.Snapshot when _SnapshotDialog is not null:
                await _SnapshotDialog.OpenAsync([(_SampleDc, sample)], null);
                return;
            case ActionStepKind.Migrate when _MigrationDialog is not null:
                await InvokeAsync(StateHasChanged);
                await _MigrationDialog.ShowAsync();
                return;
            case ActionStepKind.PackagesUpdate when _PackagesDialog is not null:
                await _PackagesDialog.OpenAsync([.. sample.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })]);
                return;
        }

        // Windows of a VM (storage, mode, disks): the first example VM provides its disks and the storages of its node.
        var detail = await _Api.GetGuestAsync(dc.Id, sample[0].VmId);
        var backups = kind is ActionStepKind.Backup or ActionStepKind.BackupUncovered ? (await _Api.GetBackupsAsync(dc.Id, sample[0].VmId)).Data : null;
        if (detail.Data is null || (kind != ActionStepKind.MoveDisks && backups is null))
        {
            AddStep(kind);
            return;
        }

        (_SampleDetail, _SampleBackups, _BackupKind) = (detail.Data, backups, kind);
        await InvokeAsync(StateHasChanged);
        if (kind == ActionStepKind.MoveDisks && _MoveDialog is not null)
            await _MoveDialog.ShowAsync();
        else if (_BackupDialog is not null)
            await _BackupDialog.ShowAsync();
    }

    private void AddStep(ActionStepKind kind) =>
        _Form!.Steps.Add(new ActionStepEdit { Kind = kind, Storage = kind is ActionStepKind.Backup or ActionStepKind.BackupUncovered ? (_Storages is [var first, ..] ? first : null) : null });

    private static IReadOnlyList<SelectOption<string>> StorageOptions(IReadOnlyList<string> storages) =>
        [new("", T("Choisir un stockage")), .. storages.Select(s => new SelectOption<string>(s, s))];

    private IReadOnlyList<SelectOption<string>> TargetNodeOptions =>
        [new("", T("Choisir le nœud cible")), .. _Nodes.Select(n => new SelectOption<string>(n, n))];

    private static IReadOnlyList<SelectOption<string>> ModeOptions =>
    [
        new("", T("Mode par défaut")), new(nameof(BackupMode.Snapshot), T("Snapshot (à chaud)")), new(nameof(BackupMode.Suspend), T("Suspend")),
        new(nameof(BackupMode.Stop), T("Stop (VM arrêtée pendant la copie)"))
    ];

    private static IReadOnlyList<SelectOption<string>> RepeatOptions =>
    [
        new(nameof(ActionRepeat.Daily), T("Chaque jour")), new(nameof(ActionRepeat.Weekly), T("Chaque semaine")), new(nameof(ActionRepeat.Monthly), T("Chaque mois"))
    ];

    private static void SetMode(ActionStepEdit step, string? value) =>
        step.BackupMode = Enum.TryParse<BackupMode>(value, out var mode) ? mode : null;

    private void SetRepeat(string? value)
    {
        if (Enum.TryParse<ActionRepeat>(value, out var repeat) && repeat != ActionRepeat.Once)
            _Form!.Repeat = repeat;
    }

    private void ToggleDay(DayOfWeek day)
    {
        if (!_Form!.Days.Remove(day))
            _Form.Days.Add(day);
    }

    private static string DayName(DayOfWeek day) => CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(day);

    private static string DayInitial(DayOfWeek day) => DayName(day)[..1].ToUpper(CultureInfo.CurrentCulture);

    /// <summary>Action of a node that acts on all its VMs (start, shut down, reboot, migrate): named as such, never "the VM".</summary>
    private PlannableAction? NodeGuests(ActionStepKind kind) =>
        PlannableActions.NodeGuests(_Form!.TargetKind, kind);

    private static string Hint(ActionStepKind kind) => kind switch
    {
        ActionStepKind.Snapshot => T("sur chaque VM, avant la suite"),
        ActionStepKind.PackagesUpdate => T("toutes les mises à jour, par l'agent QEMU"),
        ActionStepKind.DeleteSnapshot => T("celui de l'action Snapshot, si tout a réussi"),
        ActionStepKind.Backup => T("vers le stockage choisi"),
        ActionStepKind.Migrate => T("vers un autre nœud du datacenter"),
        ActionStepKind.Reboot => T("redémarrage propre"),
        ActionStepKind.Start => T("démarre la VM si elle est arrêtée"),
        ActionStepKind.RollbackLast => T("celui de la suite, sinon le plus récent"),
        ActionStepKind.RollbackLastDelete => T("retour au dernier snapshot, puis suppression"),
        ActionStepKind.MoveDisks => T("tous ses disques, vers le stockage choisi"),
        ActionStepKind.HaAdd => T("dans son état du moment"),
        ActionStepKind.HaRemove => T("retire la VM de la haute disponibilité"),
        ActionStepKind.NicUnplug => T("coupe le lien de chaque carte, la ligne est gardée"),
        ActionStepKind.NicPlug => T("rétablit le lien de chaque carte"),
        ActionStepKind.EjectCds => T("retire les ISO de tous les lecteurs"),
        ActionStepKind.NodeStart => T("par l'IPMI, s'il est éteint"),
        ActionStepKind.NodeShutdown => T("vidé d'abord, le passage n'attend pas le rallumage"),
        ActionStepKind.NodeReboot => T("vidé, redémarré, VM ramenées"),
        ActionStepKind.NodeMaintenance => T("assistant : vider, mettre à jour, redémarrer, ramener"),
        ActionStepKind.NodeEvacuate => T("chaque VM vers un autre nœud"),
        ActionStepKind.NodeReturn => T("remet sur le nœud les VM évacuées"),
        ActionStepKind.NodeUpdate => T("paquets du nœud, vidé d'abord"),
        ActionStepKind.NodeRefreshPackages => T("apt update seul, sans rien installer"),
        ActionStepKind.NodeSshScript => T("script de la clé SSH sur le nœud"),
        ActionStepKind.NodeGovernor => T("gardé au redémarrage"),
        ActionStepKind.NodeHostBackup => T("vers le PBS"),
        // Actions of a cluster, a PBS or Docker: the catalog help.
        _ when PlannableActions.All.FirstOrDefault(a => a.Step == kind && a.Target is not (PlanTargetKind.Vm or PlanTargetKind.Node)) is { } action => T(action.Hint),
        ActionStepKind.Shutdown => T("arrêt propre (ACPI ou agent)"),
        // Other actions of a VM (Protect, Remove protection…): the catalog help, never that of the shutdown.
        _ => PlannableActions.All.FirstOrDefault(a => a.Step == kind) is { } other ? T(other.Hint) : ""
    };

    private OperationTargetCard? _TargetCard;

    /// <summary>Passkey proof of the schedule (production under passkey), signed at arming just before sending.</summary>
    private ActionScheduleRequest Signed(ActionScheduleRequest request) => request with { Passkey = _TargetCard?.SignedJob };

    private async Task SaveAsync()
    {
        if (_Form is null || _Problem is not null || _Busy)
            return;
        _Busy = true;
        _Error = null;
        var request = Request;
        var saved = await _Runner.RunClientInFormAsync(
            () => Id is { } id ? _Api.UpdateActionScheduleAsync(id, Signed(request)) : _Api.CreateActionScheduleAsync(Signed(request)),
            request.Name, Id is null ? T("{0} : programmation créée.", request.Name) : T("{0} : programmation enregistrée.", request.Name), error => _Error = error);
        _Busy = false;
        if (saved is null)
        {
            // Refusal shown at the top of the form while the page is at the bottom ("Arm and schedule" bar): scrolled into view.
            if (_Error is not null)
            {
                StateHasChanged();
                await _Js.TryVoidAsync("scrollHelper.reveal", "apf-error");
            }
            return;
        }
        _Draft.Clear(Key);
        // Overlap (same VM, same minute): saved anyway, reported on screen.
        foreach (var warning in saved.Warnings)
            _Toasts.ShowWarning(warning, request.Name);
        _Navigation.NavigateTo(AppLinks.ActionPlanner);
    }

    /// <summary>Deletes the open schedule (same confirmation and same texts as the list menu), then goes back to the planner.</summary>
    private async Task DeleteAsync()
    {
        if (_Form is null || Id is not { } id || _Busy)
            return;
        _Busy = true;
        try
        {
            var name = _StoredName ?? _Form.Name;
            var dcId = _StoredDatacenterId ?? _Form.DatacenterId;
            var dc = _Datacenters.FirstOrDefault(d => d.Id == dcId);
            var target = new OperationTarget(new DatacenterRef(dcId, dc?.Name ?? DatacenterName, dc?.Protection ?? DatacenterProtection.Production), name, ArmingRequired: false);
            var done = await _Runner.RunClientAsync(new ConfirmDialogRequest($"{T("Supprimer")} : {name}", T("La programmation part dans la corbeille ; rien ne touche Proxmox."), T("Supprimer"), Danger: true, Target: target),
                async () =>
                {
                    var response = await _Api.DeleteActionScheduleAsync(id);
                    return response.Success ? ApiResponse<string>.Ok(name) : ApiResponse<string>.Fail(response.Error!);
                }, name, T("{0} : programmation mise à la corbeille.", name));
            if (done is null)
                return;
            _Draft.Clear(Key);
            _Navigation.NavigateTo(AppLinks.ActionPlanner);
        }
        finally
        {
            _Busy = false;
        }
    }

    private Task CancelAsync()
    {
        _Draft.Clear(Key);
        _Navigation.NavigateTo(AppLinks.ActionPlanner);
        return Task.CompletedTask;
    }
}
