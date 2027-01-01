using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Wilco.Pages.Ceph;
using Wilco.Pages.Datacenters;
using Wilco.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Tools;

/// <summary>Tools page: state, loading and launch (the markup and step fragments stay in ToolsPage.razor, the calculations in ToolsPageRules).</summary>
public sealed partial class ToolsPage
{
    private ToolInfo? _Tool;
    private DatacenterDto? _Datacenter;
    private ToolPreviewDto? _Preview;
    private IReadOnlyList<string> _SourceChoices = [];
    private IReadOnlyDictionary<string, string> _SourceHints = new Dictionary<string, string>();
    private ErrorDetail? _Error;
    private bool _Loading;
    private bool _Applying;
    private string _Target = "";
    private int _Parallelism = 1;

    /// <summary>Datacenters read in full (the tools apply to a whole datacenter), null until they are read.</summary>
    private IReadOnlyList<DatacenterDto>? _Datacenters;

    /// <summary>Maintenance wizard: also the datacenters where the person is a member node; the API limits to their nodes.</summary>
    private IReadOnlyList<DatacenterDto>? _WizardDatacenters;

    /// <summary>Datacenters the person sees, fully or partly ("VM object" tools of a limited account).</summary>
    private IReadOnlyList<DatacenterDto>? _AllDatacenters;

    private IReadOnlyList<DatacenterDto>? ToolDatacenters => _Tool is { Wizard: true } ? _WizardDatacenters
        : _Tool is { } tool && ToolPerimeterRules.GuestFunction(tool.Id) is not null
            ? _AllDatacenters?.Where(d => _Access.ReadsWholeDatacenter(d.Id) || LimitedOpens(tool, d.Id)).ToList()
            : _Datacenters;

    /// <summary>The person sees datacenters, but none in full.</summary>
    private bool _PartialOnly;

    /// <summary>Failed reading of the datacenters: step 1 states the error.</summary>
    private ErrorDetail? _DatacentersError;

    /// <summary>Boxes checked or unchecked by the person (identifier → value); an absent box keeps its default value.</summary>
    private readonly Dictionary<string, bool> _Chosen = new(StringComparer.Ordinal);

    /// <summary>Open step of the wizard; the one to open after a navigation (choice of datacenter or node), null: the arrival step.</summary>
    private ToolStepKind _Open = ToolStepKind.Datacenter;

    private ToolStepKind? _OpenAfterNavigation;

    // "Parallel moves" settings (offered by default, maximum); the API caps at the maximum anyway.
    private int _DefaultMoves = 2;
    private int _MaxParallelism = 10;

    /// <summary>Tools that move VMs: their offered parallelism is that of the settings.</summary>
    /// <summary>
    ///     "You are missing the function …" sentence as soon as the tool opens (and not after the node is chosen), like the setting
    ///     tools: without the function, "Run" does not exist and the wizard would say nothing. Null: allowed. The API checks again; in "view as", on the rights of the viewed person.
    /// </summary>
    private string? MissingRightText(ToolInfo tool) => tool.Hub ? null : tool.IsNodeJoin ? JoinMissingRight()
        : ForeignNode(tool) ? T("Ce nœud n'existe pas ou n'est pas dans vos groupes.")
        : (tool.Wizard && _Access.HoldsMaintenance(Dc, Choice)) || LimitedOpens(tool)
            ? null
            : MissingRightOn(DatacenterActionRules.ToolCapability(tool.Wizard || tool.Setup || tool.Optimization || tool.CephAction is not null || tool.OpensOwnScreen), Dc);

    /// <summary>
    ///     Maintenance wizard opened on a node the person does not hold while they hold others of the datacenter: an unknown node
    ///     and a node of another group are reported the same way, and the wizard does not open.
    /// </summary>
    private bool ForeignNode(ToolInfo tool) => tool.Wizard && !string.IsNullOrEmpty(Choice) && Choice != MaintenancePlanner.ClusterChoice && !_Access.HoldsMaintenance(Dc, Choice)
                                               && _Access.HoldsInDatacenter(Capabilities.NodesMaintenance, Dc);

    /// <summary>Offered tile: only the allowed tools.</summary>
    /// Setting tool (Configure Ceph): the function on a whole datacenter, never offered to a mere member node.
    private bool Offered(ToolInfo tool) => tool.Hub ? ToolCatalog.CephActions.Any(Offered) || ZoneTileOffered
        : MissingRightText(tool) is null && (!tool.Setup || WholeDatacenter(DatacenterActionRules.ToolCapability(true)));

    /// <summary>"Add a node": the right of the datacenter page button (node maintenance on the whole datacenter), never in "view as".</summary>
    private string? JoinMissingRight() => _Access.IsViewingAs ? T("Indisponible en « voir comme » : cet outil écrit sur le cluster.")
        : MissingRightOn(Capabilities.NodesMaintenance, Dc) ?? (WholeDatacenter(Capabilities.NodesMaintenance) ? null : T("Cette action porte sur un datacenter entier."));

    /// <summary>Reason why an action of the Ceph tile is greyed out on the chosen datacenter, null: allowed (same rule as the old tile).</summary>
    private string? CephActionReason(ToolInfo action) => MissingRightText(action)
        ?? (action.Setup && !WholeDatacenter(DatacenterActionRules.ToolCapability(true)) ? T("Cette action porte sur un datacenter entier : vous ne tenez qu'une partie des nœuds.") : null);

