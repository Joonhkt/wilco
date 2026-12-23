using Wilco.Services;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wilco.Shared.Components.SortableTable;
using static Entities.Services.InventoryFilterRules;

namespace Wilco.Pages.Vms;

/// <summary>VM inventory: address parameters, page life cycle and loading (list, Docker, overviews).</summary>
public sealed partial class VmInventory
{
    [CascadingParameter]
    private Task<AuthenticationState>? AuthState { get; set; }

    [SupplyParameterFromQuery(Name = "dc")]
    public string? InitialDatacenter { get; set; }

    /// <summary>"?dc=" by name ("?dc=labo") or id: the datacenter is found before any loading.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        InitialDatacenter = await _Routes.DatacenterQueryAsync(InitialDatacenter);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    [SupplyParameterFromQuery(Name = "status")]
    public string? InitialStatus { get; set; }

    /// <summary>A single node (links from the dashboard, the datacenter page, Health).</summary>
    [SupplyParameterFromQuery(Name = "node")]
    public string? InitialNode { get; set; }

    /// <summary>Default sorting through the address (CPU and RAM tiles of a node page): the hungriest first, over the period of the maxima.</summary>
    [SupplyParameterFromQuery(Name = "sort")]
    public string? InitialSort { get; set; }

    private const string DefaultSort = "Nom_2";

    /// <summary>CPU or RAM column opened by default by a node link, at the last of its sorts ("max 24 h").</summary>
    private string? DefaultSortTitle => InitialSort switch
    {
        AppLinks.SortCpu => "CPU",
        AppLinks.SortRam => "RAM",
        _ => null
    };

    private int DefaultSortMode => InitialSort is AppLinks.SortCpu or AppLinks.SortRam ? CpuModes.Count - 1 : 0;

    /// <summary>Comma-separated VMIDs (with "dc"): view restricted to these VMs, all ticked.</summary>
    [SupplyParameterFromQuery(Name = "ids")]
    public string? InitialIds { get; set; }

    /// <summary>Page the VMs of "?ids=" come from ("failles": up to date, waiting for a fix; otherwise Health), for the banner.</summary>
    [SupplyParameterFromQuery(Name = "from")]
    public string? InitialFrom { get; set; }

    /// <summary>Prepared link (with "dc"): selection and panel of the bulk bar ready (<see cref="InventoryPresetRules" />).</summary>
    [SupplyParameterFromQuery(Name = "preset")]
    public string? InitialPreset { get; set; }

    /// <summary>Search received through a link ("/inventory?q=web"): put into the field on arrival, editable afterwards.</summary>
    [SupplyParameterFromQuery(Name = "q")]
    public string? InitialSearch { get; set; }

    /// <summary>HA filter ("managed", "unmanaged") written into the address by the page: restored when going back.</summary>
    [SupplyParameterFromQuery(Name = "ha")]
    public string? InitialHa { get; set; }

    /// <summary>Selected VNets, written into the address by the page.</summary>
    [SupplyParameterFromQuery(Name = "vnet")]
    public string? InitialVnets { get; set; }

    /// <summary>Selected pools, written into the address by the page.</summary>
    [SupplyParameterFromQuery(Name = "pool")]
    public string? InitialPools { get; set; }

    /// <summary>Selected system families, written into the address by the page.</summary>
    [SupplyParameterFromQuery(Name = "os")]
    public string? InitialOses { get; set; }

    /// <summary>Selected tags, written into the address by the page.</summary>
    [SupplyParameterFromQuery(Name = "tag")]
    public string? InitialTags { get; set; }

    /// <summary>Type pill ("vm", "lxc", "docker"), written into the address by the page.</summary>
    [SupplyParameterFromQuery(Name = "type")]
    public string? InitialKind { get; set; }

    /// <summary>Chosen view ("hote", "cote", "panneau", combinable with "-"), written into the address by the page like the filters.</summary>
    [SupplyParameterFromQuery(Name = "view")]
    public string? InitialView { get; set; }

    // Last address written by the page (filters and search): never rewritten twice.
    private string? _WrittenAddress;

