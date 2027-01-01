using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.AspNetCore.Components;
using Wilco.Services;
using static Entities.Localization.Text;
using static Entities.Services.MaintenanceWizardLabelRules;

namespace Wilco.Shared.Components.Proxmox;

/// <summary>Maintenance of a node or the cluster: state, preview, choices and launch (the markup stays in NodeMaintenanceWizard.razor).</summary>
public sealed partial class NodeMaintenanceWizard
{
    private MaintenanceLaunchDialog? _Launch;

    /// <summary>List open under a square of the "choice" state.</summary>
    private enum PickList
    {
        /// <summary>The one that follows: the datacenters when no datacenter is chosen, otherwise the servers.</summary>
        Auto,
        None,
        Datacenter,
        Node
    }

    /// <summary>Presets: short label, operations, icon, sub-line, explanation (on hover).</summary>
    private (string Label, MaintenanceOperations Operations, string Icon, string Sub, string Hint)[] Presets =>
    [
        (MaintenancePlanner.AllPresetLabel(UpdatesPending), MaintenanceOperations.All, "bi-arrow-repeat", T("tout le cycle"),
            T("Préparer, mettre en maintenance, évacuer, mettre à jour, redémarrer si besoin, contrôler, sortir de maintenance et récupérer les VM")),
        (T("Mettre à jour seulement"), MaintenancePlanner.UpdateOnly, "bi-box-arrow-in-down", T("sur place"),
            T("Mettre à jour les paquets sur place, sans vider ni redémarrer le nœud ; les VM restent où elles sont")),
        (T("Redémarrer"), MaintenancePlanner.RebootOnly, "bi-bootstrap-reboot", T("sans mise à jour"),
            T("Évacuer le nœud, le redémarrer, contrôler, sortir de maintenance et ramener ses VM, sans mise à jour")),
        (T("Évacuer"), MaintenancePlanner.EvacuateOnly, "bi-box-arrow-right", T("vider le nœud"),
            T("Vider le nœud (avec le contrôle du nœud vide), sans le mettre à jour")),
        (T("Nœud déjà vide"), MaintenancePlanner.UpdateEmptyNode, "bi-hdd", T("sans évacuer"),
            T("Préparer, mettre en maintenance, mettre à jour, redémarrer si besoin, contrôler, sortir de maintenance")),
        (T("Récupérer"), MaintenancePlanner.ReturnOnly, "bi-box-arrow-in-left", T("ramener les VM"),
            T("Après une évacuation (ou un ancien arrêt) : contrôler le nœud, le sortir de maintenance et ramener ses VM évacuées"))
    ];

    /// <summary>Package updates are waiting on this node (preview loaded): "All" becomes "Update, then reboot".</summary>
    private bool UpdatesPending => _Preview is { Packages.Count: > 0 };

    private MaintenancePreviewDto? _Preview;

    /// <summary>What the last recalculation of the preview changed (VM arrived or gone, target changed): "Plan recalculated"; empty otherwise.</summary>
    private IReadOnlyList<string> _PlanChanges = [];
    private ErrorDetail? _Error;
    private string? _Invalid;
    private string? _LoadedKey;
    private bool? _LocalOpen;
    private bool? _StoppedOpen;

    /// <summary>Foldable list: open by default up to 5 VMs, folded beyond that; the person's click takes precedence.</summary>
    private bool LocalOpen(int count) => _LocalOpen ?? count <= 5;

    private bool StoppedOpen(int count) => _StoppedOpen ?? count <= 5;

    private bool _Loading;
    private bool _Starting;

    /// <summary>Arrival storage of the local disks per target node, chosen here, sent with the request and kept by the schedule.</summary>
    private readonly Dictionary<string, string> _Arrivals = new(StringComparer.Ordinal);
    private bool _BackToChoice;
    private PickList _Open = PickList.Auto;
    private MaintenanceOperations _Operations = MaintenanceOperations.All;
    private MaintenanceRebootMode _Reboot = MaintenanceRebootMode.IfRequired;
    private MaintenanceUpdateMode? _UpdateMode;
    private MaintenanceNonMigratable _NonMigratable = MaintenanceNonMigratable.Cancel;
    private bool _DeleteSnapshots;
    private int _Parallelism;

    /// <summary>Simultaneous local-disk migrations at the start (0: not read from the preview yet).</summary>
    private int _LocalParallelism;
    private readonly CtsSlot _Pending = new();

    // The whole cluster: the most recent preview and plan only; an older response (other datacenter,
    // other action or mode, earlier order) arriving last is discarded.
    private readonly CtsSlot _ClusterPending = new();
    private readonly CtsSlot _PlanPending = new();

    /// <summary>VMs chosen to be shut down during the maintenance (not enough room elsewhere), in the order of the choice.</summary>
    private readonly List<int> _ShutdownVmIds = [];

    /// <summary>VMs whose local CD is removed before migration ("Remove the CD then migrate").</summary>
    private readonly List<int> _EjectCdVmIds = [];

    /// <summary>VMs whose blocking snapshots are deleted before their migration, chosen one by one.</summary>
    private readonly List<int> _DeleteSnapshotVmIds = [];

    /// <summary>"Update only" chosen: the request goes in place (no evacuation, no restart).</summary>
    private bool _InPlace;

    /// <summary>Running VMs left powered on on the node (partial maintenance).</summary>
    private readonly List<int> _RunningStayVmIds = [];

    /// <summary>Evacuated VMs that "Bring back" does not bring back.</summary>
    private readonly List<int> _ReturnStayVmIds = [];

    /// <summary>Stopped VMs and containers left on the node (maintenance of a node); the others leave.</summary>
    private readonly List<int> _StoppedStayVmIds = [];

    /// <summary>VMs with no room under the reserve that the person moves anyway ("Continue and move it anyway").</summary>
    private readonly List<int> _MoveAnywayVmIds = [];

    /// <summary>VMs refused on return by the reserve alone that the person brings back anyway ("Bring back anyway").</summary>
    private readonly List<int> _ReturnAnywayVmIds = [];

    /// <summary>"Stop the update" chosen before launch: nothing starts as long as a blocked VM has no choice.</summary>
    private bool _Halted;

    /// <summary>"To decide" reopened with "Edit" while everything is settled (folded by default).</summary>
    private bool _DecideOpen;

    /// <summary>VM groups opened or folded by hand; absent: the rule (<see cref="MaintenanceFateRules.OpenByDefault" />).</summary>
    private readonly Dictionary<MaintenanceFate, bool> _FateOpen = [];

    /// <summary>Groups whose lines are all shown ("see all").</summary>
    private readonly HashSet<MaintenanceFate> _FateAll = [];

    /// <summary>Lines shown in an open group before "see all".</summary>
    private const int FateRows = 8;

    /// <summary>Nodes excluded from the evacuation plan (a click on a host of "Where the VMs go").</summary>
    private readonly List<string> _ExcludedNodes = [];

    /// <summary>"By hand" steps: the job waits for a go-ahead before each one.</summary>
    private MaintenanceOperations _ManualOperations;

    /// <summary>Datacenters read in full (offered for choice), null until they are read.</summary>
    [Parameter]
    public IReadOnlyList<DatacenterDto>? Datacenters { get; set; }

    /// <summary>The person sees datacenters, but none in full.</summary>
    [Parameter]
    public bool PartialOnly { get; set; }

    /// <summary>Chosen datacenter, null otherwise.</summary>
    [Parameter]
    public DatacenterDto? Datacenter { get; set; }

    /// <summary>Chosen server (node), empty otherwise.</summary>
    [Parameter]
    public string? Node { get; set; }

    /// <summary>Servers of the chosen datacenter and their state (VMs, RAM, VMs to bring back, maintenance), null until they are read.</summary>
    [Parameter]
    public IReadOnlyList<NodeMaintenanceStatusDto>? Nodes { get; set; }

    /// <summary>Choice of a datacenter (the page then forgets the server).</summary>
    [Parameter]
    public EventCallback<string> DatacenterChanged { get; set; }

    /// <summary>Choice of a server.</summary>
    [Parameter]
    public EventCallback<string> NodeChanged { get; set; }

    /// <summary>Operations ticked on opening (preset), all otherwise.</summary>
    [Parameter]
    public MaintenanceOperations? Preset { get; set; }

    /// <summary>"Zone by zone" on at opening (link from Tools › Ceph); the person can turn it off.</summary>
    [Parameter]
    public bool ByZone { get; set; }

