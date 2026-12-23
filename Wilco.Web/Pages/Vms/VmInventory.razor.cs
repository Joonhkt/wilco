using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Guests;
using Wilco.Shared.Components.Proxmox;
using Wilco.Shared.Components.SortableTable;
using static Entities.Localization.Text;
using static Entities.Services.InventoryFilterRules;

namespace Wilco.Pages.Vms;

/// <summary>VM inventory: page state, loading and actions (the markup stays in VmInventory.razor).</summary>
public sealed partial class VmInventory
{
    private const string DatacenterPreference = "inventory-datacenter";
    private const string ViewPreference = "inventory-view";
    private const string TypesPreference = "inventory-types";

    // Address parameters of the filters coming from a link (dashboard, datacenter page, Health), and keys of the filters for their counters.
    private const string DatacenterParameter = "dc";
    private const string StatusParameter = "status";
    private const string NodeParameter = "node";
    private const string TypeKey = "type";
    private const string StatusKey = "status";
    private const string HaKey = "ha";
    private const string NodeKey = "node";
    private const string TagKey = "tag";
    private const string VnetKey = "vnet";
    private const string PoolKey = "pool";
    private const string OsKey = "os";

    /// <summary>Type pills, with the type icon (that of the table rows): VM, Templates, LXC and Docker.</summary>
    // Order: VM, Templates, LXC, Docker, all ticked by default.
    private static (InventoryType Kind, string Label, string? Icon)[] _Kinds =>
        [(InventoryType.Vm, "VM", "bi-display"), (InventoryType.Templates, T("Modèles"), "bi-files"), (InventoryType.Lxc, "LXC", "bi-box"), (InventoryType.Docker, T("Docker"), "bi-boxes")];

    private static readonly IReadOnlySet<string> _AnyStatus = new HashSet<string>();

    private static IReadOnlyList<SelectOption<BackupMode>> _BackupModes =>
    [
        new(BackupMode.Snapshot, T("Snapshot (à chaud)")), new(BackupMode.Suspend, T("Suspend")), new(BackupMode.Stop, T("Stop (VM arrêtée pendant la copie)"))
    ];

    private static IReadOnlyList<(string, string)> _Commands =>
    [
        ("pvesh get /cluster/resources --type vm", T("Toutes les VM et tous les conteneurs du cluster, quel que soit leur nœud.")),
        ("qm start|shutdown|reboot|stop <vmid>", T("Actions groupées : lancées VM par VM, quelques-unes à la fois.")),
        ("qm migrate <vmid> <nœud> --online", T("Migration groupée : une migration par VM, chacune vérifiée d'abord.")),
        ("vzdump <vmid> --storage <stockage> --mode snapshot", T("Sauvegarde groupée : une tâche vzdump par VM.")),
        ("ha-manager status", T("État HA : quorum, maître, agent local (LRM) de chaque nœud, ressources.")),
        ("ha-manager add vm:<vmid> --state started", T("Mise sous HA groupée : une ressource HA par VM (ct:<vmid> pour un conteneur)."))
    ];

    /// <summary>Roles that give at least one bulk action (life cycle, migration, backup).</summary>

    private static bool Can(System.Security.Claims.ClaimsPrincipal user, string roleSet) => UserRoles.AnyOf(user, roleSet);

    private enum BulkPanel
    {
        None,
        Backup,
        Ha
    }

    /// <summary>Putting under HA and removals from HA offered, with their effect (under the choices and in the confirmation).</summary>
    private static (BulkHaAction Action, string Label, string Hint)[] HaActions =>
    [
        (BulkHaAction.Add, Messages.Ui_BulkHa_Add, Messages.Ui_BulkHa_AddHint),
        (BulkHaAction.Remove, Messages.Ui_BulkHa_Remove, Messages.Ui_BulkHa_RemoveHint),
        (BulkHaAction.Ignored, Messages.Ui_BulkHa_Ignored, Messages.Ui_BulkHa_IgnoredHint),
        (BulkHaAction.Disabled, Messages.Ui_BulkHa_Disabled, Messages.Ui_BulkHa_DisabledHint)
    ];

    private BulkHaAction _HaAction = BulkHaAction.Remove;

    /// <summary>VM targeted by the chosen HA action: outside HA (never a template) to put it under HA, under HA to remove it.</summary>
    private static bool HaEligible(GuestSummary g, bool adding) => InventoryBulkRules.HaEligible(g, adding);

    /// <summary>"⋯" menu: opens the HA panel on the chosen action.</summary>
    /// <summary>Armed or disarmed from the header: the datacenter view keeps the new state.</summary>
    private void OnArmingChanged(ArmingStatusDto status)
    {
        if (OverviewOf(_DatacenterId) is { } overview)
            _Overviews[_DatacenterId] = overview with { Datacenter = overview.Datacenter with { Arming = status } };
    }

    private void OpenHaPanel(BulkHaAction action)
    {
        _Panel = BulkPanel.Ha;
        _HaAction = action;
        ShowHaCandidatesOnly();
    }

    /// <summary>
    ///     HA: neither template (Proxmox refuses them) nor Docker container (outside Proxmox) in the list nor in the selection; the
    ///     person's choice of types is not saved for all that.
    /// </summary>
    private void ShowHaCandidatesOnly()
    {
        _Types = new InventoryTypes(Templates: false, Vm: true, Lxc: true, Docker: false);
        _SelectedDocker.Clear();
        var templates = _Guests.Where(g => g.IsTemplate).Select(g => (g.DatacenterId, g.VmId)).ToHashSet();
        _Selected.RemoveWhere(templates.Contains);
    }

    // Prepared link (?preset=, datacenter page) already applied, and its sentence (null: no banner).
    private string? _AppliedPreset;
    private string? _PresetBanner;

    private IReadOnlyList<GuestSummary> _Guests = [];
    private IReadOnlyList<DatacenterHealth> _Datacenters = [];
    // Overviews (node load, HA, storages) per datacenter: the tab's one, or that of each reachable datacenter in "All".
    private readonly Dictionary<string, DatacenterOverviewDto> _Overviews = [];
    private string _DatacenterId = "";

    // Details (IPs, services, overviews) read after the list: scroll position restored afterwards; only the last reading counts.
    private bool _DetailsRead;
    private int _DetailsVersion;

    /// <summary>Overview of the tab (HA tile, node filter); none in "All".</summary>
    private DatacenterOverviewDto? _Overview => IsAll ? null : OverviewOf(_DatacenterId);

    private DatacenterOverviewDto? OverviewOf(string datacenterId) => _Overviews.GetValueOrDefault(datacenterId);

    /// <summary>Proxmox interface of the VM's datacenter (↗ link of the row), null if it has none.</summary>
    private string? ApiUrlOf(GuestSummary g) => OverviewOf(g.DatacenterId)?.Datacenter is { } shown && WebLinks.HasUi(shown) ? WebLinks.Ui(shown) : null;