    // Search of the address already put into the field: the same link does not undo a search edited since.
    private string? _AppliedSearch;

    protected override void OnInitialized()
    {
        // Links from other pages: "?status=stopped", "?node=pve-01" (several comma-separated values accepted).
        _Statuses = SelectionRules.ParseList(InitialStatus);
        _Nodes = SelectionRules.ParseList(InitialNode);
        _Types = InventoryLinkRules.TypesOf(InitialKind);
        ApplySearchFromAddress();
        (_AppliedDatacenter, _AppliedNode) = (NullIfEmpty(InitialDatacenter), NullIfEmpty(InitialNode));
        var ids = (InitialIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0).ToHashSet();
        if (ids.Count > 0)
        {
            _IdFilter = ids;
            _PreselectPending = true;
        }

        _Grouping = new TableGrouping<GuestSummary>
        {
            IsActive = () => Grouped,
            // "Deleted" group last in its datacenter (stable sort: the order of the nodes stays).
            Build = items => InventoryViewRules.Groups(items, IsAll, g => g.DatacenterId, g => g.Node, DatacenterName, DatacenterOrder)
                .OrderBy(g => DatacenterRank(g.Items[0].DatacenterId)).ThenBy(g => IsDeletedRow(g.Items[0]))
                .Select(g => new TableGroup<GuestSummary>(g.Key, g.Label, g.Items))
                .ToList(),
            IsCollapsed = node => _CollapsedNodes.Contains(node),
            Toggle = node =>
            {
                if (!_CollapsedNodes.Remove(node))
                    _CollapsedNodes.Add(node);
                StateHasChanged();
            }
        };
        _Hub.InventoryChanged += OnInventoryChanged;
        _Hub.JobUpdated += OnJobUpdated;
        _Restore = _Return.TakeRestore();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        QueueProtectionRead();
        await FollowBackupDefaultsAsync();

        // Scroll position kept on the click that opened the VM page (inventoryScroll.js): restored once the list is displayed.
        if (_ScrollPending && !_Loading && _DetailsRead)
        {
            _ScrollPending = false;
            await _Js.TryVoidAsync("inventoryScroll.restore");
        }

        // "Create" on "All": the window of the chosen datacenter, once rendered for it (the inventory stays on "All").
        if (_CreateOn is { } createOn && _NewVmDialog?.Datacenter.Id == createOn)
        {
            _CreateOn = null;
            await _NewVmDialog.ShowAsync();
        }

        // "New VM…" requested by a link (?new=1, node proposed by ?node=): opened once the link's datacenter is displayed.
        if (_NewVmPending && _Loaded)
            await FollowNewVmLinkAsync();
        else if (!firstRender)
            SyncAddress();

        if (!firstRender)
        {
            return;
        }

        if (AuthState is not null)
        {
            var user = (await AuthState).User;
            (_CanPower, _CanMigrate, _CanDelete) = (Can(user, UserRoles.PowerVm), Can(user, UserRoles.MigrateVm), Can(user, UserRoles.DeleteVm) && !_Access.IsViewingAs);
            _CanConsole = Can(user, UserRoles.ConsoleVm);
            _CanBackup = Can(user, UserRoles.BackupVm);
        }

        // Rights read before following a "New VM…" link (without the function, the request is dropped).
        await _Access.EnsureLoadedAsync();
        _PendingMax = (int)await _Settings.GetIntegerAsync(Entities.Settings.ConfigAttenteSettings.TooltipMax);
        _RestartedHours = (int)await _Settings.GetIntegerAsync(Entities.Settings.InventaireSettings.RestartedHours);
        // CPU / RAM indicator: shape chosen in Settings › Interface, RAM thresholds from Health.
        var publicValues = await _Settings.GetValuesAsync();
        _MeterShape = MeterShapes.Effective(publicValues?.GetValueOrDefault(Entities.Settings.InterfaceSettings.InventoryMeterShape.Key));
        _MeterThresholds = ResourceMeterRules.Thresholds(publicValues);
        // List read while the browser returns its preferences (one round trip instead of four before the reading).
        var track = _Js.TryVoidAsync("inventoryScroll.track");
        // The last chosen datacenter is remembered per browser; a link (?dc=) prevails, then the state kept when returning from a VM page.
        var rememberedTask = string.IsNullOrEmpty(InitialDatacenter) ? _Js.InvokeAsync<string?>("uiPrefs.get", DatacenterPreference).AsTask() : Task.FromResult<string?>(null);
        var viewTask = _Js.InvokeAsync<string?>("uiPrefs.get", ViewPreference).AsTask();
        // Type boxes kept from one visit to another; a link (?type=) prevails.
        var typesTask = string.IsNullOrEmpty(InitialKind) ? _Js.InvokeAsync<string?>("uiPrefs.get", TypesPreference).AsTask() : null;
        await Task.WhenAll(track, rememberedTask, viewTask, typesTask ?? Task.CompletedTask);
        var remembered = await rememberedTask;
        _View = InventoryViewRules.StartView(InitialView, await viewTask);
        if (typesTask is not null)
            _Types = InventoryTypes.Parse(await typesTask);
        await LoadAsync();
        await SelectDatacenterAsync(InventoryViewRules.StartTab(_Restore?.DatacenterId, InitialDatacenter, remembered, [.. _Datacenters.Select(d => d.Datacenter.Id)]),
            remember: false);
        if (_Restore is { } restore && restore.DatacenterId == _DatacenterId)
        {
            (_Search, _Types, _Statuses, _HaStates, _Nodes, _Pools, _Oses, _Tags, _Vnets) =
                (restore.Search, restore.Types, restore.Statuses, restore.HaStates, restore.Nodes, restore.Pools, restore.Oses, restore.Tags, restore.Vnets);
            _CollapsedNodes.Clear();
            _CollapsedNodes.UnionWith(restore.CollapsedNodes);
            _CollapsedDocker.Clear();
            _CollapsedDocker.UnionWith(restore.CollapsedDocker);
            _ScrollPending = true;
            _RefreshKey++;
            StateHasChanged();
        }

        _Restore = null;
        // Link received during loading: applied now; one more render to follow "New VM…".
        _Loaded = true;
        await ApplyAddressAsync();
        StateHasChanged();
    }

