using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wilco.Pages.Infrastructure;
using Wilco.Pages.Vms;
using Wilco.Services;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Health;

/// <summary>Health page: summary and list of the points of the last check result (the markup stays in HealthPage.razor).</summary>
public sealed partial class HealthPage
{
    /// <summary>Value of the "vue" address parameter that opens the list view.</summary>
    private const string ListView = "list";

    // Ring of a block: radius of the SVG circle (viewBox 84) and gap between two arcs.

    private static readonly HealthSeverity[] _Order = [HealthSeverity.Critical, HealthSeverity.Warning, HealthSeverity.Info];

    private HealthReportDto? _Report;
    private HealthStatusDto? _Status;
    private IReadOnlyList<HealthRunDto>? _History;
    private ErrorDetail? _Error;
    private string? _Notice;
    private string _Search = "";
    private IReadOnlySet<string> _Categories = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<HealthSeverity> _SeverityFilter = new HashSet<HealthSeverity>();

    /// <summary>"Explain" (AI): button shown if AI is enabled and has a key; points explained under their line.</summary>
    private bool _AiAvailable;

    private readonly Dictionary<HealthFindingDto, AiExplainRequest> _Explained = [];

    /// <summary>Points whose pills are all shown (click on "+N").</summary>
    private readonly HashSet<HealthFindingDto> _Expanded = [];

    /// <summary>Events whose detail is open (a click on their title).</summary>
    private readonly HashSet<HealthFindingDto> _Details = [];

    /// <summary>Points whose manual command is unfolded (collapsed by default).</summary>
    private readonly HashSet<HealthFindingDto> _Commands = [];

    private void ToggleCommand(HealthFindingDto finding)
    {
        if (!_Commands.Remove(finding))
            _Commands.Add(finding);
    }

    private void ToggleDetail(HealthFindingDto finding)
    {
        if (!_Details.Remove(finding))
            _Details.Add(finding);
    }

    /// <summary>Reruns requested from this page and not back yet ("*": all checks).</summary>
    private readonly HashSet<string> _Pending = new(StringComparer.Ordinal);

    // Public settings (Settings page, Health group): points of "To handle first", pills visible under a point.
    private int _PriorityPoints = 3;
    private int _VisibleItems = 3;

    /// <summary>Datacenter or PBS server whose points only are shown ("/health?dc=…" link from the other screens): list view.</summary>
    [SupplyParameterFromQuery(Name = "dc")]
    public string? Dc { get; set; }

    /// <summary>"?dc=" by name ("?dc=labo") or id: the datacenter is found before any loading.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        Dc = await _Routes.DatacenterQueryAsync(Dc);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>"liste": list view (otherwise the summary, unless a block is chosen).</summary>
    /// <summary>Point to show right away (key of its finding): link from a "point to see" of a datacenter page.</summary>
    [SupplyParameterFromQuery(Name = "point")]
    public string? Point { get; set; }

    private bool _PointShown;

    /// <summary>"Ignore" rule to show right away (identifier): "See the rule" link of the Ceph page.</summary>
    [SupplyParameterFromQuery(Name = "rule")]
    public string? Regle { get; set; }

    private bool _RuleShown;

    private static string RuleAnchor(long id) => HealthPageRules.RuleAnchor(id);

    private static string RuleAnchor(string id) => HealthPageRules.RuleAnchor(id);

    /// <summary>Lines of points of the same type whose detail is open (key: <see cref="HealthRow.Id" />).</summary>
    private readonly HashSet<string> _OpenGroups = new(StringComparer.Ordinal);

    private bool GroupOpen(HealthRow row) => _OpenGroups.Contains(row.Id) || (Point is not null && row.Findings.Any(f => f.Key == Point));

    private void ToggleGroup(HealthRow row)
    {
        if (!_OpenGroups.Remove(row.Id))
            _OpenGroups.Add(row.Id);
    }

    private string Focus(HealthFindingDto finding) => Point is not null && finding.Key == Point ? "health-focus" : "";

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // "/health?rule=…" link of the Ceph page: scrolls to the rule ("Ignored" section open), only once.
        if (!_RuleShown && Regle is not null && _Report is { Ignored.Count: > 0 })
        {
            _RuleShown = true;
            try
            {
                await _Js.TryVoidAsync("scrollHelper.scrollToElement", RuleAnchor(Regle));
            }
            catch (JSDisconnectedException)
            {
                // Circuit closed: no more browser to serve.
            }
        }

