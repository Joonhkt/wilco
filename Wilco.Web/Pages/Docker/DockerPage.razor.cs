using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components.SortableTable;
using static Entities.Localization.Text;

namespace Wilco.Pages.Docker;

/// <summary>Docker page: containers of all hosts, Stacks, Containers and By host views, bulk actions (the markup stays in
/// DockerPage.razor).</summary>
public sealed partial class DockerPage
{
    private const string Running = "running";
    private const string Stopped = "stopped";
    private const string ViewPreference = "docker-view";
    private const string HostStacksPreference = "docker-host-stacks";
    private const string NoStack = "";

    /// <summary>Sorts of the Image column: name, then oldest or newest version first.</summary>
    private static readonly IReadOnlyList<TableSortMode<DockerRow>> ImageModes =
    [
        new("nom A→Z", r => r.Container.Image, false, "bi-sort-alpha-down"),
        new("image la plus ancienne en premier", r => DockerViewRules.ImageDateKey(r.Container.ImageCreatedAt, false), false, "bi-calendar-event"),
        new("image la plus récente en premier", r => DockerViewRules.ImageDateKey(r.Container.ImageCreatedAt, true), true, "bi-calendar-check")
    ];

    /// <summary>Start, Stop, Restart: tint of the inventory buttons; Restart moves into "⋯" on a phone.</summary>
    // Color of each button: ActionTones.Of(DockerAction), the same as VMs.
    private static readonly (DockerAction Action, bool Wide)[] _PowerActions =
        [(DockerAction.Start, false), (DockerAction.Stop, false), (DockerAction.Restart, true)];

    // View choice with their small icon, like the Inventory filters; icons only when space is short.
    private static readonly (string View, string Label, string Title, string Icon)[] _Views =
    [
        (DockerViewRules.ByStack, "Piles", "Les piles d'abord, leurs conteneurs dépliés dessous", DockerRules.StackIcon),
        ("", "Conteneurs", "Les conteneurs seuls, leur hôte sous le nom", DockerRules.ContainerIcon),
        (DockerViewRules.ByHost, "Par hôte", "Les conteneurs sous leur VM, avec sa charge", "bi-display")
    ];

    private static readonly IReadOnlyList<(string, string)> _Commands =
    [
        ("docker ps -a", "Conteneurs de l'hôte, en marche ou arrêtés."),
        ("docker stats --no-stream", "CPU et RAM des conteneurs en marche (colonnes CPU, RAM)."),
        ("docker compose ls -a", "Piles Compose de l'hôte."),
        ("docker start|stop|restart|kill <conteneur>", "Actions groupées : un job par hôte, une étape par conteneur coché."),
        ("docker compose pull <service> && docker compose up -d <service>", "Mettre à jour un conteneur d'une pile.")
    ];

    private DockerOverviewDto? _Overview;
    private readonly Dictionary<string, DockerHostReadDto> _Reads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ReadSeq = new(StringComparer.Ordinal);
    private ErrorDetail? _Error;
    private DateTimeOffset? _ReadAt;
    private int _Reading;
    private int _Generation;
    private int _RefreshKey;
    private bool _Busy;
    private DockerAction? _Split;
    private bool _AllCandidates;
    private string _DatacenterId = InventoryViewRules.All;
    private string _View = "";
    private bool _HostStacks;
    private string _Search = "";
    private IReadOnlySet<string> _States = new HashSet<string>();
    private IReadOnlySet<string> _Hosts = new HashSet<string>();
    private IReadOnlySet<string> _StackNames = new HashSet<string>();
    private IReadOnlySet<string> _Images = new HashSet<string>();
    private readonly HashSet<string> _Selected = new(StringComparer.Ordinal);
    private readonly HashSet<string> _Collapsed = new(StringComparer.Ordinal);

    /// <summary>Stacks unfolded by the person (remembered in their browser, collapsed by default); failed stacks collapsed during the
    /// session.</summary>
    private readonly HashSet<string> _Opened = new(StringComparer.Ordinal);
    private readonly HashSet<string> _FoldedFailed = new(StringComparer.Ordinal);
    private const string OpenedPreference = "docker-open-stacks";
    private TableGrouping<DockerRow> _Grouping = null!;
    private SortableTable<DockerRow>? _Table;
    private DockerConnectDialog? _Connect;
    private DockerConsoleWindow? _Console;
    private DockerCopyDialog? _Copy;