    /// <summary>"Maintenance by zone": the maintenance of the whole cluster, offered to whoever is offered maintenance.</summary>
    private string? CephZoneReason => ZoneTileOffered ? null : MissingRightOn(Capabilities.NodesMaintenance, Dc) ?? T("Cette action porte sur un datacenter entier.");

    private static string CephActionName(string actionId) =>
        actionId == ToolsPageRules.CephZoneAction ? T("Maintenance par zone") : ToolCatalog.Find(actionId)?.TileTitle ?? actionId;

    private string? CephReason(string actionId) =>
        actionId == ToolsPageRules.CephZoneAction ? CephZoneReason : ToolCatalog.Find(actionId) is { IsCephAction: true } action ? CephActionReason(action) : T("Action inconnue.");

    /// <summary>
    ///     Account limited to pools or VMs: "VM object" tool whose action it has on its VMs, on a datacenter it does not read in
    ///     full (on the chosen datacenter, otherwise on one of them). The API reduces the preview to its VMs and checks each VM again at launch.
    /// </summary>
    private bool LimitedOpens(ToolInfo tool, string? datacenterId = null) =>
        ToolPerimeterRules.GuestFunction(tool.Id) is { } function
        && ((datacenterId ?? Dc) is { } dc
            ? !_Access.ReadsWholeDatacenter(dc) && _Access.HoldsInDatacenter(function, dc)
            : _AllDatacenters?.Any(d => !_Access.ReadsWholeDatacenter(d.Id) && _Access.HoldsInDatacenter(function, d.Id)) == true);

    /// <summary>"Run": "Tools" on this whole datacenter, or the "VM object" tool of a limited account; never in "view as".</summary>
    private bool CanLaunch(ToolInfo tool) => _Access.CanOnDatacenter(Capabilities.Tools, Dc) || (!_Access.IsViewingAs && LimitedOpens(tool));

    private bool WholeDatacenter(string capability) =>
        Dc is not null ? _Access.HoldsOnDatacenter(capability, Dc) : _Datacenters?.Any(d => _Access.HoldsOnDatacenter(capability, d.Id)) == true;

    /// <summary>Note of a one-window tool (Change the CPU, Free host RAM): on the chosen datacenter, otherwise on one of them.</summary>
    private string? WindowMissingRight(string? datacenterId) => MissingRightOn(Capabilities.Tools, datacenterId);

    private string? MissingRightOn(string capability, string? datacenterId) => _Access.MissingFunctionText(capability, datacenterId);

    private static bool MovesVms(ToolInfo? tool) => ToolsPageRules.MovesVms(tool?.Id);
    private readonly HashSet<string> _Selected = [];
    private string? _LoadedKey;

    [SupplyParameterFromQuery(Name = "dc")]
    public string? Dc { get; set; }

    /// <summary>"?dc=" by name ("?dc=labo") or id: the datacenter is found before any loading.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        Dc = await _Routes.DatacenterQueryAsync(Dc);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    [SupplyParameterFromQuery(Name = "tool")]
    public string? ToolId { get; set; }

    [SupplyParameterFromQuery(Name = "choice")]
    public string? Choice { get; set; }

    /// <summary>Move disks opened from Health: numbers of the VMs to preselect, separated by commas.</summary>
    [SupplyParameterFromQuery(Name = "vms")]
    public string? Vms { get; set; }

    private HashSet<int> VmIds => ToolsPageRules.ParseVmIds(Vms);

    /// <summary>Maintenance of a node: preset of the operations ("evacuate", "update", "return"), all otherwise.</summary>
    [SupplyParameterFromQuery(Name = "ops")]
    public string? Ops { get; set; }

    /// <summary>Ceph tile: the preselected action (identifier of a Ceph tool, or that of maintenance by zone).</summary>
    [SupplyParameterFromQuery(Name = "action")]
    public string? Action { get; set; }

    private string? _HubAction;
    private string? _HubActionSeen;

    /// <summary>"Add a node" tile: nodes of the datacenter (next name and address suggested), and the window to open once its nodes are read.</summary>
    private IReadOnlyList<NodeSummary> _JoinNodes = [];
    private string? _JoinNodesDc;
    private string? _JoinAutoOpenFor;
    private NodeJoinDialog? _Join;

    /// <summary>"zones=1": the "The whole cluster" wizard opens with "Zone by zone" turned on (tile of Tools › Ceph).</summary>
    [SupplyParameterFromQuery(Name = "zones")]
    public string? Zones { get; set; }

    /// <summary>Schedule reopened from Tasks to edit it (its identifier): the wizard takes its choices again.</summary>
    [SupplyParameterFromQuery(Name = "schedule")]
    public int? ScheduleId { get; set; }

    private ScheduledMaintenanceDto? _Schedule;

    /// <summary>Reopened schedule not found (started or cancelled in the meantime): said at the top of the wizard.</summary>
    private bool _ScheduleMissing;

    private ErrorDetail? _ScheduleError;

    private IReadOnlyList<NodeMaintenanceStatusDto> _NodeStatuses = [];