    // Link received by the already open page (right-click menu: "Inventory", "Node VMs", "New VM…"): Blazor keeps the same
    // instance, the address is read again here.
    protected override async Task OnParametersSetAsync()
    {
        TakeNewVmLink();
        if (ApplySearchFromAddress())
            _RefreshKey++;
        // Prerender: nothing to read again, the page loads once interactive.
        if (_Loaded && RendererInfo.IsInteractive)
            await ApplyAddressAsync();
    }

    /// <summary>
    ///     Displayed filters and search written into the address, without a history entry: going back or reloading
    ///     gives the same list. What the page writes is noted as already applied, so as not to read it back as a link (a search being
    ///     typed would otherwise have its spaces cut). Nothing during a prepared link or a view limited to some VMs (?preset=, ?ids=).
    /// </summary>
    private void SyncAddress()
    {
        if (!_Loaded || string.IsNullOrEmpty(_DatacenterId) || _IdFilter is not null || !string.IsNullOrEmpty(InitialPreset))
            return;
        // Datacenter by its name in the address ("?dc=labo"); read again, it gives back the identifier (SetParametersAsync).
        var query = InventoryLinkRules.Query(RouteNames.Datacenter(_DatacenterId), _Search, _Types, _Statuses, _HaStates, _Nodes, _Tags, _Vnets, _Pools, _Oses,
            InventoryViewRules.PreferenceOf(_View));
        var target = _Navigation.GetUriWithQueryParameters(query);
        if (target == _Navigation.Uri || target == _WrittenAddress)
            return;
        _WrittenAddress = target;
        _AppliedSearch = query["q"] as string;
        (_AppliedDatacenter, _AppliedNode) = (_DatacenterId, query["node"] as string);
        _Navigation.NavigateTo(target, replace: true);
    }