    /// <summary>Steps of the tool (Evacuate, Bring back: reduced timeline, without presets or "The whole cluster"); null: the whole maintenance.</summary>
    [Parameter]
    public MaintenanceOperations? Steps { get; set; }

    /// <summary>Title of the wizard ("Evacuate", "Bring back"), "Maintenance" by default.</summary>
    [Parameter]
    public string Heading { get; set; } = T("Maintenance");

    /// <summary>Sentence of the "choice" state, according to the tool.</summary>
    private string ChoiceLead => MaintenanceWizardLabelRules.ChoiceLead(Steps);

    /// <summary>Tooltip of the title: the tool, the script it replaces, what it does.</summary>
    [Parameter]
    public string? TitleHint { get; set; }

    /// <summary>Maintenance started.</summary>
    [Parameter]
    public EventCallback<JobDto> OnStarted { get; set; }

    /// <summary>Schedule reopened from Tasks to modify it: its choices on opening, "Later" at its time.</summary>
    [Parameter]
    public ScheduledMaintenanceDto? Schedule { get; set; }

    private string LaunchTitle => Steps is null ? string.Format(CultureInfo.CurrentCulture, Messages.Ui_Maintenance_StartTitle, Node) : $"{Heading} {Node}";

    private string LaunchPlan => _Preview is { } preview
        ? string.Format(CultureInfo.CurrentCulture, Messages.Ui_Maintenance_StartMessage, preview.Plan.Count, ObjectList.Block(preview.Plan.Select(p => p.Label)))
        : "";

    /// <summary>Under the plan, one line each: VMs shut down during the maintenance, steps launched by hand.</summary>
    private IReadOnlyList<string> LaunchDetails => MaintenanceWizardStepRules.LaunchDetails(_Preview?.Guests, _ShutdownVmIds, _ManualOperations, Effective,
        Node, _NonMigratable == MaintenanceNonMigratable.Shutdown);

    private bool HasNode => !string.IsNullOrEmpty(Node);

    /// <summary>"The whole cluster" choice: update of all servers, one after another.</summary>
    private bool IsCluster => Node == MaintenancePlanner.ClusterChoice;

    /// <summary>"Choice" state: datacenter or server to choose, or back to the choice through a title pill.</summary>
    private bool Choosing => Datacenter is null || !HasNode || _BackToChoice;

    private PickList OpenList => _Open == PickList.Auto ? Datacenter is null ? PickList.Datacenter : PickList.Node : _Open;

    /// <summary>Operations retained by the API (dependencies imposed, Bring back pointless or after a shutdown removed), the ticked ones as long as there is no preview.</summary>
    private MaintenanceOperations Effective => _Preview?.Operations ?? _Operations;

    /// <summary>The node shuts down or restarts (full cycle): "Leave running" is not offered, only "Leave: blocks" remains.</summary>
    private bool NodeGoesDown => MaintenancePlanner.NodeGoesDown(Effective, _InPlace);

    /// <summary>Running VMs that cannot leave ("VMs that cannot migrate" pill in yellow).</summary>
    private int StuckRunning => MaintenanceWizardStepRules.StuckRunning(_Preview);

    protected override async Task OnParametersSetAsync()
    {
        await _Access.EnsureLoadedAsync();
        var key = $"{Datacenter?.Id}|{Node}|{Preset}|{Schedule?.Id}";
        if (key == _LoadedKey)
            return;
        _LoadedKey = key;
        _BackToChoice = false;
        _PreviewError = null;
        _Operations = Preset is { } preset && preset != MaintenanceOperations.None ? preset : MaintenanceOperations.All;
        _Reboot = MaintenancePlanner.RebootModeFor(_Operations, MaintenanceRebootMode.IfRequired);
        _ShutdownVmIds.Clear();
        _FateOpen.Clear();
        _FateAll.Clear();
        _DecideOpen = false;
        _RunningStayVmIds.Clear();
        _ReturnStayVmIds.Clear();
        _StoppedStayVmIds.Clear();
        _MoveAnywayVmIds.Clear();
        _ReturnAnywayVmIds.Clear();
        _Arrivals.Clear();
        _Halted = false;
        _ExcludedNodes.Clear();
        _ManualOperations = MaintenanceOperations.None;
        // "In place" and CDs to remove: those of the reopened schedule, otherwise reset (other node, other datacenter, other preset).
        (_InPlace, var ejectCd) = MaintenanceWizardStepRules.OpeningInPlaceAndCd(Schedule?.Maintenance);
        _EjectCdVmIds.Clear();
        _DeleteSnapshotVmIds.Clear();
        _EjectCdVmIds.AddRange(ejectCd);
        // Reopened schedule: its choices as they are; otherwise "Put in maintenance" unticks itself by default without a VM under HA.
        _HaDefaultPending = Schedule?.Maintenance is null;
        // Other node or other datacenter: the choices of the previous opening (including "delete the snapshots") never carry over.
        (_UpdateMode, _NonMigratable, _DeleteSnapshots, _Parallelism, _LocalParallelism) = (null, MaintenanceNonMigratable.Cancel, false, 0, 0);
        _ClusterMode = null;
        if (Schedule?.Maintenance is { } scheduled)
        {
            // Reopened schedule: its choices, as they will go at the set time.
            (_Operations, _Reboot, _UpdateMode, _NonMigratable, _DeleteSnapshots, _Parallelism) = (scheduled.Operations, scheduled.Reboot, scheduled.UpdateMode,
                scheduled.NonMigratable, scheduled.DeleteSnapshots, scheduled.Parallelism);
            _LocalParallelism = scheduled.LocalDiskParallelism;
            _ShutdownVmIds.AddRange(scheduled.ShutdownVmIds);
            _DeleteSnapshotVmIds.AddRange(scheduled.DeleteSnapshotVmIds);
            _RunningStayVmIds.AddRange(scheduled.RunningStayVmIds);
            _ReturnStayVmIds.AddRange(scheduled.ReturnStayVmIds);
            _MoveAnywayVmIds.AddRange(scheduled.MoveAnywayVmIds);
            _ReturnAnywayVmIds.AddRange(scheduled.ReturnAnywayVmIds);
            _StoppedStayVmIds.AddRange(scheduled.StoppedStayVmIds);
            _ExcludedNodes.AddRange(scheduled.ExcludedNodes);
            foreach (var (node, storage) in scheduled.ArrivalStorages)
                _Arrivals[node] = storage;
            _ManualOperations = scheduled.ManualOperations;
        }
        _Preview = null;
        _Error = null;
        _ClusterPending.Cancel();
        _PlanPending.Cancel();
        (_ClusterLoading, _PlanLoading) = (false, false);
        _Cluster = null;
        (_MigrationPlan, _ClusterOrder, _ClusterNonMigratable, _ClusterKeepMoved) = (null, null, MaintenanceNonMigratable.Cancel, false);
        _ClusterByZone = ByZone;
        _ClusterLocalDisks.Clear();
        _ClusterLocalDiskStorages.Clear();
        _ClusterStoppedStay.Clear();
        _ClusterArrivals.Clear();
        // Reopened cluster schedule: the "left" stopped VMs and the arrival storages come back as for a node.
        if (Schedule?.Maintenance is { } scheduledCluster)
        {
            _ClusterStoppedStay.AddRange(scheduledCluster.StoppedStayVmIds);
            foreach (var (node, storage) in scheduledCluster.ArrivalStorages)
                _ClusterArrivals[node] = storage;
        }
        _ClusterShutdown.Clear();
        _ClusterAction = Preset == MaintenancePlanner.RebootOnly ? ClusterMaintenanceAction.Reboot
            : Preset == MaintenancePlanner.MoveOnly ? ClusterMaintenanceAction.MoveOnly
            : ClusterMaintenanceAction.Update;
        ClearSimulation();
        if (Datacenter is not null && IsCluster)
            await LoadClusterAsync();
        else if (Datacenter is not null && HasNode)
            await LoadAsync();
    }

    // ============================================================================ choix

    private void ToggleList(PickList list) => _Open = OpenList == list ? PickList.None : list;

    private async Task ChooseDatacenterAsync(string id)
    {
        _Open = PickList.Auto;
        if (id == Datacenter?.Id)
        {
            // Same datacenter: the chosen server stays (back to the timeline if there is one).
            _BackToChoice = false;
            return;
        }

        await DatacenterChanged.InvokeAsync(id);
    }

    private async Task ChooseNodeAsync(string node)
    {
        _Open = PickList.Auto;
        if (node == Node)
        {
            _BackToChoice = false;
            return;
        }

        await NodeChanged.InvokeAsync(node);
    }