    /// <summary>Datacenter whose servers are read in <see cref="_NodeStatuses" /> (another one: list being read).</summary>
    private string? _NodeStatusesDc;

    /// <summary>Small counter of the "Scheduled actions" tile: active schedules and the next one (a single reading of the list, without Proxmox).</summary>
    private string? _PlanSummary;

    /// <summary>True once the tool of the address is recognized: before that, the spinner (not the tool grid, which would flicker).</summary>
    private bool _ToolResolved;

    protected override async Task OnInitializedAsync()
    {
        _Hub.JobUpdated += OnJobUpdated;
        await _Access.EnsureLoadedAsync();
        // Prerendering (F5, typed address): the page and the spinner right away, the readings once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        if ((await _PublicSettings.GetValuesAsync()) is { } values)
        {
            _DefaultMoves = ToolsPageRules.ReadInt(values, OperationsSettings.MigrationParallelDefault.Key, _DefaultMoves);
            _MaxParallelism = ToolsPageRules.ReadInt(values, OperationsSettings.MigrationParallelMax.Key, _MaxParallelism);
            if (MovesVms(_Tool))
                _Parallelism = Math.Clamp(_DefaultMoves, 1, _MaxParallelism);
        }

        await LoadDatacentersAsync();
        if (_Access.Has(Capabilities.Infrastructure) && (await _Api.GetActionSchedulesAsync()).Data is { } schedules)
            _PlanSummary = ToolsPageRules.ActionPlannerSummary(schedules);
    }

    /// <summary>Datacenters read in full; unreadable list: its error ("Retry" re-reads it), never "No datacenter".</summary>
    private async Task LoadDatacentersAsync()
    {
        _DatacentersError = null;
        // Like the datacenter choice of the other pages (DatacenterPicker): only the datacenters read in full.
        var datacenters = await _Api.GetDatacentersAsync();
        _DatacentersError = datacenters.Data is null ? datacenters.Error ?? new ErrorDetail { Code = ApiErrorCodes.InternalError, Message = Messages.Error_Internal } : null;
        var whole = (datacenters.Data ?? []).Where(d => _Access.ReadsWholeDatacenter(d.Id)).ToList();
        _PartialOnly = whole.Count == 0 && datacenters.Data is { Count: > 0 };
        _Datacenters = whole;
        _AllDatacenters = datacenters.Data ?? [];
        _WizardDatacenters = [.. (datacenters.Data ?? []).Where(d => _Access.ReadsWholeDatacenter(d.Id) || _Access.HoldsMaintenance(d.Id, null))];
    }

    protected override async Task OnParametersSetAsync()
    {
        // Old link of the "Evacuate a node" tool (past job, schedule, favorite): the maintenance wizard, "Evacuate" mode.
        if (ToolId == ToolIds.Evacuate)
        {
            _Navigation.NavigateTo(MaintenancePlanner.LegacyEvacuatePath(Dc, Choice, ScheduleId), replace: true);
            return;
        }

        var tool = ToolCatalog.Find(ToolId);
        if (tool is { Window: true })
        {
            // Prerendering (F5, typed address): the window opens once the page is interactive, a redirection of the first HTML would lose it.
            if (!RendererInfo.IsInteractive)
                return;
            _OpenWindow = ToolsPageRules.WindowRequest(tool.Id, tool.Window, Dc, Choice);
            Navigate(Dc, null, null);
            return;
        }

        if (tool != _Tool)
        {
            _Tool = tool;
            _Chosen.Clear();
            _Parallelism = ToolsPageRules.InitialParallelism(tool?.Id, tool?.Parallelism ?? 1, _DefaultMoves, _MaxParallelism);
        }

        _ToolResolved = true;
        if (_Tool is not { IsNodeJoin: true })
            _JoinAutoOpenFor = null;
        if (_Tool is { Hub: true } && Action != _HubActionSeen)
        {
            _HubActionSeen = Action;
            if (Action == ToolsPageRules.CephZoneAction || ToolCatalog.Find(Action) is { IsCephAction: true })
                _HubAction = Action;
        }

        // Prerendering (F5, typed address): the page and the spinner right away, the readings once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;

        _Datacenter = ToolDatacenters?.FirstOrDefault(d => d.Id == Dc);

        // Tool or maintenance wizard opened without a datacenter (palette, link) while there is only one: chosen by default, like the other pages.
        if (_Tool is not null && string.IsNullOrEmpty(Dc) && ToolDatacenters is [var only])
        {
            SelectDatacenter(only.Id);
            return;
        }

        // Ceph page action (tile of Tools › Ceph, palette): its datacenter known, the Ceph page opens on it, the action open.
        if (_Tool is { CephAction: { } cephAction } && !string.IsNullOrEmpty(Dc))
        {
            _Navigation.NavigateTo(AppLinks.CephAction(Dc, cephAction), replace: true);
            return;
        }

        var key = $"{Dc}|{ToolId}|{Choice}";
        if (key == _LoadedKey)
            return;
        _LoadedKey = key;
        // Preview of the previous tool still in flight: abandoned, even if the new state does not re-read one (tool list, wizard).
        _PreviewRequest++;
        _Loading = false;
        _Target = "";
        // The error of the previous tool or datacenter goes away with its preview.
        (_Preview, _Error) = (null, null);
        _Selected.Clear();
        // HA maintenance depends on the node: its choice does not carry over from one node to another.
        _Chosen.Remove(ToolOptionIds.HaMaintenance);
        if (string.IsNullOrEmpty(Choice))
        {
            _SourceChoices = [];
            _SourceHints = new Dictionary<string, string>();
        }

        // Open step: the next one after a choice made in the wizard, otherwise the first unfilled step (a complete direct link → the preview).
        _Open = _OpenAfterNavigation ?? ToolSteps.Initial(StepInput);
        _OpenAfterNavigation = null;

        if (_Tool is { Wizard: true } && !string.IsNullOrEmpty(Dc))
        {
            // Only a pending schedule can be edited; started, running or cancelled in the meantime: we say so.
            await LoadScheduleAsync();
            await LoadNodeStatusesAsync();
        }
        else if (_Tool is { IsNodeJoin: true } && _Datacenter is not null)
            await LoadJoinNodesAsync();
        else if (_Tool is { Optimization: false, Setup: false, OpensOwnScreen: false } && _Datacenter is not null)
            await LoadPreviewAsync();
    }