    /// <summary>Datacenters of the tabs, with their protection (copy window).</summary>
    private IReadOnlyList<DatacenterRef> TabRefs => DockerDatacenterRules.Tabs(_Overview?.Datacenters ?? [], _Overview?.Hosts ?? []);

    private bool CanConnect => !_Access.IsViewingAs && _Access.Has(Capabilities.VmConfig);

    /// <summary>Line checkboxes and actions: with a function that acts (Power or Configuration); read-only otherwise.</summary>
    private bool CanAct => CanPower || CanConfigure;

    /// <summary>Container of an unreadable host, shown from its last successful reading: greyed out, without checkbox or action.</summary>
    private bool IsStale(DockerRow row) => DockerDatacenterRules.IsStale(ReadOf(row.Host));

    /// <summary>VMs where Docker was seen, not connected yet, of the tab's datacenter.</summary>
    private List<DockerCandidateDto> TabCandidates => [.. (_Overview?.Candidates ?? []).Where(c => IsAll || c.DatacenterId == _DatacenterId)];

    /// <summary>Datacenter of the open tab (or the only one), null on "All".</summary>
    private string? TabDatacenter => DockerPageRules.TabDatacenter([.. Datacenters.Select(d => d.Id)], _DatacenterId, IsAll);

    private string? TabName => TabDatacenter is { } id ? Datacenters.FirstOrDefault(d => d.Id == id).Name : null;

    /// <summary>Empty screen: "New Docker-ready VM" targets the tab's datacenter.</summary>
    private string? EmptyDatacenter => TabDatacenter;

    private NewStackDialog? _NewStack;
    private IReadOnlyList<DatacenterDto> _DatacenterDtos = [];

    /// <summary>Datacenter of the open tab (or the only one) for its arming; none on "All".</summary>
    private DatacenterDto? ArmingDatacenter => TabDatacenter is { } id ? _DatacenterDtos.FirstOrDefault(d => d.Id == id) : null;

    /// <summary>Datacenter of a new stack: that of the open tab (or the only one), based on its connected hosts.</summary>
    private DatacenterRef? NewStackDatacenter =>
        (Datacenters.Count == 1 ? Datacenters[0].Id : IsAll ? null : _DatacenterId) is { } id
        && _Overview?.Hosts.FirstOrDefault(h => h.DatacenterId == id && h.State == DockerHostState.Connected) is { } host
            ? new DatacenterRef(host.DatacenterId, host.DatacenterName, host.Protection)
            : null;

    /// <summary>Why "New stack" is greyed out (hover tooltip): All tab, or no connected Docker host in the datacenter.</summary>
    private string? NewStackWhy => NewStackDatacenter is not null ? null
        : IsAll && Datacenters.Count > 1 ? T("Choisir un datacenter")
        : T("Aucun hôte Docker connecté dans ce datacenter");

    /// <summary>"installed on 12/10/2026 · version of 03/10/2026"; an absent date: its part omitted.</summary>
    private static string ImageDates(DockerContainerDto c) => DockerPageRules.JoinDates(
        c.CreatedAt is { } created ? T("installée le {0:d}", created.ToLocalTime()) : null,
        c.ImageCreatedAt is { } built ? T("version du {0:d}", built.ToLocalTime()) : null);

    private static string ImageDatesTitle(DockerContainerDto c) => DockerPageRules.JoinDates(
        c.CreatedAt is { } created ? T("installée le {0:g}", created.ToLocalTime()) : null,
        c.ImageCreatedAt is { } built ? T("version du {0:g}", built.ToLocalTime()) : null);

    /// <summary>Name of a host, with its datacenter (or VMID) when another host has the same one (All tab).</summary>
    private string HostName(DockerHostDto host) => DockerViewRules.HostLabel(host, _Overview?.Hosts ?? []);

    private bool CanPower => !_Access.IsViewingAs && _Access.Has(Capabilities.VmPower);

    private bool CanConfigure => !_Access.IsViewingAs && _Access.Has(Capabilities.VmConfig);

    private bool CanConsole => _Access.Has(Capabilities.VmConsole);

    /// <summary>Terminal (docker exec) and stacks (create, copy, edit): root in the guest, "VM command".</summary>
    private bool CanCommand => !_Access.IsViewingAs && _Access.Has(Capabilities.VmCommand);

    // Actions of a line: the function on the line's host (its VM, pool or datacenter), not "held somewhere".
    private bool CanPowerOn(DockerHostDto host) => CanPower && _Access.HoldsOnGuest(Capabilities.VmPower, host.DatacenterId, host.VmId, host.Pool);