    /// <summary>Title pill: back to the choice, the list of that square open (the chosen server stays until another is picked).</summary>
    private void BackToChoice(PickList list)
    {
        _BackToChoice = true;
        _Open = list;
    }

    /// <summary>Click on a past step pill: "Prepare" goes back to the server choice.</summary>
    private void BackToStep(WizardStep step)
    {
        if (step == WizardStep.Prepare)
        {
            BackToChoice(PickList.Node);
        }
    }

    private void SetArrival(string node, string? storage)
    {
        if (string.IsNullOrEmpty(storage))
            _Arrivals.Remove(node);
        else
            _Arrivals[node] = storage;
    }

    /// <summary>Launch greyed out as long as a target node is waiting for its arrival storage (or has none with the room).</summary>
    private string? ArrivalReason(MaintenancePreviewDto preview) =>
        !preview.Operations.HasFlag(MaintenanceOperations.Evacuate) ? null
        : preview.ArrivalChoices.FirstOrDefault(c => c.Storages.Count == 0) is { } full ? T("Aucun stockage avec la place sur {0} : excluez ce nœud ou gardez ces VM", full.Node)
        : preview.ArrivalChoices.Any(c => !c.Storages.Any(s => s.Storage == _Arrivals.GetValueOrDefault(c.Node))) ? T("Choisissez le stockage d'arrivée des disques locaux")
        : null;

    // The ticked operations go as they are: the API imposes the dependencies, removes "Bring back" if there is nothing to bring back, and explains it.
    private MaintenanceRequest Request() => new()
    {
        Operations = _Operations, Reboot = _Reboot, UpdateMode = _UpdateMode, NonMigratable = _NonMigratable, DeleteSnapshots = _DeleteSnapshots,
        Parallelism = _Parallelism, LocalDiskParallelism = _LocalParallelism, ShutdownVmIds = [.. _ShutdownVmIds], MoveAnywayVmIds = [.. _MoveAnywayVmIds], StoppedStayVmIds = [.. _StoppedStayVmIds],
        RunningStayVmIds = [.. _RunningStayVmIds], ReturnStayVmIds = [.. _ReturnStayVmIds], ReturnAnywayVmIds = [.. _ReturnAnywayVmIds], ExcludedNodes = [.. _ExcludedNodes],
        ArrivalStorages = new Dictionary<string, string>(_Arrivals, StringComparer.Ordinal),
        EjectCdVmIds = [.. _EjectCdVmIds], DeleteSnapshotVmIds = [.. _DeleteSnapshotVmIds], UpdateInPlace = _InPlace,
        ManualOperations = MaintenancePlanner.ManualSent(_ManualOperations, _Operations, Effective)
    };

    /// <summary>Launch or schedule: the snapshots named by the displayed preview go with the request, only these will be deleted.</summary>
    private MaintenanceRequest LaunchRequest() => Request() with
    {
        SnapshotsSeen = MaintenanceSnapshotRules.AnyAsked(_DeleteSnapshots, _DeleteSnapshotVmIds) && _Preview is { } shown ? MaintenanceSnapshotRules.Seen(shown.Guests.Select(g => (g.VmId, g.Snapshots))) : null
    };

    /// <summary>Wizard step: prepare (choice), check (preview, refusals), run (ready).</summary>
    private WizardStep StepNow => Choosing ? WizardStep.Prepare
        // "Run: ready" only if the plan is ready too (impossible plan, arrival storage: "to fix").
        : IsCluster ? WizardSteps.Current(true, _Cluster is not null, (_Cluster is { } cluster && ClusterBlocked(cluster) is not null) || _Cluster?.ActiveJobId is not null)
        : WizardSteps.Current(true, _Preview is not null, _Preview?.Blocked is not null || _Preview?.ActiveJobId is not null);

    /// <summary>The short word of the current step: "to fix" if the preview refuses, "ready" at the last step, nothing during the choice.</summary>
    private string? StepNote => Choosing ? null
        : StepNow switch
        {
            WizardStep.Launch => T("prêt"),
            WizardStep.Verify when (IsCluster ? _Cluster is not null : _Preview is not null) => T("à régler"),
            _ => null
        };

    /// <summary>Automatic or by hand: a by-hand step waits for a go-ahead before starting.</summary>
    private void ToggleManualAsync(MaintenanceOperations operation) => _ManualOperations ^= operation;

    /// <summary>Choice for a non-migratable VM, applied to the request lists, preview read again.</summary>
    private async Task ChooseBlockerAsync(int vmId, string choice)
    {
        MaintenanceBlockerRules.Apply(choice, vmId, _EjectCdVmIds, _MoveAnywayVmIds, _ShutdownVmIds, _RunningStayVmIds, _DeleteSnapshotVmIds);
        _Halted = false;
        await LoadAsync();
    }

    /// <summary>
    ///     The verb alone, its explanation (written under the button), icon, tone and state of a choice for a non-migratable VM (Move, Shut down and Leave only).
    ///     "Remove the CD" is a "Move" (CD removed, the VM leaves); the deletion of the snapshots is always said: under the button, or once above when several VMs are held by theirs.
    /// </summary>
    private static (string Label, string Hint, string Icon, ActionTone Tone, bool On) BlockerChoice(MaintenanceGuestDto guest, string choice,
        MaintenanceBlockerOutcome outcome) => choice switch
    {
        MaintenanceBlockerRules.Eject => (T("Déplacer"), T("le CD retiré, puis migrée"), "bi-arrow-left-right", ActionTone.Violet, outcome == MaintenanceBlockerOutcome.EjectThenMigrate),
        MaintenanceBlockerRules.DeleteSnapshots => (T("Déplacer"), SnapshotsHint(guest), "bi-arrow-left-right", ActionTone.Violet,
            outcome == MaintenanceBlockerOutcome.DeleteSnapshotsThenMigrate),
        MaintenanceStuckRules.Move => (T("Déplacer"), T("vers {0}, même si la réserve est dépassée", guest.ForceTarget ?? ""), "bi-arrow-left-right", ActionTone.Violet,
            outcome == MaintenanceBlockerOutcome.MovedAnyway),
        MaintenanceStuckRules.Shutdown => (T("Éteindre"), T("pendant la maintenance, rallumée au retour"), "bi-power", ActionTone.Red, outcome == MaintenanceBlockerOutcome.ShutDown),
        _ => (T("Laisser"), T("allumée sur le nœud, la maintenance continue sans elle"), "bi-skip-end-fill", ActionTone.Grey,
            outcome == MaintenanceBlockerOutcome.StaysRunning)
    };

    private static string SnapshotsHint(MaintenanceGuestDto guest) => guest.Snapshots.Count == 1 ? T("supprime le snapshot") : T("supprime les snapshots");

    /// <summary>"3 choices made: a off · 23 HA VMs: tried, otherwise HA · stopped VMs left": the green line of "Nothing to decide".</summary>
    private string DecisionSummary(IReadOnlyList<MaintenanceGuestDto> blocked, IReadOnlyList<MaintenanceGuestDto> haRisk, IReadOnlyList<MaintenanceGuestDto> stopped)
    {
        var shutsAll = _NonMigratable == MaintenanceNonMigratable.Shutdown;
        var parts = blocked.Take(3)
            .Select(g => $"{g.Name}{T(" : ")}{MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerRules.Outcome(g, shutsAll, NodeGoesDown))}").ToList();
        if (blocked.Count > 3)
            parts.Add(blocked.Count == 4 ? T("+ 1 autre VM") : T("+ {0} autres VM", blocked.Count - 3));
        if (haRisk.Count > 0)
            parts.Add(haRisk.Count == 1 ? T("1 VM de la HA : tentée, sinon la HA") : T("{0} VM de la HA : tentées, sinon la HA", haRisk.Count));
        if (stopped.Count > 0)
        {
            parts.Add(MaintenanceStoppedRules.Summary(stopped.Select(g => g.VmId), _StoppedStayVmIds) switch
            {
                StoppedGuestsChoice.Migrate => T("VM éteintes migrées"),
                StoppedGuestsChoice.Stay => T("VM éteintes laissées"),
                _ => T("VM éteintes : au cas par cas")
            });
        }

        var count = blocked.Count + (haRisk.Count > 0 ? 1 : 0) + (stopped.Count > 0 ? 1 : 0);
        return $"{Words.N(count, T("choix fait"), T("choix faits"))}{T(" : ")}{string.Join(" · ", parts)}";
    }