    /// <summary>
    ///     Schedule to edit. Unreadable: said, with "Retry", and the wizard waits: without it, it would open empty and save a second schedule
    ///     beside the first one.
    /// </summary>
    private async Task LoadScheduleAsync()
    {
        (_Schedule, _ScheduleMissing, _ScheduleError) = (null, false, null);
        if (ScheduleId is not { } id)
            return;
        var response = await _Api.GetScheduledMaintenancesAsync();
        if (id != ScheduleId)
            return;
        _ScheduleError = response.Success ? null : response.Error;
        _Schedule = response.Data?.FirstOrDefault(s => s.Id == id && s.DatacenterId == Dc && s.Node == Choice && s.State == ScheduledMaintenanceState.Pending);
        _ScheduleMissing = response.Data is not null && _Schedule is null;
    }

    /// <summary>Nodes of the datacenter for the maintenance wizard (VMs to bring back, maintenance in progress).</summary>
    private async Task LoadNodeStatusesAsync()
    {
        if (string.IsNullOrEmpty(Dc))
            return;
        var dc = Dc;
        var response = await _Api.GetMaintenanceStatusAsync(dc);
        if (dc != Dc)
            return;
        _NodeStatuses = response.Data ?? (_NodeStatusesDc == dc ? _NodeStatuses : []);
        _NodeStatusesDc = dc;
        _Error = response.Error;
    }

    /// <summary>Nodes excluded from the rebalancing (names separated by commas), reset when the datacenter changes.</summary>
    private string _ExcludedNodes = "";

    private string? _ExcludedDc;

    private async Task ExcludeNodeAsync(string node)
    {
        _ExcludedNodes = RebalanceProjection.Toggle(_ExcludedNodes, node);
        await LoadPreviewAsync();
    }

    // Number of the last requested preview: the response of a click overtaken by another is ignored, as for the node states.
    private int _PreviewRequest;

    /// <summary>The preview shown is no longer the one of the choices made: being read again, or its reading failed.</summary>
    private bool _PreviewStale;

    private async Task LoadPreviewAsync()
    {
        var request = ++_PreviewRequest;
        if (_ExcludedDc != Dc)
            (_ExcludedNodes, _ExcludedDc) = ("", Dc);
        if (_Tool is null or { Wizard: true } or { Optimization: true } or { Setup: true } || string.IsNullOrEmpty(Dc))
            return;
        var tool = _Tool;
        _Loading = _PreviewStale = true;
        _Error = null;
        StateHasChanged();
        // Opened from Health with VMs and without a source: the source is the one that holds these VMs.
        if (tool.Id == ToolIds.DiskMove && string.IsNullOrEmpty(Choice) && VmIds is { Count: > 0 } wanted && await SourceOfAsync(wanted) is { } source)
        {
            SelectChoice(source);
            return;
        }

        // Rebalance RAM: the choice sent is the list of nodes excluded by a click on the plan.
        var choice = tool.Id == ToolIds.Rebalance ? _ExcludedNodes : Choice;
        var response = await _Api.PreviewToolAsync(Dc, tool.Id, choice, PreviewValue(ToolOptionIds.Main), PreviewValue(ToolOptionIds.HaMaintenance));
        if (request != _PreviewRequest)
            return;
        _Loading = false;
        if (!response.Success || response.Data is null)
        {
            _Error = response.Error;
            return;
        }

        _Preview = response.Data;
        _PreviewStale = false;
        // The choices (nodes, source storages) and their hints feed step 2. Tool with a source and a target (move disks): with
        // a source, the preview only gives the targets; the sources are re-read once (preview without a choice).
        if (tool.TargetLabel is null || string.IsNullOrEmpty(Choice))
            (_SourceChoices, _SourceHints) = (_Preview.Choices, _Preview.ChoiceHints);
        else if (_SourceChoices.Count == 0)
        {
            var sources = await SourcesAsync(tool, Choice);
            if (request != _PreviewRequest)
                return;
            (_SourceChoices, _SourceHints) = sources;
        }
        if (tool.TargetLabel is not null && !_Preview.Choices.Contains(_Target))
            _Target = "";

        // Default selection: everything that is applicable and offered by default (one unchecks what is not wanted; a lab VM to
        // put under HA is checked by hand).
        _Selected.Clear();
        foreach (var item in _Preview.Items.Where(i => i is { Applicable: true, Preselected: true } && Refusal(i) is null))
            _Selected.Add(Key(item));
        // Coming from Health: only the VMs of the item are checked (if the source holds at least one).
        if (tool.Id == ToolIds.DiskMove && VmIds is { Count: > 0 } vms && _Preview.Items.Where(i => i.Applicable && vms.Contains(i.VmId)).ToList() is { Count: > 0 } picked)
        {
            _Selected.Clear();
            foreach (var item in picked)
                _Selected.Add(Key(item));
        }
    }