    // "By host" view chosen (kept by the browser); the "VM" view, without hosts, is the default one. In "All", the groups
    // are named "Datacenter › node".
    /// <summary>Chosen view: list, by node, or one of the two trial views where the page opens inside the page.</summary>
    private InventoryView _View;

    /// <summary>VM whose page is open inside the page ("Side by side" and "Panel" views).</summary>
    private (string DatacenterId, int VmId)? _Opened;

    /// <summary>A row click has just opened a page: the click bubbling up to the list ("Panel") does not close it.</summary>
    private bool _RowOpened;

    private bool OpensInPage => InventoryViewRules.OpensSheetInPage(_View);
    private bool IsAll => _DatacenterId == InventoryViewRules.All;

    // Counter of a datacenter tab (null: "All"): VMs and LXCs (templates according to the filter), plus Docker containers.
    private int TabCount(string? datacenterId) =>
        _Guests.Count(g => (datacenterId is null || g.DatacenterId == datacenterId) && (_Types.Templates || !g.IsTemplate))
        + _DockerRows.Count(r => datacenterId is null || r.Host.DatacenterId == datacenterId);

    // Tabs of the datacenter bar, in the order of the bar.
    private IReadOnlyList<DatacenterTabItem> DcItems =>
        [.. _Datacenters.Select(dc => new DatacenterTabItem(dc.Datacenter.Id, dc.Datacenter.Name, dc.Color, TabCount(dc.Datacenter.Id),
            dc.Reachable ? null : dc.Slow ? T("Lent, non lu") : T("Injoignable")))];
    private bool Grouped => _View.HasFlag(InventoryView.ByHost);

    /// <summary>
    ///     List empty because a displayed datacenter does not answer (Proxmox down, slow): say so, rather than "Nothing matches the filters".
    ///     Null: no displayed datacenter is down, or the list has rows (those of a datacenter that answers).
    /// </summary>
    private string? UnreachableNotice
    {
        get
        {
            if (_Guests.Count > 0 || _DeletedRows.Count > 0)
                return null;
            var down = InventoryViewRules.Unreachable(_Datacenters, _DatacenterId);
            if (down.Count == 0)
                return null;
            var names = ObjectList.Below(down.Select(d => d.Datacenter.Name));
            return down.All(d => d.Slow)
                ? down.Count == 1 ? T("Datacenter lent, non lu : {0}", names) : T("Datacenters lents, non lus : {0}", names)
                : down.Count == 1 ? T("Datacenter injoignable : {0}", names) : T("Datacenters injoignables : {0}", names);
        }
    }

    /// <summary>Side by side with an open page: the list only keeps two columns (box, name); the node line and the table width follow (otherwise the VM row stays cut).</summary>
    private bool SplitOpen => _View.HasFlag(InventoryView.SideBySide) && _Opened is not null;
    private InventoryView Layout => InventoryViewRules.LayoutOf(_View);

    // Page loaded (first datacenter displayed): a link received afterwards (?dc=, ?node=) is applied by OnParametersSetAsync; values of
    // the address already applied, so as to apply only those of a new link.
    private bool _Loaded;
    private string? _AppliedDatacenter;
    private string? _AppliedNode;
    private ErrorDetail? _Error;
    private bool _Loading = true;

    /// <summary>The list is waiting for its first reading (or the choice of the datacenter at first opening): the spinner in the table, never "No VM".</summary>
    private bool ListPending => (_Loading && _Guests.Count == 0) || (_Datacenters.Count > 0 && string.IsNullOrEmpty(_DatacenterId));
    private bool _Refreshing;
    private DateTimeOffset? _ReadAt;
    private bool _Busy;
    private SortableTable<GuestSummary>? _Table;

    // CPU and RAM sorts (cycle on each click): allocated ↓ ↑, used ↓ ↑, max 24 h ↓. The rank of the last one shows the max in the cells.
    private const int PeakSortMode = 4;
    private static readonly IReadOnlyList<TableSortMode<GuestSummary>> CpuModes =
    [
        new("alloués, plus en premier", g => InventoryLoadSort.CpuAllocated(g), true, "bi-box"),
        new("alloués, moins en premier", g => InventoryLoadSort.CpuAllocated(g), false, "bi-box"),
        new("utilisés, plus en premier", g => InventoryLoadSort.Key(InventoryLoadSort.CpuUsed(g), true), true, "bi-activity"),
        new("utilisés, moins en premier", g => InventoryLoadSort.Key(InventoryLoadSort.CpuUsed(g), false), false, "bi-activity"),
        new("max 24 h, plus en premier", g => InventoryLoadSort.Key(InventoryLoadSort.CpuMax(g), true), true, "bi-graph-up-arrow")
    ];

    private static readonly IReadOnlyList<TableSortMode<GuestSummary>> RamModes =
    [
        new("alloués, plus en premier", g => InventoryLoadSort.MemAllocated(g), true, "bi-box"),
        new("alloués, moins en premier", g => InventoryLoadSort.MemAllocated(g), false, "bi-box"),
        new("utilisés, plus en premier", g => InventoryLoadSort.Key(InventoryLoadSort.MemUsed(g), true), true, "bi-activity"),
        new("utilisés, moins en premier", g => InventoryLoadSort.Key(InventoryLoadSort.MemUsed(g), false), false, "bi-activity"),
        new("max 24 h, plus en premier", g => InventoryLoadSort.Key(InventoryLoadSort.MemMax(g), true), true, "bi-graph-up-arrow")
    ];

    private bool ShowCpuPeak => _Table?.SortModeOf("CPU") == PeakSortMode;
    private bool ShowRamPeak => _Table?.SortModeOf("RAM") == PeakSortMode;

    private static string CpuPeakTitle(GuestSummary g) =>
        T("Max sur 24 h : {0} · maintenant : {1}", g.CpuPeak is null ? "—" : DisplayFormat.Percent(g.CpuPeak.Value), DisplayFormat.Percent(g.CpuUsage));

    private static string RamPeakTitle(GuestSummary g) =>
        T("Max sur 24 h : {0} · maintenant : {1}", g.MemPeak is null ? "—" : DisplayFormat.Percent(g.MemPeak.Value), DisplayFormat.Percent(DisplayFormat.Ratio(g.MemUsed, g.MemTotal)));

    /// <summary>Bulk actions: greyed out during a launch, and in "view as" (read-only).</summary>
    private bool BulkLocked => _Busy || _Access.IsViewingAs;
    private int _RefreshKey;
    private string _Search = "";
    private InventoryTypes _Types = InventoryTypes.All;
    private IReadOnlySet<string> _Statuses = new HashSet<string>();
    private IReadOnlySet<string> _HaStates = new HashSet<string>();
    private IReadOnlySet<string> _Nodes = new HashSet<string>();
    private IReadOnlySet<string> _Pools = new HashSet<string>();
    private IReadOnlySet<string> _Oses = new HashSet<string>();
    private IReadOnlySet<string> _Tags = new HashSet<string>();
    private IReadOnlySet<string> _Vnets = new HashSet<string>();
    private readonly CtsSlot _Debounce = new();