    private bool CanConfigureOn(DockerHostDto host) => CanConfigure && _Access.HoldsOnGuest(Capabilities.VmConfig, host.DatacenterId, host.VmId, host.Pool);

    private bool CanConsoleOn(DockerHostDto host) => CanConsole && _Access.HoldsOnGuest(Capabilities.VmConsole, host.DatacenterId, host.VmId, host.Pool);

    private bool CanCommandOn(DockerHostDto host) => CanCommand && _Access.HoldsOnGuest(Capabilities.VmCommand, host.DatacenterId, host.VmId, host.Pool);

    private bool CanConnectOn(DockerHostDto host) => CanConnect && _Access.HoldsOnGuest(Capabilities.VmConfig, host.DatacenterId, host.VmId, host.Pool);

    private bool CanActOn(DockerHostDto host) => CanPowerOn(host) || CanConfigureOn(host);

    private static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);

    private static string HostUrl(DockerHostDto host) => DockerRules.HostUrl(host.DatacenterId, host.VmId);

    /// <summary>Forced variant under the chevron of Stop and Restart; null for Start.</summary>
    private static DockerAction? Forced(DockerAction action) => DockerPageRules.Forced(action);

    private static string CandidateStacks(DockerCandidateDto candidate) => DockerPageRules.CandidateStacks(candidate);

    private void GoStack(DockerHostDto host, string stack, string? tab) => _Navigation.NavigateTo(DockerRules.StackUrl(host.DatacenterId, host.VmId, stack, tab));

    private async Task SplitAsync(DockerAction action)
    {
        _Split = null;
        await BulkAsync(action);
    }

    private DockerHostReadDto? ReadOf(DockerHostDto host) => _Reads.GetValueOrDefault(DockerViewRules.HostKey(host));

    /// <summary>Tabs: each datacenter of the scope, with or without Docker, by name.</summary>
    private IReadOnlyList<(string Id, string Name)> Datacenters =>
        [.. DockerDatacenterRules.Tabs(_Overview?.Datacenters ?? [], _Overview?.Hosts ?? []).Select(d => (d.Id, d.Name))];

    private bool IsAll => DockerPageRules.IsAll(_DatacenterId, InventoryViewRules.All, Datacenters.Count);

    private IEnumerable<(DockerHostDto Host, DockerHostReadDto Read)> Failed =>
        (_Overview?.Hosts ?? []).Where(InTabHost).Select(h => (h, ReadOf(h))).Where(x => DockerDatacenterRules.IsFailure(x.Item2)).Select(x => (x.h, x.Item2!));

    /// <summary>Hosts whose VM is stopped: stated "VM stopped" with "Start", never "failed".</summary>
    private IEnumerable<DockerHostDto> StoppedHosts => (_Overview?.Hosts ?? []).Where(InTabHost).Where(h => ReadOf(h) is { Stopped: true });

    private bool _StartBusy;

    /// <summary>"Start" the host VM: the same confirmation and arming as the VM page; the reading then resumes.</summary>
    private async Task StartHostAsync(DockerHostDto host)
    {
        _StartBusy = true;
        try
        {
            var guest = new GuestSummary
            {
                DatacenterId = host.DatacenterId, DatacenterName = host.DatacenterName, VmId = host.VmId, Type = host.GuestType, Name = host.VmName,
                Node = host.Node, Status = GuestStatuses.Stopped
            };
            var datacenter = new DatacenterRef(host.DatacenterId, host.DatacenterName, host.Protection);
            if (await Wilco.Pages.Vms.VmDetail.RunPowerAsync(_Runner, _Api, datacenter, guest, PowerAction.Start) is not null)
                await ReadAsync(host, _Generation, true);
        }
        finally
        {
            _StartBusy = false;
        }
    }

    private bool InTabHost(DockerHostDto host) => IsAll || host.DatacenterId == _DatacenterId;

    /// <summary>Containers of all read hosts, with their stack.</summary>
    private IEnumerable<DockerRow> Rows =>
        (_Overview?.Hosts ?? []).SelectMany(h => DockerDatacenterRules.Shown(ReadOf(h)) is { } read
            ? read.Containers.Select(c => new DockerRow(h, c, read.Stacks.FirstOrDefault(s => s.Name == c.Stack)))
            : []);

    private IEnumerable<DockerRow> InTab
    {
        get
        {
            // "All" read once per pass: IsAll recounts the tabs (datacenters and hosts), not to be redone for each container.
            var all = IsAll;
            return Rows.Where(r => all || r.Host.DatacenterId == _DatacenterId);
        }
    }

    // Stacks read from each host, those without containers included: the same count as the host page.
    private int StackCount => (_Overview?.Hosts ?? []).Where(InTabHost)
        .Sum(h => DockerDatacenterRules.Shown(ReadOf(h)) is { } read ? DockerPageRules.StackCount(read) : 0);

    private List<DockerRow> Filtered => Apply().ToList();

    /// <summary>Containers kept by the search and the filters, except <paramref name="except" /> (counters of that filter).</summary>
    private IEnumerable<DockerRow> Apply(string? except = null) => InTab
        .Where(r => DockerRules.Matches(r.Container, $"{r.Host.VmName} {r.Host.DatacenterName}", _Search))
        .Where(r => except == nameof(_States) || SelectionRules.Matches(_States, r.Container.IsRunning ? Running : Stopped))
        .Where(r => except == nameof(_Hosts) || SelectionRules.Matches(_Hosts, DockerViewRules.HostKey(r.Host)))
        .Where(r => except == nameof(_StackNames) || SelectionRules.Matches(_StackNames, r.Container.Stack ?? NoStack))
        .Where(r => except == nameof(_Images) || SelectionRules.Matches(_Images, r.Container.Image))
        .Where(r => !_OnlyUpdates || IsUpdatable(r));

    private bool _Checking;
    private bool _OnlyUpdates;
    private int _CheckFailed;

    private bool IsUpdatable(DockerRow row) => row.Container.Stack is { } stack && ReadOf(row.Host)?.UpdatableStacks.Contains(stack) == true;

    private int UpdatableStackCount => (_Overview?.Hosts ?? []).Where(InTabHost).Sum(h => ReadOf(h) is { Error: null } read ? read.UpdatableStacks.Count : 0);

    private void ToggleOnlyUpdates()
    {
        _OnlyUpdates = !_OnlyUpdates;
        _RefreshKey++;
    }

    /// <summary>Looks for the updates of each read host (a few at a time); a host without a response keeps its reading and is counted.</summary>
    private async Task CheckUpdatesAsync()
    {
        _Checking = true;
        _CheckFailed = 0;
        var generation = _Generation;
        try
        {
            using var gate = new SemaphoreSlim((int)Math.Max(1, await _Settings.GetIntegerAsync(Entities.Settings.DockerSettings.Parallel)));
            var hosts = (_Overview?.Hosts ?? []).Where(InTabHost).Where(h => ReadOf(h) is { Error: null }).ToList();
            await Task.WhenAll(hosts.Select(async host =>
            {
                await gate.WaitAsync();
                try
                {
                    var response = await _Api.CheckDockerUpdatesAsync(host.DatacenterId, host.VmId);
                    if (generation != _Generation)
                        return;
                    if (response.Data is { Error: null } read)
                        _Reads[DockerViewRules.HostKey(host)] = read;
                    else
                        _CheckFailed++;
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        finally
        {
            _Checking = false;
            _RefreshKey++;
            await InvokeAsync(StateHasChanged);
        }

        // The result is always stated: without an update, the button un-greyed without showing anything.
        if (_CheckFailed > 0)
            _Toasts.ShowWarning(T("Recherche finie : {0} sans réponse", Words.N(_CheckFailed, T("hôte"), T("hôtes"))));
        else if (InTab.Count(IsUpdatable) is var found and > 0)
            _Toasts.ShowSuccess(T("Recherche finie : {0}", Words.N(found, T("conteneur à mettre à jour"), T("conteneurs à mettre à jour"))));
        else
            _Toasts.ShowInfo(T("Recherche finie : tout est à jour"));
    }

    private IReadOnlyList<SelectOption<string>> StateOptions => SelectionRules.WithCounts(
        [new SelectOption<string>(Running, T("En marche")), new SelectOption<string>(Stopped, T("Arrêtés"))], Apply(nameof(_States)),
        r => [r.Container.IsRunning ? Running : Stopped]);

    private IReadOnlyList<SelectOption<string>> HostOptions => SelectionRules.WithCounts(
        [.. (_Overview?.Hosts ?? []).Where(InTabHost).Select(h => new SelectOption<string>(DockerViewRules.HostKey(h), h.VmName) { Hint = h.DatacenterName })],
        Apply(nameof(_Hosts)), r => [DockerViewRules.HostKey(r.Host)]);

    private IReadOnlyList<SelectOption<string>> StackOptions => SelectionRules.WithCounts(
        [.. DockerPageRules.StackNames(InTab.Select(r => r.Container.Stack), NoStack).Select(s => new SelectOption<string>(s, s.Length == 0 ? T("Hors pile") : s))],
        Apply(nameof(_StackNames)), r => [r.Container.Stack ?? NoStack]);

    private IReadOnlyList<SelectOption<string>> ImageOptions => SelectionRules.WithCounts(
        SelectionRules.FromValues(InTab.Select(r => r.Container.Image)), Apply(nameof(_Images)), r => [r.Container.Image]);

    /// <summary>A filter or a search in progress: otherwise the empty list says "No container.".</summary>
    private bool HasFilters => !string.IsNullOrWhiteSpace(_Search) || _States.Count > 0 || _Hosts.Count > 0 || _StackNames.Count > 0 || _Images.Count > 0;

    private List<DockerRow> SelectedRows => InTab.Where(r => _Selected.Contains(DockerViewRules.RowKey(r))).ToList();

    /// <summary>Checked container that the displayed list shows (search, filters); otherwise it is "hidden", the bar and the window say
    /// so.</summary>
    private Func<DockerRow, bool> IsShown
    {
        get
        {
            var shown = Filtered.Select(DockerViewRules.RowKey).ToHashSet(StringComparer.Ordinal);
            return r => shown.Contains(DockerViewRules.RowKey(r));
        }
    }

    private bool AllSelected
    {
        get
        {
            var filtered = Selectable(Filtered).ToList();
            return filtered.Count > 0 && filtered.All(r => _Selected.Contains(DockerViewRules.RowKey(r)));
        }
    }

    private List<string> GroupKeys => [.. Groups(Filtered).Select(g => g.Key)];

    private IReadOnlyList<DockerRowGroup> Groups(IEnumerable<DockerRow> rows) =>
        _View == DockerViewRules.ByHost
            ? _HostStacks ? DockerViewRules.GroupByHostAndStack(rows, EmptyStacks, ByImageDate) : DockerViewRules.GroupByHost(rows)
            : DockerViewRules.GroupByStack(rows, EmptyStacks, ByImageDate);

    /// <summary>"Oldest / newest version" sort of the Image column in progress: the stacks follow this sort instead of staying by name.</summary>
    private bool ByImageDate => _View != DockerViewRules.ByStack && _Table?.SortModeOf("Image") is > 0;

    /// <summary>Groups of the last split, by key: a group header reads its host and stack there (an empty stack has no line).</summary>
    private Dictionary<string, DockerRowGroup> _GroupInfo = new(StringComparer.Ordinal);

    /// <summary>
    ///     Stacks without containers of the tab's hosts (otherwise the list counts one less than the host page), according to the search
    ///     and filters: neither "Running" nor an image keeps them.
    /// </summary>
    private IEnumerable<(DockerHostDto Host, DockerStackDto Stack)> EmptyStacks =>
        DockerPageRules.HidesEmptyStacks(_States, Stopped, _Images)
            ? []
            : (_Overview?.Hosts ?? []).Where(InTabHost)
                .Where(h => SelectionRules.Matches(_Hosts, DockerViewRules.HostKey(h)))
                .SelectMany(h => DockerDatacenterRules.Shown(ReadOf(h)) is { } read ? DockerViewRules.EmptyStacks(h, read) : [])
                .Where(e => SelectionRules.Matches(_StackNames, e.Stack.Name))
                .Where(e => string.IsNullOrWhiteSpace(_Search)
                            || $"{e.Stack.Name} {e.Host.VmName} {e.Host.DatacenterName}".Contains(_Search.Trim(), StringComparison.CurrentCultureIgnoreCase));

    private static string? BulkTitle(DockerAction action, IReadOnlyList<DockerRow> selected) =>
        selected.Count > 0 && !DockerViewRules.IsAllowed(action, selected) ? T("Impossible dans l'état des conteneurs cochés")
        : action == DockerAction.Update ? DockerRules.UpdateTitle : null;

    /// <summary>"⋯" menu of a phone: what the bar does not show there, according to the rights.</summary>
    private List<DockerAction> MenuActions => DockerPageRules.MenuActions(CanPower, CanConfigure);

    private static string MenuLabel(DockerAction action) => action == DockerAction.Remove ? T("Supprimer") : DockerRules.ActionLabel(action);

    private string RowCss(DockerRow row) =>
        DockerPageRules.RowCss(IsStale(row), _Selected.Contains(DockerViewRules.RowKey(row)), _View, row.Container.Stack is not null);

    /// <summary>Checkable lines: not those of an unreadable host, nor of a host where the person cannot act (the API would refuse each
    /// task).</summary>
    private IEnumerable<DockerRow> Selectable(IEnumerable<DockerRow> rows) => rows.Where(r => !IsStale(r) && CanActOn(r.Host));

    private string BuildCsv() => _Table?.BuildCsv() ?? "";

    protected override async Task OnInitializedAsync()
    {
        _Hub.JobUpdated += OnJobUpdated;
        // Back from a stack or host page ("‹ Docker"): the list comes back with its filters.
        if (_Return.TakeRestore() is { } saved)
            (_DatacenterId, _Search, _States, _Hosts, _StackNames, _Images) = (saved.DatacenterId, saved.Search, saved.States, saved.Hosts, saved.StackNames, saved.Images);
        _Grouping = new TableGrouping<DockerRow>
        {
            IsActive = () => _View.Length > 0,
            Build = items =>
            {
                var groups = Groups(items);
                _GroupInfo = groups.ToDictionary(g => g.Key, StringComparer.Ordinal);
                return groups.Select(g => new TableGroup<DockerRow>(g.Key, g.Label, g.Items)).ToList();
            },
            IsCollapsed = key => _View == DockerViewRules.ByStack && _GroupInfo.TryGetValue(key, out var group)
                ? !DockerViewRules.IsOpen(group, _Opened, _FoldedFailed, Searching, IsFailedPile(group))
                : _Collapsed.Contains(key),
            Toggle = key =>
            {
                if (_View == DockerViewRules.ByStack && _GroupInfo.TryGetValue(key, out var group))
                {
                    DockerViewRules.ToggleStack(group, _Opened, _FoldedFailed, Searching, IsFailedPile(group));
                    _ = SaveOpenedAsync();
                }
                else
                    DockerViewRules.ToggleGroup(_GroupInfo.Values, key, _Collapsed);
                StateHasChanged();
            }
        };
        if (_Navigation.Uri.Contains("view=stacks", StringComparison.Ordinal))
            _View = DockerViewRules.ByStack;
        if (RendererInfo.IsInteractive)
        {
            if (_View.Length == 0)
            {
                // Stacks first: the by-stack view as long as the person has not chosen another one.
                var remembered = await _Js.InvokeAsync<string?>("uiPrefs.get", ViewPreference);
                _View = DockerPageRules.InitialView(remembered);
                _HostStacks = await _Js.InvokeAsync<string?>("uiPrefs.get", HostStacksPreference) == "1";
            }

            await LoadOpenedAsync();

            await LoadAsync(false);
        }
    }

    /// <summary>
    ///     Hosts first (displayed at once), then each host: its last background reading on opening, read again over SSH on
    ///     <paramref name="refresh" /> ("Read again"), a few at a time (setting "Docker: hosts read at a time").
    /// </summary>
    private async Task LoadAsync(bool refresh)
    {
        var generation = ++_Generation;
        var response = await _Api.GetDockerAsync();
        // A more recent loading started during the wait: only its response counts.
        if (generation != _Generation)
            return;
        _Error = response.Error;
        if (response.Data is not { } overview)
            return;
        _Overview = overview;
        // The old list stays displayed until each host responds (only disappeared hosts are removed).
        var known = overview.Hosts.Select(DockerViewRules.HostKey).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _Reads.Keys.Where(k => !known.Contains(k)).ToList())
            _Reads.Remove(gone);
        _RefreshKey++;
        _DatacenterDtos = (await _Api.GetDatacentersAsync()).Data ?? _DatacenterDtos;
        StateHasChanged();

        using var gate = new SemaphoreSlim((int)Math.Max(1, await _Settings.GetIntegerAsync(Entities.Settings.DockerSettings.Parallel)));
        await Task.WhenAll(overview.Hosts.Select(async host =>
        {
            await gate.WaitAsync();
            try
            {
                await ReadAsync(host, generation, refresh);
            }
            finally
            {
                gate.Release();
            }
        }));
        // Time of the oldest reading shown (background reading).
        _ReadAt = _Reads.Values.Where(r => r.Error is null).Select(r => r.ReadAt).DefaultIfEmpty(DateTimeOffset.UtcNow).Min();
    }

    private async Task ReadAsync(DockerHostDto host, int generation, bool refresh)
    {
        _Reading++;
        try
        {
            var key = DockerViewRules.HostKey(host);
            var started = _ReadSeq[key] = _ReadSeq.GetValueOrDefault(key) + 1;
            var response = await _Api.ReadDockerHostAsync(host.DatacenterId, host.VmId, refresh);
            // A more recent reading of this host (end of a stack job) started: this older response does not replace it.
            if (generation != _Generation || DockerViewRules.IsStaleRead(started, _ReadSeq[key]))
                return;
            _Reads[DockerViewRules.HostKey(host)] = response.Data ?? new DockerHostReadDto
            {
                DatacenterId = host.DatacenterId, VmId = host.VmId, Error = response.Error?.Message ?? "?"
            };
            _RefreshKey++;
        }
        finally
        {
            _Reading--;
            await InvokeAsync(StateHasChanged);
        }
    }

    private void SelectDatacenter(string id)
    {
        _DatacenterId = id;
        _Selected.Clear();
        _RefreshKey++;
    }

    private async Task SetViewAsync(string view)
    {
        // No Image sort exists in the Stacks view: its stale key would still sort the lines, without a header to cancel it.
        if (_Table is { } table && DockerViewRules.ResetsSortOnView(view, table.SortModeOf("Image")))
            table.ResetSort();
        _View = view;
        _RefreshKey++;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", ViewPreference, view);
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: no more browser to serve.
        }
    }

    private async Task ToggleHostStacksAsync()
    {
        _HostStacks = !_HostStacks;
        _RefreshKey++;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", HostStacksPreference, _HostStacks ? "1" : "0");
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: no more browser to serve.
        }
    }

    private void ShowAll()
    {
        _States = new HashSet<string>();
        _RefreshKey++;
    }

    private void ToggleState(string state)
    {
        _States = InventoryFigures.ToggleOnly(_States, state);
        _RefreshKey++;
    }

    private bool Searching => !string.IsNullOrWhiteSpace(_Search);

    private bool AnyOpened => Groups(Filtered).Any(g => DockerViewRules.IsPile(g) && _Opened.Contains(g.Key));

    private bool IsMultiHost => InTab.Select(r => DockerViewRules.HostKey(r.Host)).Distinct(StringComparer.Ordinal).Count() > 1;

    private static string PileWidth(double fraction) => DockerPageRules.PileWidth(fraction);

    /// <summary>Failed stack (all its containers, not only those the search leaves visible): unfolded by default.</summary>
    private bool IsFailedPile(DockerRowGroup group)
    {
        var stack = group.Stack?.Name ?? (group.Items.Count > 0 ? group.Items[0].Container.Stack : null);
        return stack is not null && DockerViewRules.StackState(InTab
            .Where(r => DockerViewRules.HostKey(r.Host) == DockerViewRules.HostKey(group.Host) && r.Container.Stack == stack)
            .Select(r => r.Container).ToList()).Tone == "error";
    }

    private async Task LoadOpenedAsync()
    {
        try
        {
            var saved = await _Js.InvokeAsync<string?>("uiPrefs.get", OpenedPreference);
            if (!string.IsNullOrEmpty(saved) && System.Text.Json.JsonSerializer.Deserialize<string[]>(saved) is { } keys)
                _Opened.UnionWith(keys);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or JSException or InvalidOperationException)
        {
            // Unreadable preference or storage unavailable: all stacks stay collapsed.
        }
    }

    private async Task SaveOpenedAsync()
    {
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", OpenedPreference, System.Text.Json.JsonSerializer.Serialize(_Opened.Order(StringComparer.Ordinal)));
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or JSDisconnectedException)
        {
            // Storage unavailable: the choice holds for this visit only.
        }
    }

    private void CollapseAll(bool collapse)
    {
        if (_View == DockerViewRules.ByStack)
        {
            DockerViewRules.SetAllOpen(Groups(Filtered), !collapse, _Opened, _FoldedFailed);
            _RefreshKey++;
            _ = SaveOpenedAsync();
            return;
        }

        if (collapse)
            _Collapsed.UnionWith(GroupKeys);
        else
            _Collapsed.Clear();
        _RefreshKey++;
    }

    private void Toggle(DockerRow row)
    {
        var key = DockerViewRules.RowKey(row);
        if (!_Selected.Remove(key))
            _Selected.Add(key);
        _RefreshKey++;
    }

    private void ToggleAll()
    {
        if (AllSelected)
            _Selected.Clear();
        else
            _Selected.UnionWith(Selectable(Filtered).Select(DockerViewRules.RowKey));
        _RefreshKey++;
    }

    private bool GroupSelected(TableGroup<DockerRow> group) =>
        Selectable(group.Items).Any() && Selectable(group.Items).All(r => _Selected.Contains(DockerViewRules.RowKey(r)));

    private void ToggleGroup(TableGroup<DockerRow> group)
    {
        if (GroupSelected(group))
            _Selected.ExceptWith(group.Items.Select(DockerViewRules.RowKey));
        else
            _Selected.UnionWith(Selectable(group.Items).Select(DockerViewRules.RowKey));
        _RefreshKey++;
    }

    private void ClearSelection()
    {
        _Selected.Clear();
        _RefreshKey++;
    }

    /// <summary>Bulk action: one window (targets per host VM, arming), one job per container; the selection is cleared if a job started.</summary>
    private async Task BulkAsync(DockerAction action)
    {
        _Busy = true;
        try
        {
            if (await _Docker.RunBulkAsync(SelectedRows, action, IsShown) > 0)
                _Selected.Clear();
        }
        finally
        {
            _Busy = false;
            _RefreshKey++;
        }
    }

    /// <summary>Action of the round "…" of a line: the confirmation of a single container.</summary>
    /// <summary>Right-click on a container: the same menu as its buttons, action colors included.</summary>
    private void ShowRowMenu(DockerRow row, MouseEventArgs mouse)
    {
        var c = row.Container;
        var href = c.Stack is { } stackName ? DockerRules.StackUrl(row.Host.DatacenterId, row.Host.VmId, stackName) : null;
        var menu = DockerViewRules.ContainerMenu(c, row.Stack, href, CanConsoleOn(row.Host), CanPowerOn(row.Host) && !_Busy, CanConfigureOn(row.Host) && !_Busy, CanCommandOn(row.Host));
        if (menu.Items.Count > 0)
            _Menu.ShowSelection(mouse, menu, item => RunRowMenuAsync(row, item));
    }

    private async Task RunRowMenuAsync(DockerRow row, ContextMenuItem item)
    {
        var name = row.Container.Name;
        switch (item.Command)
        {
            case DockerViewRules.MenuLogs:
                await _Console!.OpenAsync(row.Host, DockerTargetKind.Container, name, false);
                break;
            case DockerViewRules.MenuTerminal:
                await _Console!.OpenAsync(row.Host, DockerTargetKind.Container, name, true);
                break;
            case DockerViewRules.MenuStart:
                await RowAsync(row, DockerAction.Start);
                break;
            case DockerViewRules.MenuStop:
                await RowAsync(row, DockerAction.Stop);
                break;
            case DockerViewRules.MenuRestart:
                await RowAsync(row, DockerAction.Restart);
                break;
            case DockerViewRules.MenuUpdate:
                await RowAsync(row, DockerAction.Update);
                break;
            case DockerViewRules.MenuRemove:
                await RowAsync(row, DockerAction.Remove);
                break;
        }
    }

    private async Task RowAsync(DockerRow row, DockerAction action)
    {
        if (await _Docker.RunAsync(row.Host, DockerTargetKind.Container, row.Container.Name, action) is { } job)
            await OnStarted(job);
    }

    private async Task ConnectAsync(DockerCandidateDto candidate)
    {
        if (_Connect is not null && _Overview is { } overview)
            await _Connect.OpenAsync(null, candidate.DatacenterId, candidate.DatacenterName, candidate.Protection, candidate.VmId, candidate.VmName, candidate.Address,
                overview.StacksDir);
    }

    private static Task OnStarted(JobDto job) => Task.CompletedTask;

    /// <summary>End of a Docker action: the host of the page that started it is read again.</summary>
    private void OnJobUpdated(JobDto job)
    {
        if (_Overview is null)
            return;
        var host = _Overview.Hosts.FirstOrDefault(h => DockerViewRules.RereadsHost(job, HostUrl(h)));
        if (host is not null)
            _ = InvokeAsync(() => ReadAsync(host, _Generation, true));
    }

    public void Dispose()
    {
        _Hub.JobUpdated -= OnJobUpdated;
        _Return.Save(new DockerListSnapshot(_DatacenterId, _Search, _States, _Hosts, _StackNames, _Images));
    }
}