    /// <summary>First source storage whose preview contains one of the requested VMs; null if none (the person chooses).</summary>
    private async Task<string?> SourceOfAsync(HashSet<int> wanted)
    {
        var sources = (await _Api.PreviewToolAsync(Dc!, ToolIds.DiskMove, null, false)).Data?.Choices ?? [];
        foreach (var source in sources)
            if ((await _Api.PreviewToolAsync(Dc!, ToolIds.DiskMove, source, false)).Data is { } data && data.Items.Any(i => wanted.Contains(i.VmId)))
                return source;
        return null;
    }

    /// <summary>
    ///     Tool with a source and a target (move disks) opened by a direct link (?choice=…): the preview with the source only gives the
    ///     targets; the sources are re-read (preview without a choice) to be able to change it. The source of the link stays offered.
    /// </summary>
    private async Task<(IReadOnlyList<string>, IReadOnlyDictionary<string, string>)> SourcesAsync(ToolInfo tool, string choice)
    {
        var data = (await _Api.PreviewToolAsync(Dc!, tool.Id, null, false)).Data;
        var sources = data?.Choices ?? [];
        return (ToolsPageRules.SourcesWithLink(sources, choice), data?.ChoiceHints ?? new Dictionary<string, string>());
    }

    // ============================================================================ options

    /// <summary>"HA maintenance" box of the tool for the chosen node (Evacuate, Reintegrate), based on the preview.</summary>
    private ToolHaOffer HaOffer => _Tool?.Option(ToolOptionIds.HaMaintenance) is null ? ToolHaOffer.Hidden : ToolHaMaintenance.Offer(_Tool.Id, Choice, _Preview);

    /// <summary>Box offered on screen.</summary>
    private bool OptionVisible(ToolOption option) => option.Id != ToolOptionIds.HaMaintenance || HaOffer.Visible;

    /// <summary>Value of a box: the one chosen by the person, otherwise its default value; HA maintenance follows the node state.</summary>
    private bool OptionValue(string id) => _Tool?.Option(id) is { } option && (id == ToolOptionIds.HaMaintenance
        ? ToolHaMaintenance.Effective(HaOffer, _Chosen.TryGetValue(id, out var ha) ? ha : null)
        : _Chosen.TryGetValue(id, out var chosen) ? chosen : option.Default);

    /// <summary>Value passed to the preview computation: only for a box that counts in the preview.</summary>
    private bool PreviewValue(string id) => _Tool?.Option(id) is { Scope: ToolOptionScope.Preview } && OptionValue(id);

    private async Task SetOptionAsync(ToolOption option, bool value)
    {
        _Chosen[option.Id] = value;
        if (option.Scope == ToolOptionScope.Preview)
            await LoadPreviewAsync();
    }

    // ============================================================================ steps

    /// <summary>A single wizard model: prepare (datacenter, choice, target, options), check the preview, run.</summary>
    private WizardStep ToolStepNow => _Open != ToolStepKind.Preview
        ? WizardStep.Prepare
        : WizardSteps.Current(true, _Preview is not null, _Selected.Count == 0);

    private ToolStepInput StepInput => new(_Tool?.ChoiceLabel is not null, _Tool?.TargetLabel is not null, _Datacenter is not null, !string.IsNullOrEmpty(Choice),
        !string.IsNullOrEmpty(_Target));

    private void OpenStep(ToolStepKind kind) => _Open = ToolSteps.Open(kind, StepInput);

    private static string StepTitle(ToolInfo tool, ToolStepKind kind) => kind switch
    {
        ToolStepKind.Datacenter => "Datacenter",
        ToolStepKind.Choice => tool.ChoiceLabel ?? T("Choix"),
        ToolStepKind.Target => tool.TargetLabel ?? T("Cible"),
        ToolStepKind.Options => "Options",
        _ => T("Aperçu et lancement")
    };