    // Selection: datacenter and VMID (a VMID repeats from one datacenter to another in "All"); cleared on tab change.
    private readonly HashSet<(string DatacenterId, int VmId)> _Selected = [];

    private static (string DatacenterId, int VmId) Key(GuestSummary g) => (g.DatacenterId, g.VmId);
    private readonly HashSet<string> _CollapsedNodes = [];

    // Docker containers of the connected hosts (last reading of each host, like the Docker page), filed under their VM; ticked by their
    // key (host and name); hosts whose containers are collapsed.
    private IReadOnlyList<DockerRow> _DockerRows = [];
    private IReadOnlyDictionary<(string DatacenterId, int VmId), IReadOnlyList<DockerRow>> _DockerByVm = new Dictionary<(string, int), IReadOnlyList<DockerRow>>();
    private IReadOnlyList<DockerHostDto> _DockerHosts = [];
    private readonly Dictionary<string, DockerHostReadDto> _DockerReads = new(StringComparer.Ordinal);
    private int _DockerGeneration;

    // List reading: only the last one launched applies (an older response arriving afterwards does not put the old state back).
    private int _LoadGeneration;
    // Requested re-reading (Refresh) whose response was discarded in favor of a more recent reading without re-reading: to be done again.
    private bool _RefreshPending;
    private readonly HashSet<string> _SelectedDocker = new(StringComparer.Ordinal);
    private readonly HashSet<string> _CollapsedDocker = new(StringComparer.Ordinal);
    private BulkPanel _Panel;

    // "⋯" menu of the bulk bar (phone): the actions that do not fit on one line there.
    private readonly (PowerAction Action, string Label)[] _MoreActions =
    [
        (PowerAction.Stop, ActionWords.Of(PowerAction.Stop)), (PowerAction.Reboot, ActionWords.Of(PowerAction.Reboot)),
        (PowerAction.Reset, ActionWords.Of(PowerAction.Reset))
    ];

    // "Migrate…" window (the same as that of a VM page) and the VMs ticked when it opens.
    private BulkMigrationDialog? _MigrationDialog;

    // "Relocate" window, its VMs, and the VMs kept stopped after a relocation.
    private RelocationDialog? _RelocationDialog;
    private GuestPackagesDialog? _PackagesDialog;
    private GuestDistUpgradeDialog? _DistDialog;
    private BulkSnapshotDialog? _SnapshotDialog;
    private SnapshotLastDialog? _SnapshotLastDialog;
    private List<GuestSummary> _RelocationGuests = [];
    private Dictionary<(string DatacenterId, int VmId), RelocationDto> _Relocated = [];

    /// <summary>Status of the rows of deleted VMs of which a backup remains ("Deleted" Status filter, export).</summary>
    private const string DeletedStatus = "deleted";

    // Deleted VMs of which a backup remains: one greyed out row each, at the bottom of its datacenter, outside tiles and selection.
    private Dictionary<(string DatacenterId, int VmId), DeletedGuestDto> _DeletedByKey = [];
    private List<GuestSummary> _DeletedRows = [];

    /// <summary>Deleted VMs already read, per datacenter.</summary>
    private readonly Dictionary<string, IReadOnlyList<DeletedGuestDto>> _DeletedReads = new(StringComparer.Ordinal);
    private GuestRestoreLauncher? _RestoreLauncher;
    private IReadOnlyList<GuestSummary> _MigrationGuests = [];
    private string _BackupStorage = "";
    private BackupMode _BackupMode = BackupMode.Snapshot;

    // Default backup of the displayed datacenter (read when the Back up panel opens).
    private BackupDefaultsDto? _BackupDefaults;

    /// <summary>Datacenter whose defaults <see cref="_BackupDefaults" /> are.</summary>
    private string? _BackupDefaultsFor;

    // VM list coming from a link (Health page): filters the view, and the VMs are preselected once loaded.
    private HashSet<int>? _IdFilter;
    private bool _PreselectPending;

    // Return from a VM page ("Back" button): kept state to take up, then scroll position once the list is displayed.
    private InventorySnapshot? _Restore;

    // Known IP addresses of each displayed VM (search by address), per datacenter and VMID: a VMID repeats from one datacenter to another.
    private Dictionary<(string, int), IReadOnlyList<string>> _GuestIps = [];

    // SDN VNets of each VM (last reading of the Network report): VNet filter.
    private Dictionary<(string, int), IReadOnlyList<string>> _GuestVnets = [];
    private Dictionary<(string, int), IReadOnlyList<GuestMac>> _GuestMacs = [];

    // VMs without a QEMU agent (last reading of the Network report): "without agent" / "agent silent" values of the Status filter.
    private Dictionary<(string, int), string> _GuestAgentGaps = [];

    /// <summary>VMs moved off their node by a maintenance ("Evacuated" tile, "from pve2" on the row), read with the rest of the detail.</summary>
    private Dictionary<(string, int), EvacuatedGuestDto> _Evacuated = [];

    /// <summary>Services of the displayed VMs (last background reading), per datacenter and VMID.</summary>
    private Dictionary<(string, int), GuestServicesDto> _GuestServices = [];

    private GuestServicesDto? ServicesOf(GuestSummary g) => g.IsRunning ? _GuestServices.GetValueOrDefault((g.DatacenterId, g.VmId)) : null;
    private bool _ScrollPending;

    private TableGrouping<GuestSummary> _Grouping = null!;

    // Row actions ("…" round button): according to the person's roles; the API checks the function again on each VM.
    private bool _CanPower;
    private bool _CanConsole;
    private bool _CanMigrate;
    private bool _CanBackup;

    /// <summary>"Delete…" (row, bulk bar): VM creation and deletion function.</summary>
    private bool _CanDelete;

    private GuestDeleteDialog? _DeleteDialog;

    /// <summary>Actions of the "…" round button of a row: icons only, colored like the page buttons, without menus.</summary>
    // Color of each button: ActionTones (green, red, blue), like the VM page and the bulk bar.
    private static (PowerAction Action, string Label, string Icon)[] _RowActions =>
    [
        (PowerAction.Start, T("Démarrer"), "bi-play-fill"), (PowerAction.Shutdown, T("Éteindre"), "bi-power"),
        (PowerAction.Reboot, T("Redémarrer"), "bi-arrow-repeat")
    ];

    private HaSummaryDto Ha => _Overview?.Ha ?? _NoHa;
    private static readonly HaSummaryDto _NoHa = new();

    /// <summary>HA to watch: a resource in error or no more quorum (tile circled in red).</summary>
    private bool HaAlert => Ha.Error > 0 || Ha.Quorate == false;

    private DatacenterHealth? CurrentHealth => _Datacenters.FirstOrDefault(d => d.Datacenter.Id == _DatacenterId);

    /// <summary>Datacenter of a VM (that of the tab, or its own in "All").</summary>
    private DatacenterHealth? HealthOf(GuestSummary g) => _Datacenters.FirstOrDefault(d => d.Datacenter.Id == g.DatacenterId);