        // Once the report is there: scrolls to the requested point (only once).
        if (_PointShown || Point is null || _Report is null || HealthOverview.Anchor(Point) is not { } anchor)
            return;
        _PointShown = true;
        try
        {
            await _Js.TryVoidAsync("scrollHelper.scrollToElement", anchor);
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: no more browser to serve.
        }
    }

    /// <summary>"The other N" link: goes down to the list without leaving the page (a bare "#health-list", under <c>&lt;base href="/"&gt;</c>,
    /// opened the dashboard).</summary>
    private async Task ScrollToListAsync()
    {
        try
        {
            await _Js.TryVoidAsync("scrollHelper.scrollToElement", "health-list");
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: nothing to scroll.
        }
    }

    [SupplyParameterFromQuery(Name = "view")]
    public string? Vue { get; set; }

    /// <summary>Severity retained from the address ("?severity=critical", counters of the To handle widget): the list filtered on it.</summary>
    [SupplyParameterFromQuery(Name = "severity")]
    public string? Gravite { get; set; }

    private string? _Dc;
    private bool _List;
    private (string? Dc, string? Vue, string? Gravite)? _Query;

    private bool ReadOnly => _ViewAs.Target is not null;

    // Account limited to its VMs: the rerun targets a whole datacenter, nothing to rerun for it.
    private bool NoRefresh => HealthPageRules.NothingToRefresh(_Report, _Access.ReadsWholeDatacenter);

    /// <summary>The profile can start the "Set up" action (Health window and sentence of the other accounts under the point).</summary>
    private bool CanFix => !ReadOnly && _Ui.InAny(UserRoles.MaintainNodes);

    /// <summary>Action on a point of a PBS server: the PBS right alone is enough ("Operate PBS"), not "Node maintenance"; the API checks
    /// again.</summary>
    private bool CanFixPbs => !ReadOnly && _Ui.InAny(UserRoles.OperatePbs);

    /// <summary>The "Set up" action is allowed on this point: the PBS right for a PBS point, node maintenance otherwise.</summary>
    private bool CanFixOn(HealthFindingDto finding) =>
        finding.Key is { } key && _KindOf.GetValueOrDefault(key) == EndpointKind.Pbs
            ? CanFixPbs
            // Account limited to pools or VMs: it sees the points of its VMs, the action requires maintenance on the whole
            // datacenter (the API checks again).
            : CanFix && (finding.Key is not { } k || !_SectionOf.TryGetValue(k, out var dc) || _Access.CanOnDatacenter(Capabilities.NodesMaintenance, dc));

    private SshScriptDialog? _SshScript;

    /// <summary>"Update" of the "Old SSH key script" point: instead of the link, for those who update the scripts.</summary>
    private bool CanUpdateScript(HealthFindingDto finding) =>
        finding.Check == NodeSshScriptRules.HealthCheck && !ReadOnly && _Ui.InAny(UserRoles.UpdateNodeScripts);

    private Task ShowSshScriptAsync() => _SshScript?.ShowAsync(SshScriptOpening.Health) ?? Task.CompletedTask;

    private BackupJobAddDialog? _BackupAdd;
    private GuestBackupLauncher? _BackupNow;
    private TokenRightsDialog? _TokenRights;
    private DatacenterRef? _BackupDc;
    private static readonly DatacenterRef _NoDc = new("", "", default);

    /// <summary>Actions that open on arrival on their page ("action" parameter of the address) or are a tool: a link, not a Health
    /// window.</summary>
    private static bool IsLinkKind(HealthSolution solution) => solution.Kind is HealthSolutionKind.Go;

    /// <summary>Address of the action of a point (exact page, tab and "?action="), null when its target is not readable.</summary>
    private HealthSolutionRules.GoLink? GoOf(HealthFindingDto finding) =>
        HealthSolutionRules.For(finding.Check) is { } solution && IsLinkKind(solution)
            ? HealthSolutionRules.GoTarget(finding.Check, finding.Link, finding.Subject, finding.Items.Select(i => i.Link),
                finding.Key is { } key && _SectionOf.TryGetValue(key, out var dc) ? dc : null)
            : null;

    /// <summary>The action already leads where "Leads to" goes: a single button.</summary>
    private bool GoReplacesLink(HealthFindingDto finding) => GoOf(finding)?.Url == finding.Link;

    /// <summary>Second action of the point (<see cref="HealthSolutionRules.Also" />), with the right to back up VMs of the datacenter.</summary>
    private bool CanAlso(HealthFindingDto finding, out HealthSolution? also)
    {
        also = HealthSolutionRules.Also(finding.Check, finding.Items);
        return also is not null && !ReadOnly && finding.Key is { } key && _SectionOf.TryGetValue(key, out var dc)
               && _Access.CanInDatacenter(Capabilities.VmBackups, dc) && HealthSolutionRules.VmIds(finding.Items.Select(i => i.Link)).Count > 0;
    }

    private bool CanSolve(HealthFindingDto finding, out HealthSolution? solution)
    {
        solution = HealthSolutionRules.For(finding.Check, finding.Items);
        if (solution is null || ReadOnly)
            return false;
        string? dc = null;
        if (finding.Key is { } key)
            _SectionOf.TryGetValue(key, out dc);
        if (IsLinkKind(solution))
        {
            if (GoOf(finding) is null)
                return false;
            // Certificates, application address: roles outside the datacenter (without them, the landing page says "Access denied").
            if (HealthSolutionRules.RolesOfGo(solution) is { } roles)
                return _Ui.InAny(roles);
            // Ceph (end the maintenance, events), tools (rebalance, CPU profile) and dynamic RAM: without the function, the landing page opens nothing.
            if (HealthSolutionRules.RightOfGo(solution) is { } right)
                return dc is not null && (right.WholeDatacenter ? _Access.CanOnDatacenter(right.Capability, dc) : _Access.CanInDatacenter(right.Capability, dc));
            // Maintenance, repositories, NTP, DNS and certificate act on a node: the maintenance right of the datacenter.
            if (solution == HealthSolutionRules.JobEnable || solution == HealthSolutionRules.JobEdit || solution == HealthSolutionRules.DiskMove)
                return dc is not null && _Access.CanOnDatacenter(Capabilities.NodesMaintenance, dc);
            if (solution == HealthSolutionRules.VmUnlock || solution == HealthSolutionRules.VmRename)
                return dc is not null && _Access.CanInDatacenter(Capabilities.VmConfig, dc);
            if (solution == HealthSolutionRules.PbsGc || solution == HealthSolutionRules.PbsPrune)
                return _Ui.InAny(UserRoles.OperatePbs);
            var onNode = solution == HealthSolutionRules.NodeUpdate || solution == HealthSolutionRules.Maintenance || solution == HealthSolutionRules.SetupRepos || solution == HealthSolutionRules.SetupClock || solution == HealthSolutionRules.SetupDns;
            return !onNode || (dc is not null && _Access.CanOnDatacenter(Capabilities.NodesMaintenance, dc));
        }

        if (dc is null)
            return false;
        return solution.Kind switch
        {
            HealthSolutionKind.BackupNow => _Access.CanInDatacenter(Capabilities.VmBackups, dc) && HealthSolutionRules.VmIds(finding.Items.Select(i => i.Link)).Count > 0,
            HealthSolutionKind.BackupAdd => _Access.CanOnDatacenter(Capabilities.NodesMaintenance, dc) && HealthSolutionRules.VmIds(finding.Items.Select(i => i.Link)).Count > 0,
            HealthSolutionKind.ScriptUpdate => CanUpdateScript(finding),
            HealthSolutionKind.TokenRights => _Ui.InAny(UserRoles.ManageDatacenters),
            HealthSolutionKind.NetworkAlign => _Access.CanOnDatacenter(Capabilities.NodesMaintenance, dc),
            _ => false
        };
    }

    /// <summary>"Set up": diagnosis of the point read by the API, then the action (HealthFixDialog window), the point's page as a
    /// fallback.</summary>
    private async Task OpenFixAsync(HealthFindingDto finding, string? choice = null)
    {
        if (finding.Key is not { } key || !_SectionOf.TryGetValue(key, out var targetId) || _FixDialog is null)
            return;
        var page = HealthSolutionRules.GoTarget(finding.Check, finding.Link, finding.Subject, finding.Items.Select(i => i.Link), targetId);
        await _FixDialog.ShowAsync(finding, targetId, page?.Url, _KindOf.GetValueOrDefault(key), choice);
    }

    private HealthFixDialog? _FixDialog;
    private HealthRamDialog? _RamDialog;
    private HealthIoCapDialog? _IoDialog;

    /// <summary>"Reduce RAM" or "Cap I/O": the window of the point's node, with the datacenter for the target and arming.</summary>
    private async Task OpenVmGestureAsync(HealthFindingDto finding, bool ram)
    {
        if (finding.Key is not { } key || finding.Subject is not { } node || !_SectionOf.TryGetValue(key, out var dcId)
            || await ReadDatacenterAsync(dcId) is not { } dc)
            return;
        var datacenter = new DatacenterRef(dc.Id, dc.Name, dc.Protection);
        if (ram && _RamDialog is not null)
            await _RamDialog.ShowAsync(datacenter, node);
        else if (!ram && _IoDialog is not null)
            await _IoDialog.ShowAsync(datacenter, node);
    }

    /// <summary>
    ///     "Free the RAM" of a RAM point where no VM has room on another node: the existing tool opened on this node, for those who have the
    ///     Tools function on the datacenter; null otherwise (the "Migrate" action stays greyed out with its reason).
    /// </summary>
    private string? ReleaseRamLink(HealthFindingDto finding) =>
        !ReadOnly && HealthSolutionRules.ReleasesRamWhenStuck(finding.Check) && finding is { Subject: { Length: > 0 } node, Key: { } key }
        && _SectionOf.TryGetValue(key, out var dc) && _Access.HoldsOnDatacenter(Capabilities.Tools, dc)
            ? AppLinks.Tool(dc, ToolIds.RamReclaim, node)
            : null;

    private HealthReplicateDialog? _Replicate;
    private HealthMigrationDialog? _Migration;
    private HealthPbsMuteDialog? _PbsMute;

    /// <summary>Full diagnosis read by the window: the point's line takes its verb ("Why" when there is no action).</summary>
    private void OnDiagnosed((string Key, HealthFixDto Fix) read) => _Diagnoses[read.Key] = read.Fix;
    private NetworkAlignDialog? _NetworkAlign;

    private async Task SolveAsync(HealthFindingDto finding, HealthSolution solution)
    {
        if (finding.Key is not { } key || !_SectionOf.TryGetValue(key, out var dcId))
            return;
        switch (solution.Kind)
        {
            case HealthSolutionKind.ScriptUpdate:
                await ShowSshScriptAsync();
                break;
            case HealthSolutionKind.TokenRights when _TokenRights is not null:
                if (await ReadDatacenterAsync(dcId) is { } datacenter)
                    await _TokenRights.OpenAsync(datacenter);
                break;
            case HealthSolutionKind.BackupNow:
                if (HealthSolutionRules.VmIds(finding.Items.Select(i => i.Link)) is [var only] && _BackupNow is not null)
                    await _BackupNow.OpenAsync(dcId, only);
                else if (finding.InventoryLink is not null)
                    // Several VMs: the inventory, these VMs checked and the "Back up" panel open (existing bulk action, armed and audited).
                    _Navigation.NavigateTo(HealthSolutionRules.WithBackupPanel(finding.InventoryLink));
                break;
            case HealthSolutionKind.BackupAdd:
                await OpenBackupAddAsync(finding, dcId);
                break;
            case HealthSolutionKind.NetworkAlign when _NetworkAlign is not null:
                if (await ReadDatacenterAsync(dcId) is { } aligned)
                    await _NetworkAlign.ShowAsync(new DatacenterRef(aligned.Id, aligned.Name, aligned.Protection));
                break;
        }
    }

    /// <summary>"Add to a backup job": the point's VMs (those no scheduled backup takes yet) checked in the existing window.</summary>
    /// <summary>The datacenter of a point, read before opening its window; unreadable: the error is said (never a button that does
    /// nothing).</summary>
    private async Task<DatacenterDto?> ReadDatacenterAsync(string id)
    {
        var response = await _Api.GetDatacenterAsync(id);
        if (response.Data is null)
            _Toasts.ShowError(response.Error?.Message ?? T("Lecture impossible"), T("Santé"));
        return response.Data;
    }

    private async Task OpenBackupAddAsync(HealthFindingDto finding, string dcId)
    {
        var jobs = await _Api.GetBackupJobsAsync(dcId);
        if (!jobs.Success || jobs.Data is not { } read)
        {
            _Toasts.ShowError(jobs.Error?.Message ?? T("Lecture impossible"), T("Santé"));
            return;
        }

        var guests = new List<GuestSummary>();
        DatacenterRef? datacenter = null;
        foreach (var vmId in HealthSolutionRules.VmIds(finding.Items.Select(i => i.Link)))
        {
            if ((await _Api.GetGuestAsync(dcId, vmId)).Data is { } detail)
            {
                guests.Add(detail.Summary);
                datacenter ??= detail.Datacenter;
            }
        }

        // VMs deleted or out of reach: never a mute button.
        if (guests.Count == 0)
        {
            _Toasts.ShowError(T("Aucune VM de ce point n'est lisible (supprimée ou hors de portée)"), T("Santé"));
            return;
        }

        var offer = BackupCoverageRules.ToOffer(guests, read.Jobs, read.PbsNames, read.SkippedPrefixes);
        var candidates = BackupCoverageRules.Candidates(read.Jobs);
        if (datacenter is null || _BackupAdd is null)
            return;
        // VM already in a scheduled backup (the backup did not happen): "Back up now", the VM's window, targeted, with arming.
        if (offer.Count == 0 && guests.Count > 0 && _BackupNow is not null)
        {
            if (guests.Count == 1)
                await _BackupNow.OpenAsync(dcId, guests[0].VmId);
            else if (finding.InventoryLink is not null)
                _Navigation.NavigateTo(finding.InventoryLink);
            return;
        }

        if (offer.Count == 0 || candidates.Count == 0)
        {
            _Toasts.ShowWarning(T("Aucune sauvegarde programmée ne peut les accueillir : en créer une d'abord (Datacenter, onglet Sauvegardes)."));
            _Navigation.NavigateTo(AppLinks.Datacenter(dcId, "backups"));
            return;
        }

        _BackupDc = datacenter;
        StateHasChanged();
        await Task.Yield();
        await _BackupAdd.ShowAsync(candidates, offer);
    }

    private HealthIgnoreDialog? _IgnoreDialog;
    private UiAccess _Ui = UiAccess.Of(_ => false, null, false);

    /// <summary>Block (datacenter or PBS server) of each point of the last result: the right to ignore is checked on it.</summary>
    private IReadOnlyDictionary<string, string> _SectionOf = new Dictionary<string, string>();

    /// <summary>Ceph code of a "ceph.osd_nearfull" point (in uppercase, like Ceph), otherwise null.</summary>
    private static string? CephCleanupCheck(string? check) =>
        check is not null && check.StartsWith("ceph.", StringComparison.Ordinal) ? check[5..].ToUpperInvariant() : null;
    private IReadOnlyDictionary<string, EndpointKind> _KindOf = new Dictionary<string, EndpointKind>();

    /// <summary>Decisions whose re-enabling is in progress (button busy).</summary>
    private readonly HashSet<long> _Reactivating = [];

    [CascadingParameter]
    private Task<AuthenticationState>? _AuthenticationState { get; set; }

    /// <summary>Right to read the audit, and account of the person: without the right, another account's identifier is not shown.</summary>
    private bool _SeesAccounts;

    private string? _Me;

    private bool MayName(string? requestedBy) => HealthPageRules.MayName(_SeesAccounts, _Me, requestedBy);

    protected override async Task OnInitializedAsync()
    {
        ApplyQuery();
        await _Access.EnsureLoadedAsync();
        var principal = _AuthenticationState is null ? new System.Security.Claims.ClaimsPrincipal() : (await _AuthenticationState).User;
        _Ui = _Access.Ui(principal);
        // "View as": the name masking of the viewed person, not that of the admin.
        (_SeesAccounts, _Me) = HealthPageRules.Reader(_Ui, principal.Identity?.Name, _ViewAs.Name);
        _Hub.HealthUpdated += OnHealthUpdated;
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        _PriorityPoints = (int)await _Settings.GetIntegerAsync(HealthSettings.PriorityPoints);
        _VisibleItems = (int)await _Settings.GetIntegerAsync(HealthSettings.VisibleItems);
        _AiAvailable = (await _Api.GetAiStatusAsync()).Data?.Available == true;
        // Production datacenters: their points go first at equal severity.
        _Production = [.. ((await _Api.GetDatacentersAsync()).Data ?? []).Where(d => d.Protection == DatacenterProtection.Production).Select(d => d.Name)];
        await LoadAsync();
        if (_Ui.InAny(UserRoles.ManageSettings))
            _Passkeys = (await _Api.GetMyPasskeysAsync()).Data;
        await LoadClientsFactAsync();
    }

    /// <summary>For the invitation to arm production by passkey (administrators only).</summary>
    private PasskeysDto? _Passkeys;

    private HashSet<string> _Production = new(StringComparer.Ordinal);

    /// <summary>"Clients" line of the header: alerts of the visible clients and clients in incident; null without the Clients space or
    /// unreadable.</summary>
    private (int Alerts, int Incidents)? _ClientsFact;

    private async Task LoadClientsFactAsync()
    {
        if (!_Access.Has(Capabilities.ClientsView))
            return;
        if ((await _Api.GetAccueilClientsAsync()).Data is { } accueil)
            _ClientsFact = (ClientAlertsBoard.Build(accueil.Clients, accueil.CertificateWarningDays, 0, DateTimeOffset.UtcNow).Count,
                accueil.Clients.Count(c => ClientSupport.State(c) == ClientCheckLevel.Critical));
    }

    // "/health?dc=…" or "?view=list" link followed while the page is already open: the view and the block follow the address.
    protected override void OnParametersSet() => ApplyQuery();

    private void ApplyQuery()
    {
        if (_Query == (Dc, Vue, Gravite))
            return;
        _Query = (Dc, Vue, Gravite);
        _Dc = string.IsNullOrEmpty(Dc) ? null : Dc;
        _List = _Dc is not null || string.Equals(Vue, ListView, StringComparison.Ordinal);
        (_SeverityFilter, _AddressSeverity) = HealthOverview.AddressFilter(Gravite, _SeverityFilter, _AddressSeverity);
    }

    /// <summary>Severity filter set by the address ("?severity="): the next link without severity clears it, a filter changed by hand
    /// stays.</summary>
    private IReadOnlySet<HealthSeverity>? _AddressSeverity;

    /// <summary>Changes view (and block, in list); the address follows, without adding an entry to the browser history.</summary>
    private void Show(bool list, string? dc)
    {
        _List = list || dc is not null;
        _Dc = _List ? dc : null;
        _Query = (_Dc, _List && _Dc is null ? ListView : null, null);
        _Navigation.NavigateTo(_Dc is not null ? BlockLink(_Dc) : _List ? $"/health?view={ListView}" : "/health", replace: true);
    }

    /// <summary>Header counter: in list, only keeps this severity (or removes the filter); in summary, opens the filtered list.</summary>
    private void ShowOnly(HealthSeverity severity)
    {
        if (_List)
        {
            _SeverityFilter = HealthOverview.ShowOnly(_SeverityFilter, severity);
            return;
        }

        _SeverityFilter = new HashSet<HealthSeverity> { severity };
        Show(list: true, dc: null);
    }

    /// <summary>Reads the last result (no check rerun) and the history.</summary>
    private async Task LoadAsync()
    {
        var response = await _Api.GetHealthAsync();
        if (response.Success && response.Data is { } report)
        {
            await ShowReportAsync(report);
        }
        else
            _Error = response.Error;
        StateHasChanged();
    }

    /// <summary>A report read or redone replaces the previous one: lines collapsed, indexes and diagnoses redone, history read again.</summary>
    private async Task ShowReportAsync(HealthReportDto report)
    {
        (_Report, _Status, _Error) = (report, report.Status, null);
        _Expanded.Clear();
        _Explained.Clear();
        IndexSections(report);
        _Diagnoses.Clear();
        _ = DiagnoseRowsAsync(report);
        await LoadHistoryAsync();
    }

    private async Task LoadHistoryAsync()
    {
        var history = await _Api.GetHealthHistoryAsync();
        if (history.Success)
            _History = history.Data;
    }

    /// <summary>A send in progress: a second click is ignored.</summary>
    private bool _Sending;

    /// <summary>
    ///     Rerun (all, or one block): the API joins the run in progress and answers at the end; the progress arrives meanwhile through SignalR.
    ///     If the response takes longer than the client's timeout, the run continues and the page updates at the end.
    /// </summary>
    private async Task RefreshAsync(string? targetId)
    {
        if (_Sending)
            return;

        _Sending = true;
        try
        {
            var key = targetId ?? "*";
            if (!_Pending.Add(key))
                return;
            _Notice = null;
            StateHasChanged();
            var response = await _Api.RefreshHealthAsync(targetId);
            _Pending.Remove(key);
            if (response.Success && response.Data is { } report)
            {
                await ShowReportAsync(report);
            }
            else if (response.Error?.Code == ApiErrorCodes.TransportError && _Status?.Running == true)
                _Notice = T("La vérification continue sur le serveur : la page se mettra à jour toute seule à la fin.");
            else
                _Error = response.Error;
            StateHasChanged();
        }
        finally
        {
            _Sending = false;
        }
    }

    /// <summary>
    ///     Progress and end pushed by the API (including the checks started by others or by the scheduler). Reader of
    ///     some datacenters only: a simple signal, the state filtered for them is read again.
    /// </summary>
    private void OnHealthUpdated(HealthStatusDto pushed) => _ = InvokeAsync(async () =>
    {
        var status = pushed;
        // "View as": the pushed state is that of the admin connected to the hub; that of the viewed person is read again (totals).
        if (pushed.Scoped || _ViewAs.Target is not null)
        {
            var response = await _Api.GetHealthStatusAsync();
            if (!response.Success || response.Data is null)
                return;
            status = response.Data;
        }

        var finished = status.Current is null && ((status.LastFinishedAt is { } at && at != _Report?.Status.LastFinishedAt) || (_Report is not null && status.Revision != _Report.Status.Revision));
        _Status = status;
        if (finished)
        {
            _Notice = null;
            await LoadAsync();
        }
        else
            StateHasChanged();
    });

    /// <summary>Button busy: rerun requested here, or run in progress that covers this block (all: <paramref name="targetId" /> null).</summary>
    private bool Busy(string? targetId) => HealthPageRules.IsBusy(_Pending, _Status?.Current, targetId);

    /// <summary>VM targeted by the point (the only one among its items): the solution suggested by the AI can be applied to it.</summary>
    internal static AiSolutionTarget? HealthTarget(HealthFindingDto finding) =>
        AiSolutionRules.GuestOf(finding) is { } g ? AiSolutionRunner.ForGuest(g.DatacenterId, finding.DatacenterName, g.VmId, g.Name) : null;

    private void ToggleExplain(HealthFindingDto finding)
    {
        if (!_Explained.Remove(finding))
            _Explained[finding] = AiExplainRules.ForFinding(finding);
    }

    /// <summary>Points of the chosen block, otherwise of all blocks (already sorted by the API).</summary>
    private IEnumerable<HealthFindingDto> Scoped(HealthReportDto report) => HealthPageRules.Scoped(report, _Dc);

    private IEnumerable<string> ScopedSkipped(HealthReportDto report) => HealthPageRules.ScopedSkipped(report, _Dc);

    /// <summary>Families of the points of the chosen block, counted on the points kept by severity and search (not by families).</summary>
    private IReadOnlyList<SelectOption<string>> CategoryOptions(IReadOnlyList<HealthFindingDto> findings) =>
        SelectionRules.WithCounts(SelectionRules.FromValues(findings.Select(f => f.Category)), Filtered(findings, byCategory: false), f => [f.Category]);

    /// <summary>CSV of the points shown: "To handle first" then the filtered list (severity, family, search).</summary>
    private string BuildCsv()
    {
        if (_Report is not { } report)
            return "";
        var scoped = HealthPageRules.Searched(Scoped(report), _Search);
        var priorities = HealthOverview.Priorities(scoped, _PriorityPoints, f => f.DatacenterName is { } dcName && _Production.Contains(dcName));
        var rows = priorities.Concat(Filtered(HealthOverview.Rest(scoped, priorities))).ToList();
        return CsvExport.Build(rows,
        [
            new CsvColumn<HealthFindingDto>(T("Gravité"), f => Singular(f.Severity)),
            new CsvColumn<HealthFindingDto>(T("Famille"), f => f.Category),
            new CsvColumn<HealthFindingDto>(T("Point"), f => f.Title),
            new CsvColumn<HealthFindingDto>(T("Datacenter"), f => f.DatacenterName),
            new CsvColumn<HealthFindingDto>(T("Objet"), f => f.Subject),
            new CsvColumn<HealthFindingDto>(T("Client"), f => f.ClientName ?? f.ClientCode),
            new CsvColumn<HealthFindingDto>(T("Éléments"), f => ObjectList.Values(f.Items.Select(i => i.Label))),
            new CsvColumn<HealthFindingDto>(T("Détail"), f => f.Detail)
        ]);
    }

    private IEnumerable<HealthFindingDto> Filtered(IEnumerable<HealthFindingDto> findings, bool bySeverity = true, bool byCategory = true) => HealthOverview.Order(findings
        .Where(f => !bySeverity || SelectionRules.Matches(_SeverityFilter, f.Severity))
        .Where(f => !byCategory || SelectionRules.Matches(_Categories, f.Category))
        .Where(f => HealthPageRules.MatchesSearch(f, _Search)),
        f => f.DatacenterName is { } dcName && _Production.Contains(dcName));

    /// <summary>List limited to a block (shareable link, like those of the dashboard and of the Datacenters page).</summary>
    private static string BlockLink(string id) => HealthPageRules.BlockLink(id);

    private static string BlockTitle(HealthSectionDto section) => HealthPageRules.BlockTitle(section);

    private static string Css(HealthSeverity severity) => HealthPageRules.SeverityCss(severity);

    private static string Icon(HealthSeverity severity) => HealthPageRules.SeverityIcon(severity);

    private static string Plural(HealthSeverity severity) => HealthPageRules.SeverityPlural(severity);

    private static string Singular(HealthSeverity severity) => HealthPageRules.SeveritySingular(severity);

    private static string Number(double value) => HealthPageRules.Number(value);

    private readonly Dictionary<string, HealthFixDto> _Diagnoses = new(StringComparer.Ordinal);

    /// <summary>
    ///     Diagnosis of each point with a "Set up" button read in the background (three at a time, read-only): the line only displays the action
    ///     verb if the diagnosis offers a feasible one (<see cref="HealthSolutionRules.RowGestureOf" />). An unreadable diagnosis leaves the verb.
    /// </summary>
    private async Task DiagnoseRowsAsync(HealthReportDto report)
    {
        // Only for those who can act: outside "view as", the verb is not shown; "Rebalance" is read by those who have the tools function (its greying
        // says why).
        if (ReadOnly)
            return;
        var points = report.Sections.SelectMany(section => section.Findings.Select(finding => (section.Id, section.Kind, Finding: finding)))
            .Where(p => p.Finding is { Key: not null, Check: not null } && HealthSolutionRules.NeedsDiagnosis(p.Finding.Check, p.Finding.Items)
                && (CanFix || (CanFixPbs && p.Kind == HealthSectionKind.Pbs) || (HealthSolutionRules.IsRebalance(p.Finding.Check) && _Access.CanOnDatacenter(Capabilities.Tools, p.Id)))).ToList();
        // One call per block (same light diagnoses, read three at a time by the API), instead of one per point.
        await Task.WhenAll(points.GroupBy(p => p.Id, StringComparer.Ordinal).Select(async block =>
        {
            // Report replaced or page left: the block is no longer requested.
            if (_Disposed || !ReferenceEquals(_Report, report))
                return;
            var read = await _Api.GetHealthFixRowsAsync(block.Key);
            if (read is not { Success: true, Data: { } diagnoses } || !ReferenceEquals(_Report, report))
                return;
            await InvokeAsync(() =>
            {
                foreach (var point in block)
                    if (diagnoses.FirstOrDefault(d => d.Check == point.Finding.Check && string.Equals(d.Subject ?? "", point.Finding.Subject ?? "", StringComparison.Ordinal))
                        is { } diagnosis)
                        _Diagnoses[point.Finding.Key!] = diagnosis;
                StateHasChanged();
            });
        }));
    }

    private void IndexSections(HealthReportDto report) => (_SectionOf, _KindOf) = (HealthOverview.SectionsByKey(report), HealthOverview.KindsByKey(report));

    /// <summary>"Ignore…": a point with a stable key, the "Node maintenance" function on its block (the API checks again), outside "view
    /// as".</summary>
    private bool CanIgnore(HealthFindingDto finding) =>
        !ReadOnly && finding.Key is { } key && _Ui.InAny(UserRoles.IgnoreHealthAlerts) && _SectionOf.TryGetValue(key, out var section)
        && _Access.CanOnDatacenter(Capabilities.NodesMaintenance, section);

    /// <summary>"this kind of check everywhere" scope: administrators.</summary>
    private bool CanIgnoreEverywhere => !ReadOnly && _Ui.InAny(UserRoles.IgnoreHealthChecks);

    /// <summary>"Re-enable" a decision: same rights as to ignore ("everywhere": administrators).</summary>
    private bool CanReactivate(HealthDecisionDto decision) =>
        !ReadOnly && _Ui.InAny(UserRoles.IgnoreHealthAlerts)
                  && (decision.Scope == HealthIgnoreScope.Check
                      ? CanIgnoreEverywhere
                      : decision.SectionId is { } section && _Access.CanOnDatacenter(Capabilities.NodesMaintenance, section));

    private async Task ReactivateAsync(HealthDecisionDto decision)
    {
        if (_Sending)
            return;

        _Sending = true;
        try
        {
            if (!_Reactivating.Add(decision.Id))
                return;
            var response = await _Api.ReactivateHealthAlertAsync(decision.Id);
            _Reactivating.Remove(decision.Id);
            if (response.Success)
            {
                await LoadAsync();
            }
            else
            {
                _Toasts.ShowError(response.Error, T("Réactivation impossible."));
                StateHasChanged();
            }
        }
        finally
        {
            _Sending = false;
        }
    }

    private bool _Disposed;

    public void Dispose()
    {
        _Disposed = true;
        _Hub.HealthUpdated -= OnHealthUpdated;
    }
}