    /// <summary>Summary of a collapsed step: what was chosen in it.</summary>
    private string StepSummary(ToolInfo tool, ToolStepKind kind) => kind switch
    {
        ToolStepKind.Datacenter => _Datacenter is null ? "" : ToolChoiceHints.Join(_Datacenter.Name, ToolChoiceHints.Datacenter(_Datacenter.Protection, null)),
        ToolStepKind.Choice => ToolChoiceHints.Join(Choice, Choice is null ? null : _SourceHints.GetValueOrDefault(Choice)),
        ToolStepKind.Target => ToolChoiceHints.Join(_Target, _Preview?.ChoiceHints.GetValueOrDefault(_Target)),
        ToolStepKind.Options => ToolChoiceHints.Join([
            .. tool.AllOptions.Where(OptionVisible).Select(o => OptionValue(o.Id) ? o.SummaryLabel : o.OffShort),
            ToolsPageRules.EffectiveParallelism(_Parallelism, _MaxParallelism) is var parallelism && parallelism <= 1 ? T("une étape à la fois") : T("{0} étapes à la fois", parallelism)
        ]),
        _ => _Loading ? T("calcul de l'aperçu")
            : _Preview is { Blocked: not null } ? T("refusé sur ce datacenter")
            : _Preview is { } p ? p.Items.Count == 0 ? T("rien à faire") : $"{Words.N(p.Items.Count(i => i.Applicable && Refusal(i) is null), T("applicable"), T("applicables"))}, {Words.N(_Selected.Count, T("sélectionné"), T("sélectionnés"))}"
            : ""
    };

    private RenderFragment StepBody(ToolInfo tool, ToolStepKind kind) => kind switch
    {
        ToolStepKind.Datacenter => DatacenterStep,
        ToolStepKind.Choice => ChoiceStep(tool),
        ToolStepKind.Target => TargetStep(tool),
        ToolStepKind.Options => OptionsStep(tool),
        _ => PreviewStep(tool)
    };

    private void ChooseDatacenter(string id)
    {
        if (id == Dc)
        {
            // Same datacenter: the following choices stay, we move on.
            _Open = ToolSteps.Next(ToolStepKind.Datacenter, StepInput, HasOptions);
            return;
        }

        _OpenAfterNavigation = ToolSteps.Next(ToolStepKind.Datacenter, StepInput with { Datacenter = true, Choice = false, Target = false }, HasOptions);
        SelectDatacenter(id);
    }

    private void ChooseChoice(string choice)
    {
        if (choice == Choice)
        {
            // Same choice: nothing to recompute, we move on.
            _Open = ToolSteps.Next(ToolStepKind.Choice, StepInput, HasOptions);
            return;
        }

        _OpenAfterNavigation = ToolSteps.Next(ToolStepKind.Choice, StepInput with { Choice = true, Target = false }, HasOptions);
        SelectChoice(choice);
    }

    private void ChooseTarget(string target)
    {
        _Target = target;
        // A disk this target cannot receive (container to a storage without "rootdir"…) is never checked.
        foreach (var item in _Preview?.Items.Where(i => i.RefusedFor(target) is not null) ?? [])
            _Selected.Remove(Key(item));
        _Open = ToolSteps.Next(ToolStepKind.Target, StepInput, HasOptions);
    }

    /// <summary>Why this line cannot go to the chosen target (disk move); null otherwise.</summary>
    private string? Refusal(ToolItemDto item) => item.RefusedFor(_Target);

    // Icons of the choice squares, the same as the Datacenter / Host squares of the maintenance wizard.
    private const string NodeIcon = "bi-hdd-rack-fill";
    private const string StorageIcon = "bi-database-fill";

    /// <summary>The tool has checkboxes: the "Options" step opens before the preview.</summary>
    private bool HasOptions => _Tool?.AllOptions.Count > 0;

    // ============================================================================ lancement