    /// <summary>New search from a link (?q=): put into the field; true if the field changed.</summary>
    private bool ApplySearchFromAddress()
    {
        var term = InventoryLinkRules.SearchToApply(InitialSearch, _AppliedSearch);
        _AppliedSearch = NullIfEmpty(InitialSearch);
        if (term is null)
            return false;
        _Search = term;
        return true;
    }

    /// <summary>
    ///     Datacenter (?dc=) and node (?node=) of a link received once the page is loaded: the link's tab, then its node (never on a
    ///     datacenter other than the link's); a ?node= removed by the page (filter edited) changes nothing.
    /// </summary>
    private async Task ApplyAddressAsync()
    {
        var datacenterId = InventoryLinkRules.SwitchTo(InitialDatacenter, _AppliedDatacenter, _DatacenterId,
            _Datacenters.Select(d => d.Datacenter.Id));
        var node = InventoryLinkRules.NodeToApply(InitialNode, _AppliedNode);
        (_AppliedDatacenter, _AppliedNode) = (NullIfEmpty(InitialDatacenter), NullIfEmpty(InitialNode));
        if (datacenterId is not null)
            await SelectDatacenterAsync(datacenterId, remember: false, fromAddress: true);
        else if (node is not null && (string.IsNullOrEmpty(InitialDatacenter) || InitialDatacenter == _DatacenterId))
        {
            _Nodes = SelectionRules.ParseList(node);
            _RefreshKey++;
        }

        await ApplyPresetAsync();
    }