    private static string FateLabel(MaintenanceFate fate) => fate switch
    {
        MaintenanceFate.Migrated => T("Migrées par {app}"),
        MaintenanceFate.HaMoved => T("Déplacées par la HA"),
        MaintenanceFate.Retried => T("Tentées au moment voulu"),
        MaintenanceFate.ShutDown => T("Éteintes pendant la maintenance"),
        _ => T("Restent sur le nœud")
    };

    private static string FateIcon(MaintenanceFate fate) => fate switch
    {
        MaintenanceFate.Migrated => "bi-arrow-left-right",
        MaintenanceFate.HaMoved => "bi-shield-check",
        MaintenanceFate.Retried => "bi-hourglass-split",
        MaintenanceFate.ShutDown => "bi-power",
        _ => "bi-pause-fill"
    };

    /// <summary>What happens to the group, in one sentence next to its title.</summary>
    private static string FateSub(MaintenanceFate fate, IReadOnlyList<MaintenanceGuestDto> members, string node, bool noKvm) => fate switch
    {
        MaintenanceFate.Migrated => MaintenanceWizardLabelRules.MigratedFate(node, noKvm),
        MaintenanceFate.HaMoved => members.Count(g => g.Status != "running") is var off and > 0
            ? T("la maintenance HA les prend, dont {0} arrêtées ; tentées avant, sinon la HA ; jamais éteintes", off)
            : T("la maintenance HA les prend ; tentées avant, sinon la HA ; jamais éteintes"),
        MaintenanceFate.Retried => T("sur la RAM relue ; au-delà du plafond on vous demande ; éteintes seulement si aucune place"),
        MaintenanceFate.ShutDown => T("arrêt propre, rallumées au retour du nœud"),
        _ => T("elles ne partent pas")
    };

    /// <summary>The fate of a VM, as a pill on its line.</summary>
    private string FateCell(MaintenanceGuestDto guest, MaintenanceFate fate) => fate switch
    {
        MaintenanceFate.HaMoved => T("déplacée par la HA"),
        MaintenanceFate.Migrated => guest.Target is null ? "—" : $"→ {guest.Target}",
        MaintenanceFate.Retried => guest is { Tried: true, ForceTarget: { } target } ? T("tentée → {0}", target) : T("tentée au moment voulu"),
        MaintenanceFate.ShutDown => T("éteinte"),
        _ => guest.Status == "running" && MaintenanceBlockerRules.Outcome(guest, false, NodeGoesDown) == MaintenanceBlockerOutcome.Asked ? T("à choisir")
            : guest.StayChosen ? T("reste allumée")
            : T("reste")
    };

    /// <summary>"Shut down X and Y during the maintenance": the preview's suggestion added to the chosen VMs, preview read again.</summary>
    private async Task ChooseShutdownAsync(IReadOnlyList<int> vmIds)
    {
        foreach (var id in vmIds.Where(id => !_ShutdownVmIds.Contains(id)))
            _ShutdownVmIds.Add(id);
        await LoadAsync();
    }

    /// <summary>A VM that the reserve refuses on return: brought back anyway (reserve ignored, physical RAM respected), or no longer; preview read again.</summary>
    private async Task ToggleReturnAnywayAsync(int vmId)
    {
        if (!_ReturnAnywayVmIds.Remove(vmId))
        {
            _ReturnAnywayVmIds.Add(vmId);
            _ReturnStayVmIds.Remove(vmId);
        }
        await LoadAsync();
    }

    /// <summary>A VM subject to the reserve again (a click on its pill); preview read again.</summary>
    private async Task ToggleMoveAnywayAsync(int vmId)
    {
        _MoveAnywayVmIds.Remove(vmId);
        await LoadAsync();
    }

    /// <summary>A destination host excluded from the plan, or put back (one click); preview read again, the plan recalculated on the others.</summary>
    private async Task ToggleExcludedAsync(string node)
    {
        if (!_ExcludedNodes.Remove(node))
            _ExcludedNodes.Add(node);
        await LoadAsync();
    }

    /// <summary>A VM shut down during the maintenance instead of leaving, or moved again; preview read again.</summary>
    private async Task ToggleShutdownAsync(int vmId)
    {
        if (!_ShutdownVmIds.Remove(vmId))
        {
            _ShutdownVmIds.Add(vmId);
            _RunningStayVmIds.Remove(vmId);
        }
        await LoadAsync();
    }

    /// <summary>Action for a running VM that can leave: migrate it, shut it down, or leave it running on the node.</summary>
    private static IReadOnlyList<SelectOption<string>> _GuestActionOptions =>
    [
        new(ActionMove, T("Migrer")),
        new(ActionShutdown, T("Éteindre")),
        new(ActionStay, T("La laisser allumée"))
    ];

    private const string ActionMove = "move";
    private const string ActionShutdown = "shutdown";
    private const string ActionStay = "stay";

    private static string GuestAction(MaintenanceGuestDto guest) => guest.StayChosen ? ActionStay : guest.ShutdownChosen ? ActionShutdown : ActionMove;

    /// <summary>Action chosen for a running VM: migrated, shut down or left running (a single choice per VM); preview read again.</summary>
    private async Task SetGuestActionAsync(MaintenanceGuestDto guest, string action)
    {
        if (action == GuestAction(guest))
            return;
        _ShutdownVmIds.Remove(guest.VmId);
        _RunningStayVmIds.Remove(guest.VmId);
        if (action == ActionShutdown)
            _ShutdownVmIds.Add(guest.VmId);
        else if (action == ActionStay)
            _RunningStayVmIds.Add(guest.VmId);
        await LoadAsync();
    }

    /// <summary>An evacuated VM left where it is ("Bring back" does not bring it back) or brought back again; preview read again.</summary>
    private async Task SetReturnStayAsync(int vmId, bool stay)
    {
        _ReturnStayVmIds.Remove(vmId);
        if (stay)
        {
            _ReturnStayVmIds.Add(vmId);
            _ReturnAnywayVmIds.Remove(vmId);
        }
        await LoadAsync();
    }

    private static string GuestName(MaintenancePreviewDto preview, int vmId) => MaintenanceWizardStepRules.GuestName(preview.Guests, vmId);

    private static string GuestNames(MaintenancePreviewDto preview, IReadOnlyList<int> vmIds) => MaintenanceWizardStepRules.GuestNames(preview.Guests, vmIds);

    private async Task LoadAsync()
    {
        if (Datacenter is null || !HasNode || IsCluster)
            return;
        // Choices changed: the result of "Confirm" no longer applies to them.
        ClearSimulation();
        _HeldForChoices = false;
        // Validation shared with the API (which redoes it): nothing is requested as long as the request is invalid.
        var request = Request();
        _Invalid = MaintenanceValidator.Request(request, _Preview?.MaxParallelism ?? int.MaxValue);
        if (_Invalid is not null)
        {
            // Previous preview removed: it no longer matches the ticked operations (nor does its "Run" button).
            _Pending.Cancel();
            _Preview = null;
            _PlanChanges = [];
            _Loading = false;
            return;
        }

        // Node from the address unknown to the datacenter: "Node not found", not a technical error.
        if (Nodes is { Count: > 0 } known && known.All(n => n.Node != Node))
        {
            (_Preview, _Loading) = (null, false);
            _Error = ErrorDetail.FromMessage(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NodeNotFound, Node, Datacenter.Name), "");
            return;
        }