    private async Task ApplyAsync()
    {
        if (_Tool is not { } tool || _Preview is null || _PreviewStale || _Datacenter is null)
            return;
        var items = _Preview.Items.Where(i => i.Applicable && Refusal(i) is null && _Selected.Contains(Key(i))).ToList();
        if (items.Count == 0)
        {
            _Toasts.ShowWarning(Messages.Ui_Tool_NothingSelected);
            return;
        }

        var parallelism = ToolsPageRules.EffectiveParallelism(_Parallelism, _MaxParallelism);
        var option = OptionValue(ToolOptionIds.Main);
        var ha = OptionValue(ToolOptionIds.HaMaintenance);
        var detail = ToolsPageRules.ApplyDetail(tool.Id, tool.TargetLabel is not null, _Target, Choice, option, ha,
            tool.Option(ToolOptionIds.Main) is { Scope: ToolOptionScope.Apply } main ? main.Label : null, items.Count(i => i.Status == "running"),
            tool.Id == ToolIds.DiskMove ? items.Count(i => i.Reason == Messages.Tool_DiskMove_Snapshots) : 0, items.Count);

        var confirmed = await _Dialogs.ConfirmAsync(new ConfirmDialogRequest(
            T("{0} : {1}", tool.Title, Words.N(items.Count, T("élément"), T("éléments"))),
            detail + (parallelism == 1 ? T("Étapes lancées une à la fois, chaque tâche Proxmox attendue avant la suivante. ") : T("Étapes lancées {0} à la fois, chaque tâche Proxmox attendue avant la suivante. ", parallelism))
            + T("L'opération peut être interrompue : les étapes en cours vont alors à leur terme."),
            T("Lancer"), Danger: tool.Danger,
            Target: new OperationTarget(new DatacenterRef(_Datacenter.Id, _Datacenter.Name, _Datacenter.Protection),
                ObjectList.Values(items.Take(8).Select(i => tool.Id == ToolIds.Rebalance ? $"{i.VmId} {i.Name} → {i.Argument}" : $"{i.VmId} {i.Name}")) + (items.Count > 8 ? $" … (+{items.Count - 8})" : ""),
                Passkey: tool.Id == ToolIds.OsType ? PasskeyPlan.ForOsType([.. items.Select(i => i.VmId)]) : PasskeyPlan.ForTool(tool.Id)),
            Icon: CommandIcons.Start));
        if (!confirmed)
            return;

        _Applying = true;
        var response = await _Api.ApplyToolAsync(_Datacenter.Id, tool.Id, new ToolApplyRequest
        {
            Items = items.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument, Name = i.Name }).ToList(),
            Choice = tool.TargetLabel is not null ? _Target : Choice,
            Option = option,
            HaMaintenance = ha,
            Parallelism = parallelism
        });
        _Applying = false;
        if (!response.Success || response.Data is null)
        {
            _Toasts.ShowError(response.Error, Messages.Ui_Tool_Failed);
            return;
        }

        _Navigation.NavigateTo(JobRules.PagePath(response.Data.Id));
    }

    private void OnJobUpdated(JobDto job)
    {
        // Job of this tool finished: the preview is recomputed (what was done disappears from the list), then the page redrawn (the call
        // comes from the hub, outside an interface event: nothing redraws it otherwise).
        if (job.IsFinished && job.DatacenterId == Dc && job.Tool == _Tool?.Id)
        {
            _ = InvokeAsync(async () =>
            {
                await (_Tool is { Wizard: true } ? LoadNodeStatusesAsync() : LoadPreviewAsync());
                StateHasChanged();
            });
        }
    }

    private static string Key(ToolItemDto item) => ToolsPageRules.ItemKey(item);

    /// <summary>Hover of a tile: the equivalent commands, then what the tool does (the tile only shows its name).</summary>
    private static string Hint(string script, string description) => T("{0} : {1}", script, description);

    /// <summary>Number of tools of a group, stated next to its title (maintenance and its variants each count).</summary>
    private string GroupCount(ToolGroup group) =>
        ToolCatalog.Tools.Count(t => t is { Optimization: false, InCeph: false } && t.Group == group && (Offered(t) || t.IsNodeJoin)) + (group == ToolGroup.Vms ? 2 : 0) is var count && count == 1
            ? T("{0} outil", count)
            : T("{0} outils", count);

    private bool AnyOffered(Func<ToolInfo, bool> filter) => ToolCatalog.Tools.Any(t => filter(t) && Offered(t));

    /// <summary>Checkable operations of the maintenance wizard (one subtask each, Stop included), for the badge of its tile.</summary>
    private static int MaintenanceSteps => MaintenancePlanner.Order.Count;

    private static string LaunchButton(ToolInfo tool) => ToolsPageRules.LaunchButton(tool.Id, tool.Danger);

    private static string Accent(string id) => ToolsPageRules.Accent(id);

    private string SelectedText => Words.N(_Selected.Count, T("élément"), T("éléments"));

    private string ExportPreview() => CsvExport.Build(_Preview?.Items ?? [],
    [
        new CsvColumn<ToolItemDto>("VMID", i => i.VmId), new(T("Nom"), i => i.Name), new("Type", i => i.Type == GuestType.Lxc ? "CT" : "VM"),
        new(T("Nœud"), i => i.Node), new(T("État"), i => i.Status), new(T("Actuel"), i => i.Current), new(T("Proposé"), i => i.Proposed),
        new("Applicable", i => i.Applicable), new(T("Proposé d'office"), i => i is { Applicable: true, Preselected: true }),
        new(T("Sélectionné"), i => _Selected.Contains(Key(i))), new(T("Remarque"), i => i.Reason)
    ]);

    private void Toggle(string key, bool selected)
    {
        if (selected)
            _Selected.Add(key);
        else
            _Selected.Remove(key);
    }

    private void SelectAll(IEnumerable<ToolItemDto> items)
    {
        foreach (var item in items.Where(i => Refusal(i) is null))
            _Selected.Add(Key(item));
    }

    private void SelectDatacenter(string id) => Navigate(id, ToolId, null);

    private void SelectTool(string? id) => Navigate(Dc, id, null);

    private CpuBulkDialog? _CpuBulk;
    private RamReclaimDialog? _RamReclaim;
    private CephAlignDialog? _CephRestart;

    /// <summary>A one-window tool opens over the grid; the others open their wizard.</summary>
    private async Task OpenToolAsync(ToolInfo tool)
    {
        if (tool.IsNodeJoin && JoinMissingRight() is not null)
            return;

        // Ceph page action: its datacenter already chosen (or the only one), the Ceph page right away; otherwise the tool asks for the datacenter.
        if (tool.CephAction is { } cephAction && (Dc ?? (_Datacenters is [var only] ? only.Id : null)) is { } cephDc)
            _Navigation.NavigateTo(AppLinks.CephAction(cephDc, cephAction));
        else if (tool.Window)
            await OpenWindowAsync(tool.Id);
        else
            SelectTool(tool.Id);
    }

    /// <summary>
    ///     Ceph tile: "Continue" opens the chosen action on the chosen datacenter, exactly like the old tile of that action
    ///     (Ceph page, restart window, configuration panel, maintenance by zone wizard).
    /// </summary>
    private async Task ContinueCephAsync()
    {
        if (_HubAction is not { } id || string.IsNullOrEmpty(Dc) || CephReason(id) is not null)
            return;
        if (id == ToolsPageRules.CephZoneAction)
            _Navigation.NavigateTo(ZoneTilePath);
        else if (ToolCatalog.Find(id) is { IsCephAction: true } action)
            await OpenToolAsync(action);
    }

    /// <summary>Nodes of the chosen datacenter, read for the "Add a node" window (next name and address suggested).</summary>
    private async Task LoadJoinNodesAsync()
    {
        var dc = Dc;
        if (string.IsNullOrEmpty(dc))
            return;
        var overview = await _Api.GetDatacenterOverviewAsync(dc);
        if (dc != Dc)
            return;
        _JoinNodes = overview.Data?.Nodes ?? [];
        _JoinNodesDc = dc;
        // The window opens by itself once per chosen datacenter (OnAfterRenderAsync), then through the page button.
        _JoinPending = _JoinAutoOpenFor != dc && JoinMissingRight() is null;
        StateHasChanged();
    }

    private bool _JoinPending;

    /// <summary>Tool window (Change the CPU, Free host RAM, Reboot Ceph), on the datacenter and node of the page.</summary>
    private async Task OpenWindowAsync(string toolId)
    {
        if (toolId == ToolIds.RamReclaim && _RamReclaim is not null)
            await _RamReclaim.OpenAsync(Dc, Choice);
        else if (toolId == ToolIds.CpuBulk && _CpuBulk is not null)
            await _CpuBulk.OpenAsync(Dc);
        else if (toolId == ToolIds.CephRestart && _CephRestart is not null)
            await _CephRestart.OpenRestartAsync(Dc);
    }

    /// <summary>Link to a one-window tool ("Back to the origin" of a job, "Free" button of a node): the window opens after the render, the grid below.</summary>
    private ToolWindowRequest? _OpenWindow;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_JoinPending && _Join is not null && _JoinNodesDc == Dc && _Tool is { IsNodeJoin: true })
        {
            (_JoinPending, _JoinAutoOpenFor) = (false, Dc);
            await _Join.ShowAsync();
            return;
        }

        // Opened once the window has received the read datacenters (not the empty waiting list): datacenter and node of the link preselected.
        if (_OpenWindow is not { } open || _CpuBulk is null || _RamReclaim is null)
            return;
        if (open.ToolId == ToolIds.RamReclaim && ToolsPageRules.ReadyToOpen(open, _Datacenters, _RamReclaim.Datacenters))
        {
            _OpenWindow = null;
            await _RamReclaim.OpenAsync(open.DatacenterId, open.Node);
        }
        else if (open.ToolId == ToolIds.CpuBulk && ToolsPageRules.ReadyToOpen(open, _Datacenters, _CpuBulk.Datacenters))
        {
            _OpenWindow = null;
            await _CpuBulk.OpenAsync(open.DatacenterId);
        }
        else if (open.ToolId == ToolIds.CephRestart && _CephRestart is not null && ToolsPageRules.ReadyToOpen(open, _Datacenters, _CephRestart.Datacenters))
        {
            _OpenWindow = null;
            await _CephRestart.OpenRestartAsync(open.DatacenterId, open.Node, fromPage: open.Node is not null);
        }
        else if (_Datacenters is not null)
            StateHasChanged(); // one more render gives the read list to the window
    }

    private void SelectChoice(string? choice) => Navigate(Dc, ToolId, string.IsNullOrEmpty(choice) ? null : choice);

    private void Navigate(string? dc, string? tool, string? choice) =>
        _Navigation.NavigateTo(_Navigation.GetUriWithQueryParameters(_Navigation.ToAbsoluteUri("/tools").ToString(),
            // "zones=1" follows maintenance as long as one chooses the datacenter then "The whole cluster" (tile of Tools › Ceph).
            new Dictionary<string, object?>(ToolsPageRules.QueryParameters(dc, tool, choice, Ops, Vms)) { ["zones"] = tool == ToolIds.Maintenance ? Zones : null, ["action"] = tool == ToolIds.CephHub ? _HubAction ?? Action : null }), replace: true);

    /// <summary>"Maintenance by zone" tile of Tools › Ceph: offered to whoever is offered maintenance (the large tile).</summary>
    private bool ZoneTileOffered => ToolCatalog.Tools.Any(t => t is { Wizard: true, Steps: null } && Offered(t));

    /// <summary>"The whole cluster" with "Zone by zone" turned on, on the chosen datacenter if there is one (otherwise it is chosen in the wizard).</summary>
    private string ZoneTilePath => Dc is not null
        ? MaintenancePlanner.WizardPath(Dc, MaintenancePlanner.ClusterChoice, zones: true)
        : $"/tools?tool={ToolIds.Maintenance}&choice={Uri.EscapeDataString(MaintenancePlanner.ClusterChoice)}&zones=1";

    public void Dispose() => _Hub.JobUpdated -= OnJobUpdated;
}