    /// <summary>
    ///     Prepared link (?preset=, with ?dc=) received once the page is loaded: ticked VMs (view limited to them) or HA filter, panel of the
    ///     bulk bar open, banner; applied once, and only on the tab of the link's datacenter.
    /// </summary>
    private async Task ApplyPresetAsync()
    {
        var preset = NullIfEmpty(InitialPreset);
        if (preset == _AppliedPreset)
            return;
        _AppliedPreset = preset;
        if (preset is null || IsAll || string.IsNullOrEmpty(_DatacenterId) || (!string.IsNullOrEmpty(InitialDatacenter) && InitialDatacenter != _DatacenterId))
            return;

        var datacenterId = _DatacenterId;
        DatacenterBackupsDto? backups = null;
        if (InventoryPresetRules.NeedsBackups(preset))
        {
            var response = await _Api.GetDatacenterBackupsAsync(datacenterId);
            backups = response.Success ? response.Data : new DatacenterBackupsDto { Error = response.Error?.Message ?? Messages.Error_Network_Connection };
        }

        var nightHours = (int)await _Settings.GetIntegerAsync(Entities.Settings.FicheDatacenterSettings.BackupNightHours);
        var maxAgeDays = (int)await _Settings.GetIntegerAsync(Entities.Settings.HealthSettings.BackupMaxAgeDays);
        // Tab changed during the reading: the link is dropped.
        if (datacenterId != _DatacenterId
            || InventoryPresetRules.Resolve(preset, [.. _Guests.Where(g => g.DatacenterId == datacenterId)], backups, DateTimeOffset.UtcNow, nightHours, maxAgeDays)
                is not { } resolved)
            return;

        _PresetBanner = resolved.Banner;
        // Health link "?ids=…&preset=backup": the VMs of the link stay ticked, the panel opens on them (back up in two clicks).
        if (resolved.VmIds is not null || _IdFilter is null)
        {
            _Selected.Clear();
            _SelectedDocker.Clear();
        }

        if (resolved.VmIds is { Count: > 0 } ids)
        {
            _IdFilter = [.. ids];
            _Selected.UnionWith(ids.Select(id => (datacenterId, id)));
        }

        if (resolved.UnderHa is { } underHa)
            _HaStates = new HashSet<string> { underHa ? HaManaged : HaUnmanaged };
        if (resolved.HaAction is { } action)
            _HaAction = action;
        _Panel = resolved.Panel == InventoryPresetPanel.Backup ? BulkPanel.Backup : BulkPanel.Ha;
        if (_Panel == BulkPanel.Backup)
            await LoadBackupDefaultsAsync(datacenterId);
        else
            ShowHaCandidatesOnly();
        _RefreshKey++;
        StateHasChanged();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private Task LoadAsync() => LoadAsync(false);

    /// <summary>Last reading checked in the background, without waiting for Proxmox; <paramref name="refresh" /> (Refresh) reads each datacenter again.</summary>
    private async Task LoadAsync(bool refresh)
    {
        var generation = ++_LoadGeneration;
        _RefreshPending |= refresh;
        (_Loading, _Refreshing) = (true, refresh);
        StateHasChanged();
        var response = await _Api.GetDashboardAsync(refresh: refresh);
        if (generation != _LoadGeneration)
            return;
        if (response.Success && response.Data is not null)
        {
            _ReadAt = response.Data.ReadAt;
            _Guests = response.Data.Guests;
            _Datacenters = response.Data.Datacenters;
            _Error = null;
            var known = _Guests.Select(Key).ToHashSet();
            _Selected.RemoveWhere(key => !known.Contains(key));
            // Large inventory: the list shows as soon as the VMs are read; IPs, services, node load and HA complete it as they arrive.
            // Datacenter not chosen yet (first opening): SelectDatacenterAsync displays the list then reads the rest.
            if (!string.IsNullOrEmpty(_DatacenterId))
            {
                _RefreshKey++;
                StateHasChanged();
                await Task.Yield();
                await LoadOverviewAsync();
            }

            _RefreshKey++;
        }
        else
            _Error = response.Error;

        (_Loading, _Refreshing) = (false, false);
        StateHasChanged();
        if (response.Success && !refresh && _RefreshPending)
        {
            // Refresh discarded by this more recent reading (taken from the cache): the requested re-reading is done again.
            _ = InvokeAsync(() => LoadAsync(true));
            return;
        }

        _RefreshPending &= !refresh;
        // Docker containers next, without delaying the VM list; VMs kept after a relocation too.
        if (response.Success)
        {
            _ = InvokeAsync(() => LoadDockerAsync(refresh));
            _ = InvokeAsync(LoadRelocatedAsync);
            _ = InvokeAsync(() => LoadDeletedAsync(refresh));
        }
    }

    /// <summary>
    ///     Docker containers of the connected hosts, after the VM list: the last reading of each host (read again over SSH on
    ///     <paramref name="refresh" />, "Refresh"), a few at a time ("Docker: hosts read at a time" parameter); an unreadable
    ///     host has no containers. Only the last reading counts.
    /// </summary>
    private async Task LoadDockerAsync(bool refresh)
    {
        var generation = ++_DockerGeneration;
        var response = await _Api.GetDockerAsync();
        if (generation != _DockerGeneration || response.Data is not { } overview)
            return;
        _DockerHosts = overview.Hosts;
        using var gate = new SemaphoreSlim((int)Math.Max(1, await _Settings.GetIntegerAsync(Entities.Settings.DockerSettings.Parallel)));
        var reads = await Task.WhenAll(overview.Hosts.Select(async host =>
        {
            await gate.WaitAsync();
            try
            {
                return (Host: host, Read: (await _Api.ReadDockerHostAsync(host.DatacenterId, host.VmId, refresh)).Data);
            }
            finally
            {
                gate.Release();
            }
        }));
        if (generation != _DockerGeneration)
            return;
        _DockerReads.Clear();
        foreach (var (host, read) in reads)
        {
            if (read is { Error: null })
                _DockerReads[DockerViewRules.HostKey(host)] = read;
        }

        ApplyDockerReads();
    }

    /// <summary>Docker rows of the kept readings; the ticked containers that no longer exist are unticked.</summary>
    private void ApplyDockerReads()
    {
        _DockerRows = [.. _DockerHosts.SelectMany(h => _DockerReads.TryGetValue(DockerViewRules.HostKey(h), out var read)
            ? read.Containers.Select(c => new DockerRow(h, c, read.Stacks.FirstOrDefault(s => s.Name == c.Stack)))
            : [])];
        _DockerByVm = InventoryDockerRules.ByVm(_DockerRows);
        var known = _DockerRows.Select(DockerViewRules.RowKey).ToHashSet(StringComparer.Ordinal);
        _SelectedDocker.RemoveWhere(key => !known.Contains(key));
        _RefreshKey++;
        StateHasChanged();
    }

    /// <summary>End of a Docker action: its host is read again (like the Docker page).</summary>
    private void OnJobUpdated(JobDto job)
    {
        // VM deletion finished: the list is read again (the deleted VMs disappear).
        if (job is { Tool: ToolIds.GuestDelete, IsFinished: true })
        {
            _ = InvokeAsync(async () =>
            {
                _RefreshKey++;
                await LoadAsync();
            });
            return;
        }

        if (job.Tool != ToolIds.Docker || !job.IsFinished || _DockerHosts.FirstOrDefault(h => job.Origin == DockerRules.HostUrl(h.DatacenterId, h.VmId)) is not { } host)
            return;
        _ = InvokeAsync(async () =>
        {
            var response = await _Api.ReadDockerHostAsync(host.DatacenterId, host.VmId);
            if (response.Data is { Error: null } read)
                _DockerReads[DockerViewRules.HostKey(host)] = read;
            ApplyDockerReads();
        });
    }

    /// <summary>
    ///     Addresses and services of the VMs (last reading of the Network report and of the services, no reading while typing), then overview
    ///     (node load, HA, storages): of the tab, or of each reachable datacenter in "All". Each completes the list on
    ///     arrival; a reading overtaken by a more recent one (other tab) is not applied.
    /// </summary>
    private async Task LoadOverviewAsync()
    {
        var version = ++_DetailsVersion;
        List<string> datacenterIds = IsAll ? [.. _Datacenters.Where(d => d.Reachable).Select(d => d.Datacenter.Id)] : [_DatacenterId];
        var reads = datacenterIds.Select(async id =>
        {
            var ips = _Api.GetGuestIpsAsync(id);
            var vnets = _Api.GetGuestVnetsAsync(id);
            var services = _Api.GetDatacenterServicesAsync(id);
            var agents = _Api.GetGuestAgentGapsAsync(id);
            // Evacuated: reading of the whole datacenter only, otherwise refused and traced at each opening.
            var evacuated = _Access.ReadsWholeDatacenter(id)
                ? _Api.GetEvacuatedGuestsAsync(id)
                : Task.FromResult(ApiResponse<IReadOnlyList<EvacuatedGuestDto>>.Ok([]));
            return (Id: id, Ips: (await ips).Data ?? [], Vnets: (await vnets).Data ?? [], Services: (await services).Data?.Guests ?? [],
                Agents: (await agents).Data ?? [], Evacuated: (await evacuated).Data ?? []);
        }).ToList();
        var overviews = datacenterIds.Select(async id => (Id: id, Response: await _Api.GetDatacenterOverviewAsync(id))).ToList();

        var read = await Task.WhenAll(reads);
        if (version != _DetailsVersion)
            return;
        _GuestIps = read.SelectMany(r => r.Ips.Select(g => (Key: (r.Id, g.VmId), g.Ips))).ToDictionary(x => x.Key, x => x.Ips);
        _GuestVnets = read.SelectMany(r => r.Vnets.Select(g => (Key: (r.Id, g.VmId), g.Vnets))).ToDictionary(x => x.Key, x => x.Vnets);
        _GuestMacs = read.SelectMany(r => r.Vnets.Select(g => (Key: (r.Id, g.VmId), g.Macs))).ToDictionary(x => x.Key, x => x.Macs);
        _GuestAgentGaps = read.SelectMany(r => r.Agents.Select(g => (Key: (r.Id, g.VmId), g.Gap))).ToDictionary(x => x.Key, x => x.Gap);
        _Evacuated = read.SelectMany(r => r.Evacuated.Select(e => (Key: (r.Id, e.VmId), Note: e))).ToDictionary(x => x.Key, x => x.Note);
        _GuestServices = read.SelectMany(r => r.Services.Select(g => (Key: (r.Id, g.VmId), Services: g))).ToDictionary(x => x.Key, x => x.Services);
        _RefreshKey++;
        StateHasChanged();

        // Overview unavailable (datacenter unreachable): the list stays displayed, without node load nor HA.
        var overviewRead = await Task.WhenAll(overviews);
        if (version != _DetailsVersion)
            return;
        foreach (var (id, response) in overviewRead)
        {
            if (response is { Success: true, Data: { } data })
                _Overviews[id] = data;
            else
                _Overviews.Remove(id);
        }

        _DetailsRead = true;
    }

    /// <param name="datacenterId">Datacenter to display.</param>
    /// <param name="remember">Keep it for this browser (tab chosen by hand).</param>
    /// <param name="fromAddress">Link received by the open page (?dc=): its node (?node=), or none.</param>
    private async Task SelectDatacenterAsync(string datacenterId, bool remember = true, bool fromAddress = false)
    {
        if (datacenterId != _DatacenterId)
        {
            // First datacenter displayed (page loading): the node filter coming from the address (?node=) targets the link's datacenter, or
            // the kept one when the link gives none; it is only dropped on tab change, or if the link's datacenter no longer exists.
            var keepAddressFilter = string.IsNullOrEmpty(_DatacenterId) && (string.IsNullOrEmpty(InitialDatacenter) || InitialDatacenter == datacenterId);
            // Tab other than the link's: ?dc= and ?node= leave the address (in one go), a following link does not bring back the old tab.
            var leave = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (!fromAddress && !string.IsNullOrEmpty(InitialDatacenter) && InitialDatacenter != datacenterId)
                leave[DatacenterParameter] = null;
            _DatacenterId = datacenterId;
            _Selected.Clear();
            _SelectedDocker.Clear();
            _Panel = BulkPanel.None;
            _PresetBanner = null;
            // Nodes, pools, tags, VNets and HA belong to a datacenter; type and status stay. First display: those of the address (going back).
            _HaStates = keepAddressFilter ? SelectionRules.ParseList(InitialHa) : new HashSet<string>();
            _Pools = keepAddressFilter ? InventoryLinkRules.ListOf(InitialPools) : new HashSet<string>();
            _Oses = keepAddressFilter ? InventoryLinkRules.ListOf(InitialOses) : new HashSet<string>();
            _Tags = keepAddressFilter ? InventoryLinkRules.ListOf(InitialTags) : new HashSet<string>();
            _Vnets = keepAddressFilter ? InventoryLinkRules.ListOf(InitialVnets) : new HashSet<string>();
            if (fromAddress)
            {
                _IdFilter = null;
                _Nodes = SelectionRules.ParseList(InitialNode);
            }
            else if (!_PreselectPending && !keepAddressFilter)
            {
                _IdFilter = null;
                _Nodes = new HashSet<string>();
                if (!string.IsNullOrEmpty(InitialNode))
                    leave[NodeParameter] = null;
            }

            if (leave.Count > 0)
                _Navigation.NavigateTo(_Navigation.GetUriWithQueryParameters(leave), replace: true);
        }

        if (remember)
            await _Js.TryVoidAsync("uiPrefs.set", DatacenterPreference, datacenterId);
        if (string.IsNullOrEmpty(datacenterId))
            return;

        if (_PreselectPending)
        {
            _PreselectPending = false;
            // "All": nothing is ticked by default there (the VMIDs of the link target one datacenter, they repeat from one datacenter to another).
            if (!IsAll)
                _Selected.UnionWith(Filtered.Select(Key));
        }

        // The datacenter's list first, rendered before any reading; IPs, services, load and HA next.
        _RefreshKey++;
        StateHasChanged();
        await Task.Yield();
        await LoadOverviewAsync();
        _RefreshKey++;
        StateHasChanged();
        if (!IsAll)
            _ = InvokeAsync(() => LoadDeletedAsync(false, true));
    }
}