        var token = _Pending.Renew();
        _Loading = true;
        _Error = null;
        StateHasChanged();
        var response = await _Api.PreviewMaintenanceAsync(Datacenter.Id, Node!, request, token);
        if (token.IsCancellationRequested)
            return;
        _Loading = false;
        _Error = response.Success ? null : response.Error;
        if (response.Data is { } preview)
        {
            _PlanChanges = MaintenanceWizardStepRules.PlanChanges(_Preview, preview);
            _Preview = preview;
            // Temporary refusal (backup running, other maintenance): read again on its own, "Run" is enabled as soon as it ends.
            if (preview.RecheckSeconds is { } seconds)
                _ = RecheckAsync(TimeSpan.FromSeconds(seconds), token);
            if (_Parallelism == 0)
                _Parallelism = preview.Parallelism;
            if (_LocalParallelism == 0)
                _LocalParallelism = preview.LocalDiskParallelism;
            // No VM under HA (and node not in HA maintenance): HA maintenance unticked by default, once.
            if (_HaDefaultPending)
            {
                _HaDefaultPending = false;
                if (!preview.HaManaged && !preview.NodeHaMaintenance && _Operations.HasFlag(MaintenanceOperations.HaMaintenance))
                {
                    _Operations &= ~(MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit);
                    await LoadAsync();
                }
            }
        }
    }

    /// <summary>Re-reading after a temporary refusal; cancelled by any new preview (the preview token) or closing.</summary>
    private async Task RecheckAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || _Starting)
            return;
        // Outside a screen event, nothing redraws after loading: LoadAsync only does it before its await.
        // Closed or new preview in the meantime: nothing (the token is cancelled).
        await InvokeAsync(async () =>
        {
            if (token.IsCancellationRequested || _Starting)
                return;
            await LoadAsync();
            StateHasChanged();
        });
    }

    /// <summary>First preview not received yet: HA maintenance can still be unticked by default.</summary>
    private bool _HaDefaultPending;

    private async Task SetOperationsAsync(MaintenanceOperations operations)
    {
        _Operations = operations;
        _InPlace = operations == MaintenancePlanner.UpdateOnly;
        _Reboot = MaintenancePlanner.RebootModeFor(operations, _Reboot);
        // A preset ticks HA maintenance again: the default unticking (no VM under HA) is redone at the next preview.
        _HaDefaultPending = Schedule?.Maintenance is null;
        await LoadAsync();
    }

    /// <summary>Ticks or unticks an operation; Restart and Shut down exclude each other (ticking one unticks the other, neither is allowed).</summary>
    private async Task ToggleAsync(MaintenanceOperations operation, bool on)
    {
        _InPlace = false;
        if (on)
        {
            _Operations |= operation;
            if (operation == MaintenanceOperations.Reboot)
                _Operations &= ~MaintenanceOperations.Shutdown;
            else if (operation == MaintenanceOperations.Shutdown)
                _Operations &= ~MaintenanceOperations.Reboot;
        }
        else
            _Operations &= ~operation;

        await LoadAsync();
    }

    private static IReadOnlyList<SelectOption<MaintenanceRebootMode>> _RebootOptions =>
    [
        new(MaintenanceRebootMode.IfRequired, T("si nouveau noyau")),
        new(MaintenanceRebootMode.Always, T("toujours"))
    ];

    private static IReadOnlyList<SelectOption<MaintenanceNonMigratable>> _NonMigratableOptions =>
    [
        new(MaintenanceNonMigratable.Cancel, T("refuser la maintenance")) { Hint = T("tant qu'elles tournent") },
        new(MaintenanceNonMigratable.Shutdown, T("les éteindre")) { Hint = T("pendant la maintenance, rallumées à la récupération") }
    ];

    private static IReadOnlyList<SelectOption<bool>> _SnapshotOptions =>
    [
        new(false, T("les garder")) { Hint = T("leurs VM restent") },
        new(true, T("les supprimer")) { Hint = T("juste avant les migrations") }
    ];

    // "Automatic" = the first available mode; an unavailable mode stays visible, greyed out, with its reason in small print.
    private static IReadOnlyList<SelectOption<MaintenanceUpdateMode?>> UpdateModeOptions(MaintenancePreviewDto modes) => ModeOptions(modes.UpdateMode, modes.UpdateModes);

    private async Task SetRebootAsync(MaintenanceRebootMode reboot)
    {
        _Reboot = reboot;
        await LoadAsync();
    }

    private async Task SetUpdateModeAsync(MaintenanceUpdateMode? mode)
    {
        _UpdateMode = mode;
        await LoadAsync();
    }

    private async Task SetNonMigratableAsync(MaintenanceNonMigratable choice)
    {
        _NonMigratable = choice;
        await LoadAsync();
    }

    private async Task SetDeleteSnapshotsAsync(bool delete)
    {
        _DeleteSnapshots = delete;
        await LoadAsync();
    }

    private async Task SetLocalParallelismAsync(int count)
    {
        _LocalParallelism = Math.Clamp(count, 1, _Preview?.LocalDiskMaxParallelism ?? 1);
        await LoadAsync();
    }

    private async Task SetParallelismAsync(string? value)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parallelism))
            _Parallelism = Math.Clamp(parallelism, 1, _Preview?.MaxParallelism ?? 10);
        await LoadAsync();
    }

    /// <summary>"Run": the launch window (Now or Later), a single window.</summary>
    private async Task StartAsync()
    {
        // Preview failed: the old plan no longer matches the boxes, nothing starts.
        if (_Preview is null || _Error is not null || Datacenter is null || !HasNode || _Launch is null)
            return;
        await _Launch.ShowAsync(WhenClear(_Preview));
    }

    /// <summary>
    ///     "Confirm" for a single node (as for the whole cluster): the checks of "Run" redone by the API, read-only,
    ///     without arming; the result under the buttons.
    /// </summary>
    private async Task SimulateAsync()
    {
        if (_Preview is null || _Invalid is not null || Datacenter is null || !HasNode || IsCluster)
            return;
        var epoch = _SimulationEpoch;
        _Simulating = true;
        _HeldForChoices = false;
        StateHasChanged();
        var response = await _Api.SimulateMaintenanceAsync(Datacenter.Id, Node!, Request());
        _Simulating = false;
        // Choices changed during the test: its response is about other choices, it is not shown.
        if (epoch != _SimulationEpoch)
            return;
        _Simulation = response.Data;
        if (!response.Success)
            _Toasts.ShowError(response.Error, T("Simulation impossible"));
    }

    /// <summary>
    ///     "Test, then launch": the same test; if it passes and nothing is "To decide", the launch window opens
    ///     (same path, same arming, a single window); otherwise it stops and the result stays on screen.
    /// </summary>
    private async Task SimulateThenStartAsync()
    {
        await SimulateAsync();
        if (_Simulation is not { Passes: true } || _Preview is null)
            return;
        if (PendingDecisions(_Preview) > 0)
        {
            // The reason for stopping stays in the result card: the toast disappears.
            _HeldForChoices = true;
            _Toasts.ShowWarning(HeldForChoicesText);
            return;
        }

        await StartAsync();
    }

    /// <summary>"Test, then launch" stopped by "To decide" choices: the reason stays shown under the test result.</summary>
    private bool _HeldForChoices;

    private static string HeldForChoicesText => T("Le test passe, mais des choix restent à faire (« À décider ») : rien n'est lancé.");

    /// <summary>Choices still "To decide": blocked VMs whose fate is not chosen, and the shutdown suggestion.</summary>
    private int PendingDecisions(MaintenancePreviewDto preview)
    {
        if (!preview.Operations.HasFlag(MaintenanceOperations.Evacuate))
            return 0;
        var shutsAll = _NonMigratable == MaintenanceNonMigratable.Shutdown;
        var blockedVms = preview.Guests.Where(MaintenanceBlockerRules.Asks).ToList();
        return blockedVms.Count(g => MaintenanceFateRules.Pending(MaintenanceBlockerRules.Outcome(g, shutsAll, NodeGoesDown)))
               + (preview.ShutdownSuggestion.Count > 0 ? 1 : 0);
    }

    /// <summary>Tooltip of an option pill: what it decides, then the other choices ("A (detail) · B (detail)").</summary>
    private static string OptionsTip<T>(string what, IEnumerable<SelectOption<T>> options) =>
        $"{what} : " + string.Join(" · ", options.Where(o => !o.Disabled).Select(o => string.IsNullOrEmpty(o.Hint) ? o.Label : $"{o.Label} ({o.Hint})"));

    /// <summary>Temporary refusal only (backup running, other maintenance): "Run when clear", never without the click and the arming.</summary>
    private bool WhenClear(MaintenancePreviewDto preview) =>
        MaintenanceFrictionRules.LaunchWhenClear(preview.Blocked, preview.RecheckSeconds, preview.ActiveJobId) && !IsCluster && ArrivalReason(preview) is null;

    /// <summary>Scheduled: it can be found in the action scheduler.</summary>
    private void OnScheduledAsync(ScheduledMaintenanceDto scheduled) => _Navigation.NavigateTo(AppLinks.ActionPlanner);

    private async Task OnLaunchedAsync(JobDto job)
    {
        await OnStarted.InvokeAsync(job);
        // The operation is followed on its page (subtasks, manual actions, logs); "Back to the origin" leads back here.
        _Navigation.NavigateTo(JobRules.PagePath(job.Id));
    }

    /// <summary>HA shutdown policy of the datacenter set to "migrate", after confirmation (target datacenter, arming), then preview read again.</summary>
    private async Task SetHaMigrateAsync()
    {
        if (Datacenter is null)
            return;
        var confirmed = await _Dialogs.ConfirmAsync(new ConfirmDialogRequest(
            T("Politique d'arrêt HA : migrate"),
            T("Un nœud redémarré ou arrêté passera seul en maintenance HA : la HA déplacera ses VM avant et les ramènera après. Le réglage vaut pour tout le datacenter (Datacenter › Options › HA Settings dans Proxmox)."),
            T("Passer en migrate"),
            Target: new OperationTarget(new DatacenterRef(Datacenter.Id, Datacenter.Name, Datacenter.Protection), T("Politique HA du datacenter"), Passkey: PasskeyPlan.ForAudits([AuditActions.HaPolicy], count: 1))));
        if (!confirmed)
            return;
        _Starting = true;
        var response = await _Api.SetHaMigratePolicyAsync(Datacenter.Id);
        _Starting = false;
        if (response.Success)
            _Toasts.ShowSuccess(T("{0} : un nœud redémarré ou arrêté passe seul en maintenance HA.", Datacenter.Name), T("Politique HA : migrate"));
        else
            _Toasts.ShowError(response.Error, T("Politique HA non changée"));
        await LoadAsync();
    }

    /// <summary>Removes a leftover lock (qm or pct unlock through the SSH key), after confirmation (target datacenter, arming),
    /// then preview read again.</summary>
    private async Task UnlockAsync(MaintenanceLockDto stale)
    {
        if (Datacenter is null)
            return;
        var label = T("Retirer le verrou");
        _Starting = true;
        var result = await _Runner.RunAsync(new ConfirmDialogRequest(T("{0} — {1}", label, stale.Name),
                T("Le verrou resté sur {0} est retiré ; refusé si une tâche le tient encore.", stale.Name), label,
                Target: new OperationTarget(new DatacenterRef(Datacenter.Id, Datacenter.Name, Datacenter.Protection), $"VM {stale.VmId} « {stale.Name} »", Passkey: PasskeyPlan.ForAudits([AuditActions.GuestUnlock], count: 1)),
                Icon: CommandIcons.Arm),
            () => _Api.UnlockGuestAsync(Datacenter.Id, stale.VmId), $"{label} — {stale.Name}");
        _Starting = false;
        if (result is not null)
            await LoadAsync();
    }

    // ============================================================================ tout le cluster

    private ClusterUpdatePreviewDto? _Cluster;
    private ErrorDetail? _ClusterError;
    private MaintenanceUpdateMode? _ClusterMode;
    private bool _ClusterLoading;

    /// <summary>Action on each server: update, restart ("reboot" preset), move only ("move").</summary>
    private ClusterMaintenanceAction _ClusterAction;

    private static IReadOnlyList<(ClusterMaintenanceAction Action, string Icon, string Label, string? Sub)> _ClusterActions =>
    [
        (ClusterMaintenanceAction.Update, "bi-arrow-repeat", T("Mettre à jour"), null),
        (ClusterMaintenanceAction.Reboot, "bi-bootstrap-reboot", T("Redémarrer"), null),
        (ClusterMaintenanceAction.MoveOnly, "bi-arrow-left-right", T("Simulation de maintenance"), T("déplace pour le test seulement"))
    ];

    private string ClusterActionSub(ClusterUpdateNodeDto node) => MaintenanceWizardLabelRules.ClusterActionSub(_ClusterAction, node);

    private async Task SetClusterActionAsync(ClusterMaintenanceAction action)
    {
        if (_ClusterAction == action)
            return;
        _ClusterAction = action;
        await LoadClusterAsync();
    }

    // ---------------------------------------------------------------------------- simuler

    private ClusterSimulationDto? _Simulation;
    private bool _Simulating;
    private int _SimulationEpoch;

    /// <summary>Choices changed: the displayed result no longer applies, nor does that of a test still in flight.</summary>
    private void ClearSimulation()
    {
        _Simulation = null;
        _SimulationEpoch++;
    }

    /// <summary>"Confirm": the launch checks for each server, read-only; the result under the buttons.</summary>
    private async Task SimulateClusterAsync()
    {
        if (Datacenter is null || _Cluster is null)
            return;
        var epoch = _SimulationEpoch;
        _Simulating = true;
        StateHasChanged();
        var response = await _Api.SimulateClusterUpdateAsync(Datacenter.Id, ClusterRequest());
        _Simulating = false;
        if (epoch != _SimulationEpoch)
            return;
        _ClusterError = response.Success ? null : response.Error;
        _Simulation = response.Data;
    }

    /// <summary>"Test, then launch" for the whole cluster: the same test, then the launch window only if it passes.</summary>
    private async Task SimulateThenStartClusterAsync()
    {
        await SimulateClusterAsync();
        if (_Simulation is { Passes: true } && _Cluster is { } cluster && ClusterBlocked(cluster) is null)
            await StartClusterAsync();
    }

    private async Task LoadClusterAsync()
    {
        if (Datacenter is null)
            return;
        var token = _ClusterPending.Renew();
        _PlanPending.Cancel();
        _ClusterLoading = true;
        _ClusterError = null;
        ClearSimulation();
        var response = await _Api.PreviewClusterUpdateAsync(Datacenter.Id, _ClusterMode, _ClusterAction, token);
        if (token.IsCancellationRequested)
            return;
        // Plan requested during the preview: made on the previous preview, discarded (redone below if choices require it).
        _PlanPending.Cancel();
        _PlanLoading = false;
        _ClusterLoading = false;
        _ClusterError = response.Success ? null : response.Error;
        _PreviewError = response.Success ? null : response.Error?.Message ?? T("Lecture impossible");
        if (response.Data is { } preview)
        {
            _Cluster = preview;
            _MigrationPlan = preview.Plan;
            _PlanError = null;
            // Order or choices changed: the preview's plan (suggested order, default choices) is redone with them.
            if (_ClusterOrder is not null || _ClusterShutdown.Count > 0 || _ClusterKeepMoved || MaintenanceSnapshotRules.AnyAsked(_DeleteSnapshots, _DeleteSnapshotVmIds) || ByZoneChosen
                || _ClusterNonMigratable != MaintenanceNonMigratable.Cancel || _ClusterLocalDisks.Count > 0 || _ClusterLocalDiskStorages.Count > 0 || _ClusterStoppedStay.Count > 0)
                await RecalculatePlanAsync();
        }

        _UpgradeMinutes = await _Settings.GetIntegerAsync(Entities.Settings.MaintenanceSettings.UpgradeMinutes);
    }

    /// <summary>apt wait duration through the SSH key (setting "maintenance.mise-a-jour.delai"), stated under the mode choice.</summary>
    private long _UpgradeMinutes = 60;

    private async Task SetClusterModeAsync(MaintenanceUpdateMode? mode)
    {
        _ClusterMode = mode;
        await LoadClusterAsync();
    }

    private static IReadOnlyList<SelectOption<MaintenanceUpdateMode?>> ClusterModeOptions(ClusterUpdatePreviewDto cluster) => ModeOptions(cluster.UpdateMode, cluster.UpdateModes);

    private MaintenanceLaunchDialog? _ClusterLaunch;
    private string _ClusterTitle = "";
    private string _ClusterPlan = "";

    /// <summary>Cluster update or restart: the launch window (same model as for a node), started right away.</summary>
    private async Task StartClusterAsync()
    {
        if (_Cluster is not { } preview || Datacenter is null || _ClusterLaunch is null || _PreviewError is not null)
            return;
        var action = _ClusterAction;
        var todo = preview.Nodes.Count(n => ClusterMaintenanceActions.ToDo(action, n));
        _ClusterTitle = ClusterMaintenanceActions.Title(action, Datacenter.Name);
        // "Zone by zone": the launch window says so as soon as a group restarts together.
        var servers = todo > 1 && PlanZones.Any(z => z.Together) ? T("{0} serveurs, zone par zone", todo)
            : todo > 1 ? T("{0} serveurs, l'un après l'autre", todo) : Words.N(todo, T("serveur"), T("serveurs"));
        _ClusterPlan = string.Format(CultureInfo.CurrentCulture, action switch
        {
            ClusterMaintenanceAction.Reboot => Messages.Ui_ClusterReboot_StartMessage,
            ClusterMaintenanceAction.MoveOnly => Messages.Ui_ClusterMove_StartMessage,
            _ => Messages.Ui_ClusterUpdate_StartMessage
        }, servers);
        StateHasChanged();
        await _ClusterLaunch.ShowAsync();
    }

    /// <summary>
    ///     Launch: what the displayed plan says goes with the request ("Zone by zone": its groups; VMs on local disk; snapshots to delete); if it
    ///     differs at launch, nothing is started, the window says why and the displayed plan is redone.
    /// </summary>
    private async Task<ApiResponse<JobDto>> ClusterCall()
    {
        var byZone = ByZoneChosen;
        var response = await _Api.StartClusterUpdateAsync(Datacenter!.Id, ClusterRequest() with
        {
            ZonesSeen = byZone ? PlanZones : null, LocalDisksSeen = _MigrationPlan?.LocalDiskGuests,
            SnapshotsSeen = MaintenanceSnapshotRules.AnyAsked(_DeleteSnapshots, _DeleteSnapshotVmIds) && _MigrationPlan is { } plan ? MaintenanceSnapshotRules.Seen(plan.Steps.SelectMany(s => s.Guests).Select(g => (g.VmId, g.Snapshots))) : null
        });
        if (!response.Success)
            await RecalculatePlanAsync();
        return response;
    }

    private ClusterUpdateRequest ClusterRequest() => new()
    {
        UpdateMode = _ClusterMode, DeleteSnapshots = _DeleteSnapshots, DeleteSnapshotVmIds = [.. _DeleteSnapshotVmIds], Action = _ClusterAction, Order = _ClusterOrder,
        NonMigratable = _ClusterNonMigratable, ShutdownVmIds = [.. _ClusterShutdown], KeepMoved = _ClusterKeepMoved, LocalDisks = new Dictionary<int, MaintenanceLocalDisks>(_ClusterLocalDisks),
        LocalDiskStorages = new Dictionary<int, string>(_ClusterLocalDiskStorages), StoppedStayVmIds = [.. _ClusterStoppedStay],
        ArrivalStorages = new Dictionary<string, string>(_ClusterArrivals, StringComparer.Ordinal), ByZone = ByZoneChosen
    };

    /// <summary>"Zone by zone": turned on by the person (or through the link from Tools › Ceph).</summary>
    private bool _ClusterByZone;

    /// <summary>The option is offered: at least one CRUSH zone has several servers to process (never for "Move only").</summary>
    private bool ByZoneOffered => _ClusterAction != ClusterMaintenanceAction.MoveOnly && _Cluster is { } cluster && cluster.Zones.Any(z => z.Nodes.Count > 1);

    private bool ByZoneChosen => _ClusterByZone && ByZoneOffered;

    /// <summary>Groups followed by the displayed plan ("together", or the reason for the fallback); empty while the option is off.</summary>
    private IReadOnlyList<ClusterZoneDto> PlanZones => ByZoneChosen ? _MigrationPlan?.Zones ?? [] : [];

    /// <summary>Ceph zone of a server (CRUSH location), stated on its tile while the option is offered; null without a zone or alone in its own unnamed one.</summary>
    private string? ZoneOf(string node) =>
        ByZoneOffered && _Cluster!.Zones.FirstOrDefault(z => z.Nodes.Contains(node, StringComparer.Ordinal)) is { } zone && (zone.Nodes.Count > 1 || zone.Name != node)
            ? zone.Name
            : null;

    private async Task ToggleByZoneAsync()
    {
        _ClusterByZone = !_ClusterByZone;
        await RecalculatePlanAsync();
    }

    /// <summary>Arrival storage of the local disks per target node: empty at first, chosen by the person.</summary>
    private readonly Dictionary<string, string> _ClusterArrivals = new(StringComparer.Ordinal);

    private void SetClusterArrival(string node, string? storage)
    {
        if (string.IsNullOrEmpty(storage))
            _ClusterArrivals.Remove(node);
        else
            _ClusterArrivals[node] = storage;
    }

    /// <summary>Launch greyed out as long as a target node of the plan is waiting for its arrival storage (or has none with the room).</summary>
    private string? ClusterArrivalReason() => _MigrationPlan?.ArrivalChoices is not { Count: > 0 } choices ? null
        : choices.FirstOrDefault(c => c.Storages.Count == 0) is { } full ? T("Aucun stockage avec la place sur {0} : éteignez ou laissez ces VM", full.Node)
        : choices.Any(c => !c.Storages.Any(s => s.Storage == _ClusterArrivals.GetValueOrDefault(c.Node))) ? T("Choisissez le stockage d'arrivée des disques locaux")
        : null;

    // ---------------------------------------------------------------------------- plan de migration

    /// <summary>Simulated migration plan: that of the preview, then recalculated on each change of order or choice.</summary>
    private ClusterPlanDto? _MigrationPlan;

    private bool _PlanLoading;

    /// <summary>Chosen order (drag, arrows); null: the order suggested by the preview.</summary>
    private List<string>? _ClusterOrder;

    private string? _DraggedNode;
    private MaintenanceNonMigratable _ClusterNonMigratable = MaintenanceNonMigratable.Cancel;
    private readonly List<int> _ClusterShutdown = [];
    private bool _ClusterKeepMoved;

    /// <summary>VMs on a local disk: choices made by the person; the others take the threshold default (API).</summary>
    private readonly Dictionary<int, MaintenanceLocalDisks> _ClusterLocalDisks = [];

    /// <summary>Shared storage chosen for the disk of a stopped VM ("move the disk" choice).</summary>
    private readonly Dictionary<int, string> _ClusterLocalDiskStorages = [];

    private static IReadOnlyList<SelectOption<MaintenanceNonMigratable>> _ClusterNonMigratableOptions =>
    [
        new(MaintenanceNonMigratable.Cancel, T("refuser la maintenance")) { Hint = T("tant qu'elles tournent") },
        new(MaintenanceNonMigratable.Shutdown, T("les éteindre")) { Hint = T("pendant l'étape de leur serveur, redémarrées à son retour") }
    ];

    /// <summary>Servers in the chosen order (a server missing from the order, appeared since, goes to the end).</summary>
    /// <remarks>"Zone by zone": the order followed is that of the plan's groups (the servers of a zone follow one another), the other servers after.</remarks>
    private List<ClusterUpdateNodeDto> ClusterOrdered(ClusterUpdatePreviewDto cluster)
    {
        var ordered = MaintenanceWizardStepRules.Ordered(cluster.Nodes, _ClusterOrder);
        var zoned = PlanZones.SelectMany(z => z.Nodes).ToList();
        return zoned.Count == 0 ? ordered : [.. ordered.OrderBy(n => zoned.IndexOf(n.Node) is >= 0 and var rank ? rank : int.MaxValue)];
    }

    /// <summary>Reason that greys out "Run": that of the preview, or an impossible migration plan.</summary>
    private string? ClusterBlocked(ClusterUpdatePreviewDto cluster) => _PreviewError ??
        MaintenanceWizardStepRules.ClusterBlocked(cluster.Blocked, _PlanError?.Message, _MigrationPlan, ClusterArrivalReason());

    /// <summary>Last preview of the cluster failed: the servers shown are those of the previous action, "Run" stays greyed out until a good reading.</summary>
    private string? _PreviewError;

    /// <summary>Last plan computation failed: the old plan is removed and "Run" greyed out until the next successful computation.</summary>
    private ErrorDetail? _PlanError;

    private async Task RecalculatePlanAsync()
    {
        if (Datacenter is null || _Cluster is null)
            return;
        var token = _PlanPending.Renew();
        _PlanLoading = true;
        ClearSimulation();
        StateHasChanged();
        var response = await _Api.PlanClusterUpdateAsync(Datacenter.Id, ClusterRequest(), token);
        if (token.IsCancellationRequested)
            return;
        _PlanLoading = false;
        _ClusterError = response.Success ? null : response.Error;
        _PlanError = response.Success ? null : response.Error;
        _MigrationPlan = response.Data;
    }

    private async Task SetOrderAsync(List<string> order)
    {
        _ClusterOrder = MaintenanceWizardStepRules.KeptOrder(_Cluster?.Nodes, order);
        await RecalculatePlanAsync();
    }

    private async Task DropNodeAsync(string target)
    {
        if (_Cluster is null || _DraggedNode is not { } dragged || dragged == target)
            return;
        _DraggedNode = null;
        await SetOrderAsync(MaintenanceWizardStepRules.Dropped([.. ClusterOrdered(_Cluster).Select(n => n.Node)], dragged, target));
    }

    private async Task MoveNodeAsync(string node, int delta)
    {
        if (_Cluster is not null && MaintenanceWizardStepRules.Moved([.. ClusterOrdered(_Cluster).Select(n => n.Node)], node, delta) is { } order)
            await SetOrderAsync(order);
    }

    private async Task ResetOrderAsync()
    {
        _ClusterOrder = null;
        await RecalculatePlanAsync();
    }

    /// <summary>Running VMs of the plan that their snapshots keep on their server, each once, with that server: one question per line.</summary>
    private IReadOnlyList<(string Node, MaintenanceGuestDto Guest)> SnapshotRows => _MigrationPlan is null
        ? []
        : [.. _MigrationPlan.Steps.SelectMany(s => s.Guests.Where(g => g is { Status: GuestStatuses.Running, Snapshots.Count: > 0 }).Select(g => (s.Node, g))).DistinctBy(r => r.g.VmId)];

    /// <summary>VMs on a local disk without a snapshot that holds them: those have their own question, asked once.</summary>
    private IReadOnlyList<ClusterLocalDiskGuestDto> LocalDiskRows(ClusterPlanDto plan)
    {
        var held = SnapshotRows.Select(r => r.Guest.VmId).ToHashSet();
        return [.. plan.LocalDiskGuests.Where(g => !held.Contains(g.VmId))];
    }

    private Task SetSnapshotsAsync(int vmId, bool delete)
    {
        ChooseSnapshots(vmId, delete);
        return RecalculatePlanAsync();
    }

    private Task SetAllSnapshotsAsync(IReadOnlyList<(string Node, MaintenanceGuestDto Guest)> held, bool delete)
    {
        foreach (var (_, guest) in held)
            ChooseSnapshots(guest.VmId, delete);
        return RecalculatePlanAsync();
    }

    /// <summary>Servers only emptied then filled again: a VM left on its server stays on.</summary>
    private bool StaysOn => _ClusterAction == ClusterMaintenanceAction.MoveOnly;

    private bool KeepsSnapshots(MaintenanceGuestDto guest) =>
        !guest.DeleteSnapshots && (guest.ShutdownChosen || (_ClusterLocalDisks.TryGetValue(guest.VmId, out var choice) && choice == MaintenanceLocalDisks.Shutdown));

    /// <summary>Deleted, the VM leaves with its disks; kept, it stays with them on its server, shut down only if that server goes down.</summary>
    private void ChooseSnapshots(int vmId, bool delete)
    {
        _DeleteSnapshotVmIds.Remove(vmId);
        _ClusterShutdown.Remove(vmId);
        if (delete)
            _DeleteSnapshotVmIds.Add(vmId);
        _ClusterLocalDisks[vmId] = delete ? MaintenanceLocalDisks.Migrate : MaintenanceLocalDisks.Shutdown;
    }

    private async Task SetClusterNonMigratableAsync(MaintenanceNonMigratable choice)
    {
        _ClusterNonMigratable = choice;
        await RecalculatePlanAsync();
    }

    private async Task SetLocalDiskAsync(int vmId, MaintenanceLocalDisks choice)
    {
        _ClusterLocalDisks[vmId] = choice;
        _ClusterLocalDiskStorages.Remove(vmId);
        await RecalculatePlanAsync();
    }

    /// <summary>
    ///     Stopped VM without compatible storage, set to "Migrate": the list of shared storages (Ceph first, free space next to it, greyed out without
    ///     definite room). "Leave on the node" is the second button of the line.
    /// </summary>
    private static IReadOnlyList<SelectOption<string>> DiskTargetOptions(ClusterLocalDiskGuestDto guest) =>
    [
        .. guest.DiskTargets.Select(t => new SelectOption<string>(t.Storage, t.Storage)
        {
            Hint = t.Safe ? T("{0} libres, disque {1}", DisplayFormat.Bytes(t.Free), DisplayFormat.Bytes(guest.Total)) : t.Reason, Disabled = !t.Safe, Title = t.Reason
        })
    ];

    private async Task SetDiskTargetAsync(int vmId, string storage)
    {
        _ClusterLocalDisks[vmId] = storage.Length == 0 ? MaintenanceLocalDisks.Shutdown : MaintenanceLocalDisks.MoveDisk;
        if (storage.Length == 0)
            _ClusterLocalDiskStorages.Remove(vmId);
        else
            _ClusterLocalDiskStorages[vmId] = storage;
        await RecalculatePlanAsync();
    }

    private async Task SetAllLocalDisksAsync(IReadOnlyList<ClusterLocalDiskGuestDto> guests, MaintenanceLocalDisks choice)
    {
        foreach (var guest in guests)
        {
            _ClusterLocalDisks[guest.VmId] = choice;
            _ClusterLocalDiskStorages.Remove(guest.VmId);
        }

        await RecalculatePlanAsync();
    }

    /// <summary>Stopped VMs and containers ("The whole cluster") left on their server; the others are migrated.</summary>
    private readonly List<int> _ClusterStoppedStay = [];

    private async Task SetStoppedGuestAsync(int vmId, bool stay)
    {
        _ClusterStoppedStay.Remove(vmId);
        if (stay)
            _ClusterStoppedStay.Add(vmId);
        await RecalculatePlanAsync();
    }

    /// <summary>Global choice: sets all lines in one click (each remains editable).</summary>
    private async Task SetAllStoppedAsync(ClusterPlanDto plan, StoppedGuestsChoice choice)
    {
        _ClusterStoppedStay.Clear();
        _ClusterStoppedStay.AddRange(MaintenanceStoppedRules.Apply(choice, plan.StoppedGuests.Select(g => g.VmId)));
        await RecalculatePlanAsync();
    }

    /// <summary>A stopped VM of the node (maintenance of a node) left or migrated again; preview read again.</summary>
    private async Task SetStoppedStayAsync(int vmId, bool stay)
    {
        _StoppedStayVmIds.Remove(vmId);
        if (stay)
            _StoppedStayVmIds.Add(vmId);
        await LoadAsync();
    }

    private async Task SetAllStoppedStayAsync(MaintenancePreviewDto preview, StoppedGuestsChoice choice)
    {
        _StoppedStayVmIds.Clear();
        _StoppedStayVmIds.AddRange(MaintenanceStoppedRules.Apply(choice, preview.Guests.Where(g => g.Status != "running").Select(g => g.VmId)));
        await LoadAsync();
    }

    private async Task SetKeepMovedAsync(bool keep)
    {
        _ClusterKeepMoved = keep;
        await RecalculatePlanAsync();
    }

    private async Task ShutdownDuringStepAsync(IReadOnlyList<int> vmIds)
    {
        foreach (var id in vmIds.Where(id => !_ClusterShutdown.Contains(id)))
            _ClusterShutdown.Add(id);
        await RecalculatePlanAsync();
    }

    private async Task ToggleClusterShutdownAsync(int vmId)
    {
        if (!_ClusterShutdown.Remove(vmId))
            _ClusterShutdown.Add(vmId);
        await RecalculatePlanAsync();
    }

    /// <summary>Columns of the timeline: "Back up the host" removed when the setting turns it off.</summary>
    private IReadOnlyList<IReadOnlyList<MaintenanceOperations>> FriseColumns =>
        MaintenanceWizardStepRules.FriseColumns(MaintenancePlanner.FocusColumns(Steps), _Preview);

    /// <summary>Major steps of the timeline, based on the columns shown.</summary>
    private IReadOnlyList<MaintenanceFriseGroup> FriseGroups => MaintenancePlanner.FriseGroups(FriseColumns);

    private string StepTitle(MaintenanceOperations operation, bool on, bool locked) => MaintenanceWizardStepRules.StepTitle(operation, on, locked, _Preview);

    /// <summary>One-sentence tooltip on the step's jargon (noout, cap), empty for the others.</summary>
    private static string? StepSubHint(MaintenanceOperations operation) => MaintenanceWizardStepRules.StepSubHint(operation);

    private string StepSub(MaintenanceOperations operation) => MaintenanceWizardStepRules.StepSub(operation, _Preview, Effective, _Reboot);

    /// <summary>Existing datacenter form, opened on adding a backup URL (that of another known node, if possible).</summary>
    private static string EntryDoorFixUrl(MaintenancePreviewDto preview, EntryDoorWarningDto door) =>
        $"/infrastructure?edit={Uri.EscapeDataString(preview.Datacenter.Id)}" + (door.SuggestedUrl is null ? "" : $"&fallback={Uri.EscapeDataString(door.SuggestedUrl)}");

    private string ShortLabel(MaintenanceCheckDto check, MaintenancePreviewDto preview) => MaintenanceWizardStepRules.ShortLabel(check, preview, _ShutdownVmIds);

    public void Dispose()
    {
        _Pending.Dispose();
        _ClusterPending.Dispose();
        _PlanPending.Dispose();
    }
}