    // Datacenter and node under the name in "All", the node only when there is a single datacenter (no "All" tab); otherwise on hover.
    private bool WhereUnder => !Grouped && (IsAll || _Datacenters.Count == 1);

    private string Where(GuestSummary g) => InventoryViewRules.Where(IsAll, HealthOf(g)?.Datacenter.Name ?? g.DatacenterId, g.Node);

    private string ListLabel => T("VM de {0}{1}", (IsAll ? T("tous les datacenters") : CurrentHealth?.Datacenter.Name), (Grouped ? T(" par nœud") : ""));

    /// <summary>Datacenters in the order of the tabs (groups of "All", targets of a bulk action).</summary>
    private IReadOnlyList<string> DatacenterOrder => [.. _Datacenters.Select(d => d.Datacenter.Id)];

    private int DatacenterRank(string datacenterId) => Array.IndexOf([.. DatacenterOrder], datacenterId) is >= 0 and var rank ? rank : int.MaxValue;

    private string DatacenterName(string datacenterId) =>
        _Datacenters.FirstOrDefault(d => d.Datacenter.Id == datacenterId)?.Datacenter.Name ?? datacenterId;

    /// <summary>Key of a VM's "By host" group (collapsed state).</summary>
    private string GroupKeyOf(GuestSummary g) => InventoryViewRules.GroupKey(IsAll, g.DatacenterId, g.Node);

    /// <summary>Datacenter of the "Migrate…" window: that of the VMs to migrate, otherwise that of the tab.</summary>
    private DatacenterHealth? MigrationHealth => _MigrationGuests.Count > 0 ? HealthOf(_MigrationGuests[0]) : CurrentHealth;

    /// <summary>Datacenter common to the ticked VMs, null if there are several.</summary>
    private string? SelectionDatacenter => InventoryViewRules.SingleDatacenter(SelectedGuests.Select(g => g.DatacenterId));

    private IEnumerable<GuestSummary> InDatacenter => IsAll ? _Guests : _Guests.Where(g => g.DatacenterId == _DatacenterId);

    private List<GuestSummary> Filtered => Apply().Concat(DeletedShown()).ToList();

    private bool IsDeletedRow(GuestSummary g) => _DeletedByKey.ContainsKey(Key(g));

    /// <summary>
    ///     Kept rows of deleted VMs: displayed datacenter, search (name, VMID), type pill and status; an HA, node, pool, tag or
    ///     VNet filter set, or an imposed list of VMs, hides them (they no longer have any).
    /// </summary>
    private IEnumerable<GuestSummary> DeletedShown(params string[] except) => _DeletedRows
        .Where(g => (IsAll || g.DatacenterId == _DatacenterId) && _IdFilter is null)
        .Where(g => (except.Contains(HaKey) || _HaStates.Count == 0) && (except.Contains(NodeKey) || _Nodes.Count == 0)
                    && (except.Contains(PoolKey) || _Pools.Count == 0) && (except.Contains(OsKey) || _Oses.Count == 0) && (except.Contains(TagKey) || _Tags.Count == 0) && (except.Contains(VnetKey) || _Vnets.Count == 0))
        .Where(g => Matches(g) && (except.Contains(TypeKey) || InventoryDockerRules.KeepsGuest(_Types, g.Type, false)))
        .Where(g => except.Contains(StatusKey) || SelectionRules.MatchesAny(_Statuses, [DeletedStatus]));

    /// <summary>Second line of a deleted VM: "deleted on 12/10 · backup of 11/10" (without the deletion if the log does not know it).</summary>
    private static string DeletedLine(DeletedGuestDto gone)
    {
        var backup = gone.LastBackup.ToLocalTime().ToString("dd/MM", CultureInfo.CurrentCulture);
        return gone.DeletedAt is { } at
            ? T("supprimée le {0} · sauvegarde du {1}", at.ToLocalTime().ToString("dd/MM", CultureInfo.CurrentCulture), backup)
            : T("sauvegarde du {0}", backup);
    }

    /// <summary>
    ///     Deleted VMs of which a backup remains, read after the list for the displayed datacenter (all of them under "All"), and only those the
    ///     user reads the whole datacenter of; <paramref name="refresh" /> (Read again) also reads the backups again; <paramref name="onlyMissing" />
    ///     (tab change) only reads what is not read yet.
    /// </summary>
    private async Task LoadDeletedAsync(bool refresh = false, bool onlyMissing = false)
    {
        var generation = _LoadGeneration;
        var wanted = _Datacenters.Select(d => d.Datacenter.Id).Where(id => (IsAll || id == _DatacenterId) && _Access.ReadsWholeDatacenter(id))
            .Where(id => GuestRemainsRules.MustReadDeleted(onlyMissing, _DeletedReads.GetValueOrDefault(id))).ToList();
        // Reading failed (Data null): never memorized as "no deleted VM", a tab change retries it.
        var reads = await Task.WhenAll(wanted.Select(async id => (Id: id, Rows: (await _Api.GetDeletedGuestsAsync(id, refresh)).Data)));
        if (generation != _LoadGeneration)
            return;
        var known = _Guests.Select(Key).ToHashSet();
        foreach (var (id, rows) in reads)
        {
            if (rows is not null)
                _DeletedReads[id] = rows;
        }

        var deleted = _DeletedReads.Values.SelectMany(r => r).Where(d => !known.Contains((d.DatacenterId, d.VmId))).ToList();
        _DeletedByKey = deleted.ToDictionary(d => (d.DatacenterId, d.VmId));
        _DeletedRows =
        [
            .. deleted.Select(d => new GuestSummary
            {
                DatacenterId = d.DatacenterId, DatacenterName = DatacenterName(d.DatacenterId), Name = d.Name, VmId = d.VmId, Type = d.Type ?? GuestType.Qemu,
                Status = DeletedStatus, Node = T("Supprimées")
            })
        ];
        _RefreshKey++;
        StateHasChanged();
    }

    /// <summary>"Restore" of a greyed out row: the same window as the "VM deleted" page.</summary>
    private Task RestoreDeletedAsync(DeletedGuestDto gone) =>
        gone.Restore is { } group && _RestoreLauncher is { } launcher
            ? launcher.ShowAsync(group, gone.DatacenterId, DatacenterName(gone.DatacenterId), gone.VmId, gone.Name)
            : Task.CompletedTask;

    /// <summary>
    ///     Key figures of the tiles: the VMs and Docker containers kept by the search and filters; each tile follows all the
    ///     filters except its own (InventoryFigures.ForTiles): the total also follows status and HA, like the "All" pill.
    /// </summary>
    /// <summary>
    ///     What is waiting for the reboot, on the VMs counted by the "pending config" tile (all filters except status): tooltip of the
    ///     tile and of the "Pending config" option of the Status filter ("web01 · Memory: 1.0 GB → 2.0 GB", 5 at most).
    /// </summary>
    private string PendingOverview => PendingConfigRules.Overview(ApplyOwn(StatusKey), _PendingMax);

    /// <summary>Changes shown in the "pending config" tooltips (catalog setting, read on opening).</summary>
    private int _RestartedHours = 24;
    private int _PendingMax = (int)Entities.Settings.SettingRules.AsInteger(Entities.Settings.ConfigAttenteSettings.TooltipMax, Entities.Settings.ConfigAttenteSettings.TooltipMax.Default);

    private string PendingTileTitle => PendingOverview is { Length: > 0 } overview
        ? $"{T("Filtrer : changements de config en attente")}\n{overview}"
        : T("Filtrer : changements de config en attente");

    /// <summary>"Deleted" status chosen (alone or with others): the total follows the status tiles (without the filter), so they stay consistent.</summary>
    private InventoryCounts Counts => InventoryFigures.ForTiles(
        _Statuses.Contains(DeletedStatus) ? CountsExcept(StatusKey) : CountsExcept(), CountsExcept(StatusKey), CountsExcept(HaKey), _Statuses);

    /// <summary>VMs and Docker containers kept by the search and filters, except <paramref name="except" />.</summary>
    private InventoryCounts CountsExcept(params string[] except)
    {
        var counts = InventoryFigures.Count(ApplyOwn(except), HaLevelOf);
        var docker = Base(except).SelectMany(g => DockerShown(g, except)).Select(r => InventoryDockerRules.Status(r.Container)).ToList();
        return counts with
        {
            Docker = docker.Count, Running = counts.Running + docker.Count(s => s == InventoryFigures.Running),
            Stopped = counts.Stopped + docker.Count(s => s == InventoryFigures.Stopped), Paused = counts.Paused + docker.Count(s => s == InventoryFigures.Paused)
        };
    }

    /// <summary>
    ///     VM rows kept by the search and filters, except <paramref name="except" /> (the values of a filter are counted without
    ///     it filtering itself): each VM kept for itself, and each host of a shown Docker container ("Docker" pill,
    ///     search for an image or a stack).
    /// </summary>
    private IEnumerable<GuestSummary> Apply(params string[] except) => Base(except).Where(g => Own(g, except) || DockerShown(g, except).Count > 0);

    /// <summary>VMs kept for themselves (excluding hosts shown only for their containers): tiles, "Select all" selection.</summary>
    private IEnumerable<GuestSummary> ApplyOwn(params string[] except) => Base(except).Where(g => Own(g, except));

    /// <summary>Filters set on the VM and its containers: limited view, templates, HA, node, pool, tags, VNet.</summary>
    private IEnumerable<GuestSummary> Base(params string[] except) => InDatacenter
        .Where(g => _IdFilter is null || _IdFilter.Contains(g.VmId))
        .Where(g => except.Contains(TypeKey) || _Types.Templates || !g.IsTemplate || _IdFilter?.Contains(g.VmId) == true)
        .Where(g => except.Contains(HaKey) || _HaStates.Count == 0 || SelectionRules.MatchesAny(_HaStates, HaValues(g)))
        .Where(g => except.Contains(NodeKey) || SelectionRules.Matches(_Nodes, g.Node))
        .Where(g => except.Contains(PoolKey) || SelectionRules.MatchesAny(_Pools, PoolValues(g.Pool)))
        .Where(g => except.Contains(OsKey) || SelectionRules.MatchesAny(_Oses, OsValuesOf(g)))
        .Where(g => except.Contains(TagKey) || SelectionRules.MatchesAny(_Tags, TagValues(g)))
        .Where(g => except.Contains(VnetKey) || SelectionRules.MatchesAny(_Vnets, VnetValues(g)));

    /// <summary>The VM itself is kept: search, type pill, status.</summary>
    private bool Own(GuestSummary g, string[] except) => Matches(g)
                                                         && (except.Contains(TypeKey) || InventoryDockerRules.KeepsGuest(_Types, g.Type, g.IsTemplate))
                                                         && (except.Contains(StatusKey) || SelectionRules.MatchesAny(_Statuses, StatusValues(g)));

    /// <summary>Status filter values of a VM: its status, pending config, and its lack of agent read by the Network report.</summary>
    private IEnumerable<string> StatusValues(GuestSummary g)
    {
        var values = InventoryFigures.StatusValues(g, _GuestAgentGaps.GetValueOrDefault((g.DatacenterId, g.VmId)), _RestartedHours);
        return IsEvacuated(g) ? [.. values, InventoryFigures.Evacuated] : values;
    }

    private bool IsEvacuated(GuestSummary g) => _Evacuated.ContainsKey((g.DatacenterId, g.VmId));

    /// <summary>"Evacuated" tile: the VMs moved off their node, among those kept by the search and the other filters.</summary>
    private int EvacuatedCount => (InventoryFigures.TilesFollowStatusFilter(_Statuses) ? ApplyOwn() : ApplyOwn(StatusKey)).Count(IsEvacuated);

    private void ToggleEvacuated()
    {
        _Statuses = InventoryFigures.ToggleOnly(_Statuses, InventoryFigures.Evacuated);
        ForgetAddressFilter(StatusParameter);
    }

    /// <summary>Docker containers shown under the VM (InventoryDockerRules.Shown): pill, search, status, none under an HA filter.</summary>
    private IReadOnlyList<DockerRow> DockerShown(GuestSummary g, params string[] except) =>
        _DockerByVm.TryGetValue((g.DatacenterId, g.VmId), out var containers)
            ? InventoryDockerRules.Shown(containers, except.Contains(TypeKey) ? InventoryTypes.All : _Types, _Search, Matches(g),
                except.Contains(StatusKey) ? _AnyStatus : _Statuses, !except.Contains(HaKey) && _HaStates.Count > 0)
            : [];

    /// <summary>
    ///     Counters of the type pills, on the VMs and containers kept by the other filters. The rows of deleted VMs only count
    ///     if the "Deleted" status is chosen (like the total tile): otherwise the "VM" pill exceeded the tile (32 versus 30).
    /// </summary>
    private InventoryKindCounts KindCounts => InventoryDockerRules.Count(Base(TypeKey).Select(g => (g.Type, g.IsTemplate, Own(g, [TypeKey]), DockerShown(g, TypeKey).Count))
        .Concat((_Statuses.Contains(DeletedStatus) ? DeletedShown(TypeKey) : []).Select(g => (g.Type, false, true, 0))));

    /// <summary>
    ///     "N filtered objects": VMs and containers that the search and type buttons show but the filters hide (status, HA,
    ///     node, pool, tags, VNet); the type buttons are not filters.
    /// </summary>
    private int HiddenByFilters
    {
        get
        {
            string[] all = [StatusKey, HaKey, NodeKey, PoolKey, OsKey, TagKey, VnetKey];
            var guests = ApplyOwn(all).Count() - ApplyOwn().Count();
            var docker = Base(all).Sum(g => DockerShown(g, all).Count) - Base().Sum(g => DockerShown(g).Count);
            return Math.Max(0, guests) + Math.Max(0, docker);
        }
    }

    /// <summary>
    ///     VMs and containers that the search and filters show but the type buttons hide (VM, LXC, Templates, Docker switched off):
    ///     the empty list says so instead of "Nothing matches".
    /// </summary>
    private int HiddenByTypes
    {
        get
        {
            var guests = ApplyOwn(TypeKey).Count() - ApplyOwn().Count();
            var docker = Base(TypeKey).Sum(g => DockerShown(g, TypeKey).Count) - Base().Sum(g => DockerShown(g).Count);
            return Math.Max(0, guests) + Math.Max(0, docker);
        }
    }

    // Known statuses, then those Proxmox returns in addition (unknown…); Docker containers counted with the VMs.
    // The "Pending config" option says on hover what is pending (PendingOverview).
    private IReadOnlyList<SelectOption<string>> StatusOptions => [.. SelectionRules.WithCounts(
        [
            .. InventoryFilterOptions.Status, InventoryFilterOptions.RecentlyRestarted(_RestartedHours),
            .. _Evacuated.Count > 0 ? [new SelectOption<string>(InventoryFigures.Evacuated, T("Évacuée"))] : Array.Empty<SelectOption<string>>(),
            .. SelectionRules.FromValues(InDatacenter.Select(g => g.Status).Where(s => InventoryFilterOptions.Status.All(c => c.Value != s)), GuestFacts.StatusLabel),
            .. DeletedShown(StatusKey).Any() || _Statuses.Contains(DeletedStatus) ? [new SelectOption<string>(DeletedStatus, T("Supprimée"))] : Array.Empty<SelectOption<string>>()
        ],
        ApplyOwn(StatusKey).SelectMany(StatusValues)
            .Concat(Base(StatusKey).SelectMany(g => DockerShown(g, StatusKey)).Select(r => InventoryDockerRules.Status(r.Container)))
            .Concat(DeletedShown(StatusKey).Select(_ => DeletedStatus)),
        s => [s]).Select(o => o.Value == InventoryFigures.PendingConfig && PendingOverview is { Length: > 0 } overview ? o with { Title = overview } : o)];

    private IReadOnlyList<SelectOption<string>> HaOptions => SelectionRules.WithCounts(InventoryFilterOptions.Ha, Apply(HaKey), HaValues);

    // Nodes of the datacenter (those of the overview too, even without a VM); an offline node says so.
    private IReadOnlyList<SelectOption<string>> NodeOptions => SelectionRules.WithCounts(
        SelectionRules.FromValues(InDatacenter.Select(g => g.Node).Concat((_Overview?.Nodes ?? []).Select(n => n.Name)))
            .Select(o => _Overview?.Nodes.FirstOrDefault(n => n.Name == o.Value) is { Online: false } ? o with { Hint = T("hors ligne") } : o)
            .ToList(),
        Apply(NodeKey), g => [g.Node]);

    // Pools of the datacenter, then "(no pool)" if there are VMs outside a pool.
    private IReadOnlyList<SelectOption<string>> PoolOptions
    {
        get
        {
            var pools = SelectionRules.FromValues(InDatacenter.Select(g => g.Pool).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!));
            if (InDatacenter.Any(g => string.IsNullOrWhiteSpace(g.Pool)))
                pools = [.. pools, new SelectOption<string>(NoPool, T("(sans pool)"))];
            return SelectionRules.WithCounts(pools, Apply(PoolKey), g => PoolValues(g.Pool));
        }
    }

    private static IEnumerable<string> OsValuesOf(GuestSummary g) => InventoryFilterRules.OsValues(g.OsLabel, g.OsSupport?.State);

    // System families of the datacenter (Debian, Windows Server…), "(unknown)" if some have no system read, then "Out of support" if there are some.
    private IReadOnlyList<SelectOption<string>> OsOptions
    {
        get
        {
            var families = SelectionRules.FromValues(InDatacenter.Select(g => InventoryFilterRules.OsFamily(g.OsLabel)).Where(f => f.Length > 0));
            if (InDatacenter.Any(g => InventoryFilterRules.OsFamily(g.OsLabel).Length == 0))
                families = [.. families, new SelectOption<string>(InventoryFilterRules.NoOs, T("(inconnu)"))];
            if (InDatacenter.Any(g => g.OsSupport?.State == OsSupportState.Ended))
                families = [.. families, new SelectOption<string>(InventoryFilterRules.OsOutOfSupport, T("Hors support"))];
            return SelectionRules.WithCounts(families, Apply(OsKey), OsValuesOf);
        }
    }

    // Tags of the datacenter, then "(no tag)" if there are VMs without a tag.
    private IReadOnlyList<SelectOption<string>> TagOptions
    {
        get
        {
            var tags = SelectionRules.FromValues(InDatacenter.SelectMany(g => g.Tags));
            if (InDatacenter.Any(g => g.Tags.Count == 0))
                tags = [.. tags, new SelectOption<string>(NoTag, T("(sans tag)"))];
            return SelectionRules.WithCounts(tags, Apply(TagKey), TagValues);
        }
    }

    // SDN VNets of the VMs of the datacenter, then "(no VNet)"; no VNet read (no SDN, Network report not read yet): no filter.
    private IReadOnlyList<SelectOption<string>> VnetOptions
    {
        get
        {
            var vnets = SelectionRules.FromValues(InDatacenter.SelectMany(VnetsOf));
            if (vnets.Count == 0)
                return [];
            if (InDatacenter.Any(g => VnetsOf(g).Count == 0))
                vnets = [.. vnets, new SelectOption<string>(NoVnet, T("(sans VNet)"))];
            return SelectionRules.WithCounts(vnets, Apply(VnetKey), VnetValues);
        }
    }

    private List<GuestSummary> SelectedGuests => InDatacenter.Where(g => _Selected.Contains(Key(g))).ToList();

    /// <summary>"Copy" of the bulk bar: one line per ticked VM in the clipboard, a toast says how many.</summary>
    private async Task CopySelectedAsync()
    {
        var selected = SelectedGuests;
        if (selected.Count == 0)
            return;
        var text = InventoryBulkRules.CopyText(selected, g => InventoryIpCells.Build(null, g.VmId, g.IsRunning, IpsOf(g)) is { Kind: InventoryIpKind.Ip } cell ? cell.Text : null);
        bool copied;
        try
        {
            copied = await _Js.InvokeAsync<bool>("clipboardHelper.copy", text);
        }
        catch (JSException)
        {
            copied = false;
        }

        if (copied)
            _Toasts.ShowSuccess(selected.Count == 1 ? T("1 VM copiée") : T("{0} VM copiées", selected.Count));
        else
            _Toasts.ShowWarning(T("Copie impossible : sélectionnez le texte"));
    }

    /// <summary>Ticked Docker containers, of the displayed datacenter.</summary>
    private List<DockerRow> SelectedDocker =>
        [.. _DockerRows.Where(r => (IsAll || r.Host.DatacenterId == _DatacenterId) && _SelectedDocker.Contains(DockerViewRules.RowKey(r)))];

    /// <summary>Docker containers shown by the list (search, filters), collapsed ones included.</summary>
    private List<DockerRow> ShownDocker => [.. Filtered.SelectMany(g => DockerShown(g))];

    /// <summary>Ticked container that the list shows; otherwise "hidden", the bar and the window say so.</summary>
    private Func<DockerRow, bool> IsDockerShown
    {
        get
        {
            var shown = ShownDocker.Select(DockerViewRules.RowKey).ToHashSet(StringComparer.Ordinal);
            return r => shown.Contains(DockerViewRules.RowKey(r));
        }
    }

    /// <summary>Power of Docker containers: "Power" function (like the Docker page), never in "view as".</summary>
    private bool CanDockerPower => !_Access.IsViewingAs && _Access.Has(Capabilities.VmPower);

    /// <summary>Ticked containers a power action can target (none without the function).</summary>
    private IReadOnlyList<DockerRow> DockerPowerOf(List<DockerRow> docker) => CanDockerPower ? docker : [];

    private bool AllSelected
    {
        get
        {
            var own = ApplyOwn().ToList();
            var docker = ShownDocker;
            return own.Count + docker.Count > 0 && own.All(g => _Selected.Contains(Key(g))) && docker.All(r => _SelectedDocker.Contains(DockerViewRules.RowKey(r)));
        }
    }

    /// <summary>
    ///     Backup storages present on all the nodes of the ticked VMs (PBS first); none if they are from several datacenters
    ///     (default storage of each one).
    /// </summary>
    private IEnumerable<StorageSummary> BackupStorages
    {
        get
        {
            IReadOnlyList<StorageSummary> storages = SelectionDatacenter is { } datacenterId ? OverviewOf(datacenterId)?.Storages ?? [] : [];
            var nodes = SelectedGuests.Select(g => g.Node).Distinct().ToList();
            var available = BackupStorageChooser.AvailableOnAll(storages, nodes).Select(a => a.Storage).ToHashSet(StringComparer.Ordinal);
            return storages
                .Where(s => available.Contains(s.Storage))
                .DistinctBy(s => s.Storage)
                .OrderBy(s => s.Type == "pbs" ? 0 : 1)
                .ThenBy(s => s.Storage, StringComparer.Ordinal);
        }
    }

    /// <summary>"default storage" choice: that of the datacenter, otherwise the only PBS of each VM's node (API rule).</summary>
    private string DefaultStorageLabel => SelectionDatacenter is null
        ? T("Défaut de chaque datacenter, sinon PBS du nœud")
        : _BackupDefaults?.Storage is { } storage
            ? string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BulkBackup_Default, storage)
            : Messages.Pbs_BulkBackup_NoDefault;

    /// <summary>Chosen storage, if it is proposed for the ticked VMs; otherwise the default one ("").</summary>
    private string BackupStorage => _BackupStorage.Length > 0 && BackupStorages.Any(s => s.Storage == _BackupStorage) ? _BackupStorage : "";

    /// <summary>Tooltip of the Back up panel: one task per VM, compression, and the choice of the default storage.</summary>
    private string BackupHint =>
        InventoryBulkRules.BackupTaskHint(SelectionDatacenter is not null, _BackupDefaults?.Compression?.ToString()) +
        (BackupStorage.Length == 0 ? T(" Stockage choisi pour chaque VM sur son nœud, comme dans sa fiche.") : "");

    private string HaTooltip =>
        T("Haute disponibilité — quorum : {0}", (Ha.Quorate switch { true => "OK", false => T("perdu"), _ => T("inconnu") })) +
        T(" · maître CRM : {0} · {1} started, {2} stopped, {3} en erreur", Ha.MasterNode ?? "—", Ha.Started, Ha.Stopped, Ha.Error) +
        (Ha.Groups.Count > 0 ? T(" · groupes : {0}", ObjectList.Values(Ha.Groups)) : "");

    private HaResourceDto? HaOf(GuestSummary g) =>
        HaListed(g) ?? (g.HaState is null ? null : new HaResourceDto { Sid = T("vm:{0}", g.VmId), VmId = g.VmId, State = g.HaState });

    /// <summary>
    ///     HA resources of an overview filed by no. (the first per no., like a search in the list): read per VM several times per
    ///     render (counters, filters, row, sort), a single pass per overview received.
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<HaResourceDto>, Dictionary<int, HaResourceDto>> _HaIndex = [];

    private HaResourceDto? HaListed(GuestSummary g)
    {
        if (OverviewOf(g.DatacenterId)?.HaResources is not { } list)
            return null;
        var index = _HaIndex.GetValue(list, static l =>
        {
            var byVm = new Dictionary<int, HaResourceDto>();
            foreach (var resource in l)
                byVm.TryAdd(resource.VmId, resource);
            return byVm;
        });
        return index.GetValueOrDefault(g.VmId);
    }

    /// <summary>HA level of a VM (counters, filter, row color): without building a resource for a VM outside the overview.</summary>
    private HaLevel? HaLevelOf(GuestSummary g) =>
        HaListed(g) is { } ha ? InventoryFigures.Level(ha.State, ha.CrmState) : g.HaState is { } state ? InventoryFigures.Level(state, null) : null;

    /// <summary>Values of the HA filter for a VM: outside HA, or under HA (and in error if so).</summary>
    private IEnumerable<string> HaValues(GuestSummary g) => InventoryFilterRules.HaValues(HaLevelOf(g));

    /// <summary>Values of the Tags filter for a VM: its tags, or the "no tag" value.</summary>
    private static IEnumerable<string> TagValues(GuestSummary g) => InventoryFilterRules.TagValues(g.Tags);

    /// <summary>SDN VNets of the VM (last reading of the Network report), empty if it has none or if they are not read yet.</summary>
    private IReadOnlyList<string> VnetsOf(GuestSummary g) => _GuestVnets.TryGetValue((g.DatacenterId, g.VmId), out var vnets) ? vnets : [];

    /// <summary>Values of the VNet filter for a VM: its VNets, or the "no VNet" value.</summary>
    private IEnumerable<string> VnetValues(GuestSummary g) => InventoryFilterRules.VnetValues(VnetsOf(g));

    private string RowCss(GuestSummary g) =>
        (_Selected.Contains(Key(g)) ? "row-selected " : "") + (HaLevelOf(g) == HaLevel.Error ? "inv-row-ha-error " : "")
        + (_Relocated.ContainsKey((g.DatacenterId, g.VmId)) ? "inv-row-relocated " : "") + (IsDeletedRow(g) ? "inv-row-deleted " : "")
        + (_Opened == (g.DatacenterId, g.VmId) ? "inv-row-opened " : "")
        + (!_CollapsedDocker.Contains(DockerHostKey(g)) && DockerShown(g).Count > 0 ? "inv-dk-host" : "");

    private static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);

    private static string GuestUrl(GuestSummary guest) => AppLinks.Guest(guest.DatacenterId, guest.VmId);

    private string BuildCsv() => _Table?.BuildCsv() ?? "";

    /// <summary>
    ///     Search like F1: each word ("docker 01", "pve-node-02 dev") in the name, the no., the node, the datacenter, a tag, the pool,
    ///     a MAC, an IP or the system read by the agent ("windows" finds the Windows VMs; the Proxmox summary of VMs does not have the OS).
    /// </summary>
    private bool Matches(GuestSummary g)
    {
        if (string.IsNullOrWhiteSpace(_Search))
            return true;
        return GuestSearchRules.Words(_Search).All(term =>
            GuestSearchRules.Matches(g, term)
            || g.Node.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (IsAll && (HealthOf(g)?.Datacenter.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false))
            || (_GuestServices.GetValueOrDefault((g.DatacenterId, g.VmId))?.Os?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
            || GuestSearchRules.MatchesPool(g, term)
            || InventoryMacSearch.Match(term, MacsOf(g)) is not null
            || InventoryIpSearch.Match(term, IpsOf(g), IpStartsWith(term)) is not null);
    }

    private (string Term, IReadOnlyList<GuestSummary> Guests, object Ips, bool StartsWith)? _IpFallback;

    /// <summary>Full address: no VM has it exactly → "starts with" (computed once per word and per list).</summary>
    private bool IpStartsWith(string term)
    {
        if (_IpFallback is { } known && known.Term == term && ReferenceEquals(known.Guests, _Guests) && ReferenceEquals(known.Ips, _GuestIps))
            return known.StartsWith;
        var startsWith = InventoryIpSearch.StartsWithFallback(term, _Guests, IpsOf);
        _IpFallback = (term, _Guests, _GuestIps, startsWith);
        return startsWith;
    }

    /// <summary>Network cards of the VM with their MAC (last reading of the Network report).</summary>
    private IReadOnlyList<GuestMac> MacsOf(GuestSummary g) => _GuestMacs.TryGetValue((g.DatacenterId, g.VmId), out var macs) ? macs : [];

    /// <summary>Known addresses of the VM (last reading of the Network report).</summary>
    private IReadOnlyList<string> IpsOf(GuestSummary g) => _GuestIps.TryGetValue((g.DatacenterId, g.VmId), out var ips) ? ips : [];

    /// <summary>IP cell of the row (InventoryIpCells): address or no. found by the search, otherwise the public IP or the agent's one.</summary>
    private InventoryIpCell IpCell(GuestSummary g) => InventoryIpCells.Build(_Search, g.VmId, g.IsRunning, IpsOf(g), MacsOf(g));

    /// <summary>Address of "Copy the SSH command" of a running VM: its displayed address (public, otherwise the agent's one).</summary>
    private string? SshAddress(GuestSummary g) =>
        g.IsRunning && InventoryIpCells.Build(null, g.VmId, g.IsRunning, IpsOf(g)) is { Kind: InventoryIpKind.Ip } cell ? cell.Text : null;

    /// <summary>One-click access on row hover: .rdp file if the VM exposes remote desktop, otherwise SSH command copied.</summary>
    private (GuestServiceDto Service, string Address)? RemoteOf(GuestSummary g)
    {
        if (ServicesOf(g) is { Address.Length: > 0 } read && read.Services.FirstOrDefault(s => s.Kind == GuestServiceKind.Rdp) is { } rdp)
            return (rdp, read.Address);
        return SshAddress(g) is { } ssh ? (GuestServiceAction.Ssh, ssh) : null;
    }

    /// <summary>
    ///     Right click on a row: the VM's menu; on a VM ticked among several (VMs only), the selection menu, which acts on
    ///     all the ticked VMs like the bulk bar.
    /// </summary>
    private void ShowRowMenu(MouseEventArgs mouse, GuestSummary guest)
    {
        if (_DeletedByKey.TryGetValue(Key(guest), out var gone))
        {
            var blocker = _RestoreLauncher?.Blocker(gone.Count, gone.Restore);
            var restore = new ContextMenuItem(ContextMenuKind.Command, T("Restaurer"), "bi-arrow-counterclockwise", Command: "restore", Disabled: blocker);
            _Menu.ShowSelection(mouse, new ContextMenu(gone.Name, "bi-trash", [restore]), _ => RestoreDeletedAsync(gone));
            return;
        }

        var selected = SelectedGuests;
        if (selected.Count > 1 && _Selected.Contains(Key(guest)) && SelectedDocker.Count == 0)
        {
            var several = selected.Select(g => g.DatacenterId).Distinct().Skip(1).Any();
            var menu = ContextMenuRules.Selection(guest.Name, selected.Count, _CanPower, a => !BulkLocked && InventoryDockerRules.IsAllowed(a, selected, []),
                _CanMigrate, several ? T("Une migration vise les VM d'un seul datacenter") : BulkLocked ? Messages.Ui_Ctx_NotNow
                    : null,
                _CanBackup, BulkLocked ? Messages.Ui_Ctx_NotNow : null, _Access.IsViewingAs, a => InventoryBulkRules.CountAllowed(a, selected));
            _Menu.ShowSelection(mouse, menu, RunSelectionAsync);
            return;
        }

        if (HealthOf(guest) is { } dc)
            _Menu.ShowGuest(mouse, dc.Datacenter, guest, g => InvokeAsync(() => OpenMigrationAsync([g])));
    }

    /// <summary>Action chosen in the selection menu: that of the bulk bar, on the ticked VMs.</summary>
    private async Task RunSelectionAsync(ContextMenuItem item)
    {
        if (item.Power is { } action)
            await BulkPowerAsync(action);
        else if (item.Command == ContextMenuRules.MigrateCommand)
            await OpenMigrationAsync();
        else if (item.Command == ContextMenuRules.BackupCommand && _Panel != BulkPanel.Backup)
            await TogglePanel(BulkPanel.Backup);
        await InvokeAsync(StateHasChanged);
    }

    // --- CPU / RAM indicator: configured value and fill according to the usage read with the inventory, not live ---

    private string _MeterShape = MeterShapes.Bar;
    private (int Warning, int Critical) _MeterThresholds = ResourceMeterRules.Thresholds(null);

    public void Dispose()
    {
        // Unsubscriptions and tokens first: nothing must throw here (an exception in Dispose kills the circuit, "reload the page").
        _Hub.InventoryChanged -= OnInventoryChanged;
        _Hub.JobUpdated -= OnJobUpdated;
        _ProtectionPending.Dispose();
        _Debounce.Dispose();
        // State kept for the "Back" button of the VM page (the scroll position is kept by the browser, on click).
        if (!string.IsNullOrEmpty(_DatacenterId))
            _Return.Save(new InventorySnapshot(_DatacenterId, _Search, _Types, _Statuses, _HaStates, _Nodes, Tags: _Tags, Vnets: _Vnets, Pools: _Pools,
                CollapsedNodes: _CollapsedNodes.ToHashSet(StringComparer.Ordinal), CollapsedDocker: _CollapsedDocker.ToHashSet(StringComparer.Ordinal))
            { Oses = _Oses });
    }
}
