using System.Globalization;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Wilco.Pages.Docker;
using Wilco.Pages.Stats;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Dialog;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Vms;

/// <summary>VM page: state, background readings, lock, header actions (the markup stays in VmDetail.razor).</summary>
public sealed partial class VmDetail
{
    private GuestDetailDto? _Guest;
    private DatacenterDto? _Datacenter;
    private DatacenterRef _DatacenterRef = null!;
    private Wilco.Pages.Isos.ReadyTemplateDialog? _ReadyDialog;
    private bool _DatacenterUnknown;

    private ErrorDetail? _Error;
    private bool _Loading;
    private bool _Busy;
    private DropdownMenu? _More;
    private bool _CanSeeMigration;

    // VM's client (pool of a client the person sees): "Client: ACME Industrie ›" pill under the name.
    private ClientChoiceDto? _Client;
    private GuestMigrationDialog? _MigrationDialog;
    private RelocationDialog? _RelocationDialog;
    private GuestDefenderDialog? _DefenderDialog;
    private GuestPackagesDialog? _PackagesDialog;
    private GuestCommandDialog? _CommandDialog;
    private AppInstallDialog? _AppInstallDialog;

    /// <summary>Package updates of the VM: action possible or its reason, reboot needed (pill); null as long as not read.</summary>
    private GuestPackagesStateDto? _Packages;

    /// <summary>Proposed release upgrade (recognized Debian, newer version in the rules); null: no button.</summary>
    private DistUpgradeOfferDto? _DistOffer;

    private GuestDistUpgradeDialog? _DistDialog;

    /// <summary>Package state unreadable (VM not yet in the API inventory, error): the reason of the greyed out button.</summary>
    private string? _PackagesError;

    /// <summary>Why "Update the packages" is greyed out: the API's reason, or the state not read; never greyed out without a bubble.</summary>
    private string? PackagesBlocked => _Packages is { } packages ? packages.Blocked : _PackagesError ?? T("Mises à jour de la VM pas encore lues");
    private GuestDisksDialog? _DisksDialog;
    private GuestNetworksDialog? _NetworksDialog;
    private GuestCloneDialog? _CloneDialog;
    private GuestHaDialog? _HaDialog;
    private TaskLogDialog? _LogDialog;
    private string? _PendingDialog;
    private (string, int)? _LoadedKey;

    // IP card: addresses read by the agent separately from the page (null while being read). Recent tasks: read with the page, reused by
    // the summary list and by the lock banner (null: the list reads them itself).
    private IReadOnlyList<GuestIpAddress>? _Addresses;

    // Services of the VM (last test in the background, or Refresh of the tab).
    private GuestServicesDto? _Services;
    private (string, int)? _ServicesRetried;

    /// <summary>Software of the VM (Software tab and its pill), null as long as not read.</summary>
    private GuestSoftwareDto? _Software;

    /// <summary>Docker containers of the VM (connected Docker host), null as long as not read or without the right.</summary>
    private int? _DockerContainers;
    private Task<ApiResponse<IReadOnlyList<TaskDto>>>? _TasksRead;

    // Lock banner: task in progress that keeps the VM busy, and its progress read in its log (read again at the pace of the task log).
    private TaskDto? _LockTask;

    // Start, shutdown or reboot in progress (wilco or Proxmox), read with the VM's tasks; notes expanded at the top of the page.
    private TaskDto? _PowerTask;

    /// <summary>Package update in this VM (local wilco task): in progress, or finished until the next refresh.</summary>
    private TaskDto? _PackageBar;

    // Power task just finished, kept as long as the page read again does not have the new state (a few seconds at most).
    private (TaskDto Task, DateTimeOffset EndedAt)? _SettlingPower;

    // Last finished power task pushed live (its outcome, before the task list gives it).
    private TaskDto? _EndedPower;

    /// <summary>Power task shown: the one in progress, otherwise the one just finished as long as the state has not followed (no going back).</summary>
    private TaskDto? PowerShown => _PowerTask ?? (_SettlingPower is { } s && _Guest is { } g && GuestSheetRules.Settling(s.Task, g, DateTimeOffset.UtcNow - s.EndedAt)
        ? s.Task
        : null);
    private bool _NotesOpen;

    /// <summary>Note input open ("+ Add a note").</summary>
    private bool _NoteEditing;

    /// <summary>"+ Add a note": VM without a note, "Configuration" function, outside "view as", input not already open.</summary>
    private bool CanAddNote => _Guest is { } guest && string.IsNullOrWhiteSpace(guest.Description) && guest.Allows(Capabilities.VmConfig)
                               && !_Access.IsViewingAs && !_NoteEditing;

    /// <summary>Pencil of the Notes card: VM with a note, same rights as adding, input not already open.</summary>
    /// <summary>Reason why a one-line note cannot be edited: view as, task in progress, or missing function.</summary>
    private string NoteWhy(string? busyReason) =>
        _Access.IsViewingAs ? T("Lecture seule (voir comme)")
        : busyReason ?? T("Note en lecture seule : il vous manque la fonction « {0} » sur cette VM", FunctionCatalog.Find(Capabilities.VmConfig)?.Label ?? Capabilities.VmConfig);

    private bool CanEditNote => _Guest is { } guest && !string.IsNullOrWhiteSpace(guest.Description) && guest.Allows(Capabilities.VmConfig)
                                && !_Access.IsViewingAs && !_NoteEditing;

    /// <summary>Click on the Notes card: several lines, it expands; only one, the input opens to edit it.</summary>
    private void OnNotesClick(bool more)
    {
        if (more)
            _NotesOpen = !_NotesOpen;
        else if (CanEditNote)
            _NoteEditing = true;
    }

    /// <summary>Note saved: the input closes, the page is read again (the note shows at the top).</summary>
    private async Task OnNoteSavedAsync()
    {
        _NoteEditing = false;
        await LoadAsync();
    }
    private GuestRenameDialog? _RenameDialog;
    private GuestTagsPoolDialog? _TagsPoolDialog;

    private async Task ShowTagsPoolAsync()
    {
        if (_TagsPoolDialog is not null)
            await _TagsPoolDialog.ShowAsync();
    }

    /// <summary>Pencil of the tags and pool: "Configuration" function on the VM, outside "view as".</summary>
    private bool CanEditTagsPool => _Guest is { } guest && guest.Allows(Capabilities.VmConfig) && !_Access.IsViewingAs;
    private GuestRebootDialog? _RebootDialog;
    private GuestAgentDialog? _AgentDialog;
    private SnapshotLastDialog? _SnapshotLastDialog;

    /// <summary>Snapshots of the VM, read in the background with the pills: the ▾ menu of Snapshot shows the latest; null as long as not read.</summary>
    private IReadOnlyList<SnapshotDto>? _SnapshotList;
    private TaskProgress? _LockProgress;
    private Timer? _LockTimer;
    private Timer? _TaskWatch;
    private bool _LockLoaded;

    // Lock read at the source (task holding the VM, or leftover lock and its cause); the leftover lock window opens once per visit.
    private GuestLockDto? _LockInfo;
    private IReadOnlyList<TaskDto> _RecentTasks = [];
    private GuestStaleLockDialog? _StaleDialog;

    /// <summary>Relocation of which this VM is the stopped copy kept (intended "migrate" lock), read when this lock is seen.</summary>
    private RelocationDto? _Relocated;
    private GuestOperationsDialog? _OperationsDialog;
    private bool _LockInfoRead;

    /// <summary>Backup holding the VM ("Stop the backup"): the one read at the source (node job included), otherwise the VM's one.</summary>
    private TaskDto? BackupHolding => _LockInfo?.Holding is { Type: "vzdump" } holding ? holding : _LockTask is { Type: "vzdump" } task ? task : null;

    // Tab pills: number of snapshots, date of the last successful backup (null: none), thresholds from Settings.
    private int? _SnapshotCount;
    private DateTimeOffset? _LastBackup;
    private bool _BackupsRead;

    /// <summary>Last backup list read in the background: the Backups tab shows it first, then reads it again.</summary>
    private GuestBackupsDto? _BackupsKnown;
    private double _BackupWarningHours = 24;
    private double _BackupCriticalHours = 48;

    /// <summary>Scheduled backups of the datacenter (pill, header, tab); null as long as not read.</summary>
    private BackupJobsDto? _Jobs;

    /// <summary>Reading scheduled backups allowed (Infrastructure on the datacenter, like its Backups tab).</summary>
    private bool ReadsJobs => _Access.ReadsWholeDatacenter(DatacenterId);

    /// <summary>Where the VM stands with the scheduled backups; null as long as they are not read, or unreadable.</summary>
    private GuestPlan? Plan => _Guest is not null && _Jobs is { Error: null } jobs ? BackupCoverageRules.ForGuest(_Guest.Summary, jobs.Jobs, jobs.PbsNames, jobs.SkippedPrefixes) : null;

    [Parameter]
    public string DatacenterId { get; set; } = "";

    /// <summary>Address by name ("/datacenters/dc-a"): the datacenter is found before any loading; the id always works.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        DatacenterId = await _Routes.DatacenterIdAsync(DatacenterId);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    [Parameter]
    public int VmId { get; set; }

    /// <summary>Page placed inside another page (trial views of the Inventory): internal tabs, neither page title nor back arrow.</summary>
    [Parameter]
    public bool Embedded { get; set; }

    private StatsSlideHost? _Slide;

    /// <summary>Stats panel of the tiles; page in the side-by-side view: without a panel, the tile leads to the stats page.</summary>
    private StatsSlideHost Slide => _Slide ??= new StatsSlideHost(Embedded);

    /// <summary>In embedded mode: the ✕ of the page.</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>In embedded mode: "Expand", the whole page.</summary>
    [Parameter]
    public EventCallback OnExpand { get; set; }

    private string? _EmbeddedTab;

    [SupplyParameterFromQuery(Name = "tab")]
    public string? Tab { get; set; }

    /// <summary>"rename": opens "Rename" on arrival ("Rename the VM" link of the Health page), only once.</summary>
    [SupplyParameterFromQuery(Name = "action")]
    public string? Action { get; set; }

    /// <summary>Next VMs of an item with several VMs: once "Rename" is done, the page of the next one opens with the same window.</summary>
    [SupplyParameterFromQuery(Name = "next")]
    public string? Next { get; set; }

    /// <summary>Names the chain of renames has just given: Proxmox's list does not have them yet, the next VM proposes none of them.</summary>
    [SupplyParameterFromQuery(Name = "taken")]
    public string? Taken { get; set; }

    private bool _ActionDone;

    /// <summary>Displayed tab: the one of the address if it exists, otherwise the summary (an old Migration or HA address too).</summary>
    private string CurrentTab => VmDetailTabRules.Current(Embedded ? _EmbeddedTab : Tab);

    /// <summary>Why the actions are greyed out by a lock that no task holds; null: a task does.</summary>
    private string? StaleReason => _LockInfo is not { Stale: true } ? null
        : RestoreCut ? RestoreCutReason
        : _Relocated is not { } relocated ? T("Verrou resté sans tâche : voir sa cause, débloquer")
        : relocated.KeptOnSource ? T("Déménagée à {0}, gardée arrêtée ici : « Supprimer ou ramener », en haut", relocated.DestinationName)
        : T("Revenue à {0}, copie gardée arrêtée ici : « Supprimer la copie », en haut", relocated.SourceName);

    /// <summary>The last restore of this VM did not finish: what is left of it does not start.</summary>
    private bool RestoreCut => _Guest is not null && GuestGoneRestoreRules.LeftUnusable(_Guest, _RecentTasks);

    /// <summary>Off and unlocked after a rollback that did not finish: "Start" says it and asks, even on a test datacenter.</summary>
    private bool RollbackHalfway => _Guest?.Summary is { IsStopped: true, IsTemplate: false } && !Locked && GuestTaskHistory.RollbackHalfway(_RecentTasks);

    private static string RestoreCutReason => T("Sa restauration n'est pas allée au bout : restaurer de nouveau une sauvegarde, onglet Sauvegardes");

    /// <summary>Locked VM: Proxmox lock (backup, migration, snapshot…) or task in progress that keeps it busy (disk move).</summary>
    private bool Locked => GuestLockRules.IsBusyLock(_Guest?.Summary.Lock) || _LockTask is not null;

    /// <summary>Reason for the actions refused to a VM protected in Proxmox (Delete, Restore by overwriting).</summary>
    internal static string ProtectedReason => T("Protégée dans Proxmox : ni suppression, ni restauration par-dessus");

    /// <summary>When a disk change takes effect: VM stopped, hot, or at the next reboot (add, remove and attach windows).</summary>
    internal static string DiskHotplugHint(GuestDetailDto guest) =>
        !guest.Summary.IsRunning ? T("VM arrêtée") : guest.DiskHotplug ? T("À chaud") : T("Au prochain redémarrage (hotplug disque inactif)");

    private bool HasProxmoxLinks => _Guest?.ConsoleUrl is not null || (_Datacenter is not null && WebLinks.HasUi(_Datacenter));

    private CliHelp? _Cli;
    private GuestDeleteDialog? _DeleteDialog;

    /// <summary>"Delete…": a window, the VM and its PBS backups optionally.</summary>
    private async Task OpenDeleteAsync()
    {
        _More?.Close();
        if (_DeleteDialog is not null && _DatacenterRef is { } datacenter)
            await _DeleteDialog.ShowAsync(datacenter, [new GuestTarget { DatacenterId = DatacenterId, VmId = VmId }]);
    }

    private readonly CtsSlot _GoneWatch = new();

    /// <summary>
    ///     Deletion launched from here: we stay on the page (the job follows in the task banner) and it is read again every 3 s, 3 min at most,
    ///     until Proxmox no longer knows the VM: it then shows the "VM deleted" screen at the same address.
    /// </summary>
    private void OnDeleteLaunched(JobDto job)
    {
        var watch = _GoneWatch.Renew();
        var key = (DatacenterId, VmId);
        _ = InvokeAsync(async () =>
        {
            try
            {
                for (var i = 0; i < 60 && !watch.IsCancellationRequested && _Guest is not null && key == (DatacenterId, VmId); i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), watch);
                    await LoadAsync();
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private string LockIcon => VmDetailLabelRules.LockIcon(_Guest?.Summary.Lock, _LockTask?.Type);

    /// <summary>Displayed tabs (Services only if the VM has some, or if it is open) and their pills.</summary>
    private IReadOnlyList<SheetTab> SheetTabs => VmDetailTabRules.Tabs
        .Where(t => VmDetailTabRules.IsShown(t.Key, CurrentTab, _Services is { Services.Count: > 0 }, _Software is { ReadAt: not null },
            _Guest?.FirewallEnabled is not null))
        .Select(t => TabBadge(t.Key) is { } badge ? new SheetTab(t.Key, t.Label, t.Icon, badge.Text, badge.Tone, badge.Title) : new SheetTab(t.Key, t.Label, t.Icon))
        .ToList();

    /// <summary>Pill of a tab according to what is read from the VM; null: no pill.</summary>
    private VmTabBadge? TabBadge(string key) => key switch
    {
        "services" when _Services is { Services.Count: > 0 } services => VmDetailTabRules.ServicesBadge(services.Services.Count),
        // The same figure as "Detected vulnerabilities · N" of the tab (developer profile); without a vulnerability, the software at risk
        // (end of support).
        "software" when _Software is { } software =>
            VmDetailTabRules.SoftwareBadge(software, SoftwareSheetRules.Findings(software).Count, VulnerabilityDisplay.Label(software.Risk)),
        "snapshots" when _SnapshotCount is { } snapshots => VmDetailTabRules.SnapshotsBadge(snapshots),
        "backups" when _BackupsRead => VmDetailTabRules.BackupsBadge(Plan, _LastBackup, DateTimeOffset.UtcNow, _BackupWarningHours, _BackupCriticalHours,
            _Guest?.Summary.Type == GuestType.Lxc),
        "firewall" when _Guest?.FirewallEnabled is { } on => VmDetailTabRules.FirewallBadge(on, _Guest.FirewallRules, _Guest.Summary.Type == GuestType.Lxc),
        _ => null
    };

    /// <summary>Displayed VM (datacenter, number): key of the tabs, which are recreated when the page moves to another VM.</summary>
    private (string Datacenter, int VmId) SheetKey => (_Guest!.Datacenter.Id, _Guest.Summary.VmId);

    private IReadOnlyList<(string, string)> Commands => VmDetailLabelRules.CliCommands(_Guest?.Summary.Type, _Guest?.Summary.Node, VmId);

    protected override async Task OnParametersSetAsync()
    {
        if (!Embedded && Tab is not null && VmDetailTabRules.DialogTabs.Contains(Tab))
            _PendingDialog = Tab;
        // Prerender (F5, typed address): the spinner only, the page is read once it is interactive. Tab change: nothing to read again,
        // the tab reads its data (the Refresh button, tasks and operations read the page again).
        if (!RendererInfo.IsInteractive || _LoadedKey == (DatacenterId, VmId))
            return;
        _LoadedKey = (DatacenterId, VmId);
        // Other VM of a chained item: the action of the address opens again.
        _ActionDone = false;
        // The datacenter only changes with the VM (LoadAsync): the page of another VM still displayed keeps its own, the tab receives a consistent pair.
        if (_Guest is null)
            _DatacenterRef = new DatacenterRef(DatacenterId, "", DatacenterProtection.Production);
        await LoadAsync();
    }

    protected override async Task OnInitializedAsync()
    {
        _Live.Changed += OnLiveChanged;
        _Hub.InventoryChanged += OnInventoryChanged;
        _Hub.TaskUpdated += OnTaskUpdated;
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        // Task launched outside the application (disk move, backup, migration by HA): no event signals it, its
        // running tasks are read again at the interval of the parameter as long as no banner is displayed (otherwise the log follows the task).
        var period = TimeSpan.FromSeconds(Math.Max(2, await _Settings.GetIntegerAsync(FicheVmSettings.TaskWatchSeconds)));
        if (_Disposed)
            return;
        _TaskWatch = new Timer(_ => _ = InvokeAsync(async () =>
        {
            if (_Guest is not null && _LockLoaded && _LockTask is null)
            {
                await RefreshLockAsync();
                await WatchSourceLockAsync();
            }
        }), null, period, period);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!Embedded && Action == "rename" && GuestSheetRules.ShouldOpenChainedDialog(_Guest, DatacenterId, VmId, _ActionDone) && !Locked && !_Access.IsViewingAs)
        {
            _ActionDone = true;
            await OpenRenameAsync(proposeFree: true, HealthSolutionRules.TakenNames(Taken));
        }

        // "Back up": its data read, the window (rendered just before) opens.
        if (_OpenBackup && _BackupDialog is not null)
        {
            _OpenBackup = false;
            await _BackupDialog.ShowAsync();
        }

        // ?tab=migration / ha / disks address: the window opens once the page is displayed, the address goes back to the summary; without a disk
        // to move (or without the function), the summary only, like its "Move the disks…" square.
        if (_PendingDialog is { } pending && _Guest is not null && GuestSheetRules.IsSameGuest(_Guest, DatacenterId, VmId))
        {
            _PendingDialog = null;
            _Navigation.NavigateTo(SheetUrl("summary"), replace: true);
            if (pending == "migration" && _CanSeeMigration)
                await OpenMigrationAsync();
            else if (pending == "ha")
                await OpenHaAsync();
            else if (pending == "disks" && GuestSheetRules.CanMoveDisks(_Guest))
                await OpenDisksAsync(new WindowPanel(GuestDisksDialog.Move));
            // "Force stop" of the toast of a failed clean shutdown: its confirmation, if the VM is still running.
            // Readable address "/paris/vm/compta2?shutdown": the confirmation of the same button, if the action is allowed.
            else if (VmDetailTabRules.PendingPower.TryGetValue(pending, out var power) && _Guest.Allows(Capabilities.VmPower) && _Guest.AllowedActions.Contains(power))
                await PowerAsync(power, fromAddress: true);
        }
    }

    /// <summary>
    ///     Reading token of the panels read separately (file systems): renewed by "Refresh" and after an action, never by a
    ///     refresh of the datacenter inventory (one agent/get-fsinfo per round otherwise).
    /// </summary>
    private object _RefreshToken = new();

    /// <summary>Intended reading (Refresh, action, return from a window): also reads the separately read panels again.</summary>
    private Task LoadAsync()
    {
        _RefreshToken = new object();
        return LoadSheetAsync();
    }

    /// <summary>Background re-reading (datacenter inventory, live state contradicted): the page only.</summary>
    private Task ReloadQuietlyAsync() => LoadSheetAsync();

    // Readings of the page (event of the hub, action, Refresh): one asked before the reading already shown is dropped.
    private readonly RequestSequence _SheetReads = new();
    private long _SheetShown;

    private async Task LoadSheetAsync()
    {
        var reading = _SheetReads.Next();
        _Loading = true;
        // Package update finished: its green bar disappears at this refresh.
        if (_PackageBar is { IsFinished: true })
            _PackageBar = null;
        StateHasChanged();
        var key = (DatacenterId, VmId);
        // Tasks read with the page, not after it: on first display, when the VM has a lock, or when the banner was already following a task.
        var sameVm = GuestSheetRules.IsSameGuest(_Guest, DatacenterId, VmId);
        var tasksTask = !sameVm || !_LockLoaded || _LockTask is not null || !string.IsNullOrEmpty(_Guest?.Summary.Lock)
            ? _Api.GetGuestTasksAsync(DatacenterId, VmId)
            : null;
        if (tasksTask is not null)
            _TasksRead = tasksTask;
        var guestTask = _Api.GetGuestAsync(DatacenterId, VmId);
        var dcTask = _Api.GetDatacenterAsync(DatacenterId);
        var guest = await guestTask;
        var dc = await dcTask;
        if (_SheetReads.IsCurrent(reading))
            _Loading = false;
        // Response of a reading that left before moving to another VM, or before the one already shown: the page is more recent than it.
        if (key != (DatacenterId, VmId) || reading < _SheetShown)
            return;
        _SheetShown = reading;
        _DatacenterUnknown = false;

        if (!guest.Success && dc.Error?.Code == ApiErrorCodes.NotFound)
        {
            // Address on an unknown datacenter ("/datacenters/inexistant/vms/213"): no "VM deleted" screen.
            // Same "not found" screen as a datacenter page: "Retry" would change nothing.
            _DatacenterUnknown = true;
            _Error = new ErrorDetail { Code = ApiErrorCodes.NotFound, Message = string.Format(CultureInfo.CurrentCulture, Messages.Ui_Route_DatacenterUnknown, DatacenterId) };
        }
        else if (!guest.Success || guest.Data is null)
        {
            _Error = guest.Error;
            if (guest.Error?.Code == ApiErrorCodes.NotFound)
            {
                // The VM disappears while it is being looked at (deletion launched from here or in Proxmox): the page stays at the same address
                // and becomes the "VM deleted" screen, without redirection.
                if (_Guest is not null)
                {
                    StopLockTimer();
                    (_Guest, _LockTask, _LockProgress, _PowerTask) = (null, null, null, null);
                    _DatacenterRef = new DatacenterRef(DatacenterId, "", DatacenterProtection.Production);
                }

                _Deletion = (await _Api.GetGuestDeletionAsync(DatacenterId, VmId)).Data;
            }

            // Deleted VM: the breadcrumb still names its datacenter ("Lab", not "Datacenter").
            if (dc.Data is { } gone)
            {
                _Ui.SetDatacenterName(gone.Id, gone.Name);
                if (_Deletion is { } deleted)
                    _Ui.SetGuestName(gone.Id, VmId, deleted.Name, null);
            }
        }
        else if (!dc.Success || dc.Data is null)
        {
            _Error = dc.Error;
        }
        else
        {
            var first = !GuestSheetRules.IsSameGuest(_Guest, guest.Data.Datacenter.Id, guest.Data.Summary.VmId);
            _Guest = guest.Data;
            _Deletion = null;
            _Datacenter = dc.Data;
            _DatacenterRef = new DatacenterRef(dc.Data.Id, dc.Data.Name, dc.Data.Protection);
            _Error = null;
            // Breadcrumb: "Inventory / <datacenter> / <VM>" rather than the identifiers of the address.
            _Ui.SetDatacenterName(dc.Data.Id, dc.Data.Name);
            _Ui.SetGuestName(dc.Data.Id, guest.Data.Summary.VmId, guest.Data.Summary.Name, guest.Data.Summary.Node);
            await _Access.EnsureLoadedAsync();
            await WatchLiveStateAsync();
            if (first)
                await LoadClientAsync(dc.Data.Id, guest.Data.Summary);
            // Moved to another VM during these readings: its page is already on the way, nothing of this one is applied to it.
            if (key != (DatacenterId, VmId) || _Disposed)
                return;
            _CanSeeMigration = guest.Data.Allows(Capabilities.VmMigrate) || _Access.ReadsWholeDatacenter(dc.Data.Id);
            if (first)
            {
                // Other VM (same page reused): banner and pills of the previous one forgotten.
                StopLockTimer();
                (_LockTask, _LockProgress, _LockLoaded, _SnapshotCount, _LastBackup, _BackupsRead, _BackupsKnown) = (null, null, false, null, null, false, null);
                _SnapshotList = null;
                (_Services, _DockerContainers, _PowerTask, _NotesOpen, _EndedPower) = (null, null, null, false, null);
                _PackageBar = null;
                (_Packages, _PackagesError, _DistOffer, _Software) = (null, null, null, null);
                (_LockInfo, _LockInfoRead, _RecentTasks, _BackupData, _Jobs) = (null, false, [], null, null);
                (_Relocated, _Evacuated) = (null, null);
                _HaWait.Cancel();
                _HaPending = null;
                _BackupWarningHours = await _Settings.GetIntegerAsync(FicheVmSettings.BackupWarningHours);
                _BackupCriticalHours = Math.Max(_BackupWarningHours, await _Settings.GetIntegerAsync(FicheVmSettings.BackupCriticalHours));
                if (key != (DatacenterId, VmId))
                    return;
                _ = InvokeAsync(LoadBadgesAsync);
            }

            _ = InvokeAsync(LoadEvacuatedAsync);
            if (first && guest.Data.Summary is { IsStopped: true, IsTemplate: false, Lock: null })
                _ = InvokeAsync(LoadRelocatedAsync);

            // IP card: those of the configuration right away, those of the agent as soon as it answers (a slow agent does not delay the page).
            var g = guest.Data.Summary;
            if (GuestIpRules.ReadsLive(g.Type, g.IsRunning, guest.Data.Agent))
            {
                if (first || _Addresses is not { Count: > 0 })
                    _Addresses = null;
                _ = InvokeAsync(LoadAddressesAsync);
            }
            else
                _Addresses = guest.Data.Addresses;

            _ = InvokeAsync(LoadServicesAsync);
            _ = InvokeAsync(LoadSoftwareAsync);
            _ = InvokeAsync(LoadPackagesAsync);
            if (first)
                _ = InvokeAsync(LoadDockerAsync);

            // Lock banner: with the tasks read at the same time as the page; otherwise read again if the VM has just taken a lock.
            if (tasksTask is not null)
                _ = InvokeAsync(() => RefreshLockAsync(tasksTask));
            else if (!string.IsNullOrEmpty(g.Lock))
                _ = InvokeAsync(RefreshLockAsync);
        }

        StateHasChanged();
    }

    /// <summary>Services of the VM according to the last test (pill, tab, Resources line); unreadable, nothing is shown.</summary>
    private async Task LoadServicesAsync()
    {
        if (_Guest is null)
            return;
        var key = (DatacenterId, VmId);
        var read = (await _Api.GetGuestServicesAsync(DatacenterId, VmId)).Data;
        if (key != (DatacenterId, VmId))
            return;
        _Services = read;
        StateHasChanged();
        await RereadStaleServicesAsync();
    }

    /// <summary>
    ///     "QEMU agent missing" kept from before the agent started while it already answers (addresses read by it): the reading is done again
    ///     once, instead of waiting for a click on Detect; the page updates by itself.
    /// </summary>
    private async Task RereadStaleServicesAsync()
    {
        var key = (DatacenterId, VmId);
        if (_Guest is not { } guest)
            return;
        if (_Services?.Error != Messages.Services_NoAgent)
            _ServicesRetried = null;
        var agentAnswers = guest.Agent == true && _Addresses is { Count: > 0 };
        if (!ServiceReadingRules.IsStaleNoAgent(_Services, guest.Summary.IsRunning, agentAnswers, _ServicesRetried == key))
            return;
        _ServicesRetried = key;
        var response = await _Api.RefreshGuestServicesAsync(DatacenterId, VmId);
        if (key != (DatacenterId, VmId) || response.Data is not { } read)
            return;
        _Services = read;
        StateHasChanged();
    }

    /// <summary>Software of the VM according to the last reading (Software tab and its pill).</summary>
    private async Task LoadSoftwareAsync()
    {
        var (dc, vm) = (DatacenterId, VmId);
        var response = await _Api.GetGuestSoftwareAsync(dc, vm);
        if ((dc, vm) != (DatacenterId, VmId))
            return;
        _Software = response.Data;
        StateHasChanged();
    }

    /// <summary>
    ///     "Read again" of the software: the update state (greyed out button, SELinux, agent) comes from this reading, it is read again with it;
    ///     without that the button stayed greyed out until the next reading.
    /// </summary>
    private async Task OnSoftwareRefreshedAsync(GuestSoftwareDto read)
    {
        // "Read again" of a VM left during the reading (tab recreated for the next one): its result is not that of the displayed page.
        if (!GuestSheetRules.IsSameGuest(_Guest, read.DatacenterId, read.VmId))
            return;
        _Software = read;
        await LoadPackagesAsync();
    }

    /// <summary>Package updates of the VM (⋯ menu, "reboot needed" pill); unreadable, the entry stays greyed out.</summary>
    private async Task LoadPackagesAsync()
    {
        var (dc, vm) = (DatacenterId, VmId);
        var response = await _Api.GetGuestPackagesStateAsync(dc, vm);
        if ((dc, vm) != (DatacenterId, VmId))
            return;
        (_Packages, _PackagesError) = (response.Data, response.Error?.Message);
        var offer = await _Api.GetDistUpgradeOfferAsync(dc, vm);
        if ((dc, vm) != (DatacenterId, VmId))
            return;
        _DistOffer = offer is { Success: true, Data.Offered: true } ? offer.Data : null;
        StateHasChanged();
    }

    /// <summary>"Upgrade the release" of the ⋯ menu: the window on this VM.</summary>
    private async Task OpenDistUpgradeAsync()
    {
        if (_DistDialog is not null && _Guest is not null)
            await _DistDialog.OpenAsync([new GuestTarget { DatacenterId = DatacenterId, VmId = VmId }]);
    }

    private bool _ReadingErrors;

    /// <summary>"Last errors": VM running, outside "view as", with the command right, and a QEMU agent or a container.</summary>
    private bool CanReadErrors(GuestSummary g) =>
        _Guest is { } guest && g.IsRunning && !_Access.IsViewingAs && guest.Allows(Capabilities.VmCommand) && (g.Type == GuestType.Lxc || guest.Agent == true);

    /// <summary>"Last errors": a confirmation (target, arming), the reading by the agent, then the output in a window with Copy.</summary>
    private async Task ReadErrorsAsync()
    {
        if (_ReadingErrors)
            return;
        var g = _Guest!.Summary;
        _ReadingErrors = true;
        try
        {
            // Under passkey, the connector requires the fingerprint of the exact command: the same as the one the API will run.
            var command = GuestErrorsRules.CommandFor(g.Type, _Guest.OsType ?? g.OsType, await _Settings.GetIntegerAsync(GuestCommandSettings.ErrorLines));
            var result = await _Runner.RunClientAsync(
                new ConfirmDialogRequest(T("Lire les dernières erreurs de {0} ?", g.Name),
                    T("Lit les dernières erreurs du journal par l'agent QEMU ou le conteneur, sans rien modifier."), T("Lire"),
                    Target: new OperationTarget(_DatacenterRef, Scope(g), Passkey: PasskeyPlan.ForGuestCommand(g.Type, g.VmId, command)), Icon: "bi-exclamation-octagon"),
                () => _Api.ReadGuestErrorsAsync(_DatacenterRef.Id, g.VmId), T("Dernières erreurs — {0}", g.Name), done: T("Dernières erreurs lues — {0}", g.Name));
            if (result is not null)
                await _Dialogs.ShowDetailAsync(T("Dernières erreurs — {0}", g.Name), string.IsNullOrWhiteSpace(result.Output) ? T("Aucune erreur dans le journal.") : result.Output);
        }
        finally
        {
            _ReadingErrors = false;
        }
    }

    /// <summary>"Run a command" of the ⋯ menu: the window on this VM.</summary>
    private async Task OpenAppInstallAsync()
    {
        if (_AppInstallDialog is not null)
            await _AppInstallDialog.ShowAsync();
    }

    private async Task OpenCommandAsync()
    {
        if (_CommandDialog is not null)
            await _CommandDialog.ShowAsync();
    }

    /// <summary>"Update the packages" of the ⋯ menu (and of the Software tab): the window on this VM.</summary>
    private async Task OpenPackagesAsync()
    {
        if (_PackagesDialog is not null && _Guest is not null)
            await _PackagesDialog.OpenAsync([new GuestTarget { DatacenterId = DatacenterId, VmId = VmId }]);
    }

    /// <summary>
    ///     "Update openssl" (or "Install KB5068861") of the detail of a vulnerability, Software tab: the window on this package and those of
    ///     its source (or these KBs), towards the version that fixes.
    /// </summary>
    private async Task OpenPackageAsync(FixDto fix)
    {
        if (_PackagesDialog is not null && _Guest is not null && fix.Package is { } package)
            await _PackagesDialog.OpenForPackageAsync([new GuestTarget { DatacenterId = DatacenterId, VmId = VmId }], package, fix.Version, fix.Packages, fix.Fixed);
    }

    /// <summary>Docker containers of the VM, from the list of all hosts (kept by the API); unreadable or without the right: no button.</summary>
    private async Task LoadDockerAsync()
    {
        var (dc, vm) = (DatacenterId, VmId);
        var response = await _Api.GetDockerContainersAsync();
        if ((dc, vm) != (DatacenterId, VmId) || response.Data is not { } containers)
            return;
        _DockerContainers = containers.Count(c => c.DatacenterId == dc && c.VmId == vm);
        StateHasChanged();
    }

    /// <summary>Addresses of the IP card read by the agent; unreadable, those of the configuration (already on the page).</summary>
    private async Task LoadAddressesAsync()
    {
        var key = (DatacenterId, VmId);
        var response = await _Api.GetGuestAddressesAsync(DatacenterId, VmId);
        if (key != (DatacenterId, VmId))
            return;
        _Addresses = response is { Success: true, Data: { } addresses } ? addresses : _Guest?.Addresses ?? [];
        StateHasChanged();
        await RereadStaleServicesAsync();
    }

    /// <summary>Pills of the Snapshots and Backups tabs: read in the background, without delaying the page.</summary>
    private async Task LoadBadgesAsync()
    {
        var key = (DatacenterId, VmId);
        var snapshotsTask = _Api.GetSnapshotsAsync(DatacenterId, VmId);
        var backupsTask = _Api.GetBackupsAsync(DatacenterId, VmId);
        var snapshots = await snapshotsTask;
        if (key != (DatacenterId, VmId))
            return;
        _SnapshotCount = snapshots is { Success: true, Data: { } list } ? list.Count : null;
        _SnapshotList = snapshots.Success ? snapshots.Data : null;
        StateHasChanged();
        var backups = await backupsTask;
        if (key != (DatacenterId, VmId))
            return;
        _BackupsRead = backups.Success;
        OnBackupsChanged(backups.Success ? backups.Data : null);
        StateHasChanged();
        await LoadJobsAsync();
    }

    /// <summary>
    ///     Scheduled backups of the datacenter ("not covered" pill, "Outside any scheduled backup" of the header, tab); a refused
    ///     reading keeps its reason ("cannot be checked", never "none").
    /// </summary>
    private void OnJobsChanged(BackupJobsDto jobs) => _Jobs = jobs;

    /// <summary>Backups read (in the background, or read again by the tab after a deletion): the "Backup …" pill follows.</summary>
    private void OnBackupsChanged(GuestBackupsDto? data)
    {
        _BackupsKnown = data;
        _LastBackup = data?.Backups.Where(b => !b.OfEarlierGuest).Select(b => (DateTimeOffset?)b.Created).Max();
    }

    private async Task LoadJobsAsync()
    {
        if (!ReadsJobs)
            return;
        var key = (DatacenterId, VmId);
        var read = await _Api.GetBackupJobsAsync(DatacenterId);
        if (key != (DatacenterId, VmId))
            return;
        _Jobs = read.Data ?? new BackupJobsDto { Error = read.Error?.Message ?? Messages.Error_Network_Connection };
        StateHasChanged();
    }

    private Task RefreshLockAsync() => RefreshLockAsync(null);

    /// <summary>
    ///     Lock read at the source when the VM is locked: task holding it (node backup job included), or leftover lock and its
    ///     cause. A leftover lock already read is not read again at each watch round; its window opens by itself once per visit.
    /// </summary>
    private async Task RefreshLockInfoAsync(IReadOnlyList<TaskDto> tasks)
    {
        _RecentTasks = tasks;
        var lockName = _Guest?.Summary.Lock;
        if (!GuestLockRules.IsBusyLock(lockName) && _LockTask is null)
        {
            _LockInfo = null;
            return;
        }

        if (_LockInfo is { Stale: true } stale && _LockTask is null && stale.Lock == lockName)
            return;
        var key = (DatacenterId, VmId);
        var read = await _Api.GetGuestLockAsync(DatacenterId, VmId);
        if (!read.Success || key != (DatacenterId, VmId))
            return;
        (_LockInfo, _LockInfoRead) = (read.Data, true);
        if (_LockInfo is { Stale: true, Lock: "migrate" } && await _Api.GetKeptRelocationsAsync() is { Success: true, Data: { } kept })
            _Relocated = RelocationRules.KeptCopy(kept, DatacenterId, VmId);
        // The leftover lock window opens on a click on the "Stale lock ›" pill, never by itself when the page loads.
    }

    /// <summary>Evacuation note of this VM (the same reading as the "Evacuated" tile of the Inventory): "Evacuated from pve2" pill and "Bring back".</summary>
    private EvacuatedGuestDto? _Evacuated;

    /// <summary>Why the original node cannot take this VM back (node down, not enough RAM…); null: it can come back.</summary>
    private string? _ReturnRefusal;

    /// <summary>Stopped VM without a lock: the copy left after a way back has none, only the list of kept VMs tells it.</summary>
    private async Task LoadRelocatedAsync()
    {
        var key = (DatacenterId, VmId);
        if (await _Api.GetKeptRelocationsAsync() is not { Success: true, Data: { } kept } || key != (DatacenterId, VmId))
            return;
        _Relocated = RelocationRules.KeptCopy(kept, DatacenterId, VmId);
        StateHasChanged();
    }

    private async Task LoadEvacuatedAsync()
    {
        var key = (DatacenterId, VmId);
        // Reading of the whole datacenter only (the API refuses it otherwise, refusal traced in the log).
        await _Access.EnsureLoadedAsync();
        if (!_Access.ReadsWholeDatacenter(DatacenterId))
        {
            (_Evacuated, _ReturnRefusal) = (null, null);
            return;
        }

        var read = await _Api.GetEvacuatedGuestsAsync(DatacenterId);
        if (key != (DatacenterId, VmId))
            return;
        _Evacuated = read.Success ? read.Data?.FirstOrDefault(e => e.VmId == VmId) : null;
        // The "Bring back" preview of the original node says whether this VM can return there: otherwise "Bring back" is greyed out with the reason.
        _ReturnRefusal = null;
        if (_Evacuated is { } note && await _Api.PreviewToolAsync(DatacenterId, ToolIds.ReturnGuests, note.SourceNode, false) is { Success: true, Data: { } preview }
            && key == (DatacenterId, VmId) && preview.Items.FirstOrDefault(i => i.VmId == VmId) is { Applicable: false } refused)
            _ReturnRefusal = string.IsNullOrWhiteSpace(refused.Reason) ? T("{0} ne peut pas la reprendre pour le moment.", note.SourceNode) : refused.Reason;
        StateHasChanged();
    }

    /// <summary>"Bring back": this VM only goes back to its original node (the node's "Bring back" tool, limited to it), usual confirmation and arming.</summary>
    private async Task ReturnEvacuatedAsync()
    {
        if (_Guest is null || _Evacuated is not { } note)
            return;
        var g = _Guest.Summary;
        var job = await _Runner.RunJobAsync(
            new ConfirmDialogRequest(T("Ramener {0} sur {1}", g.Name, note.SourceNode),
                T("La VM repart de {0} vers {1}, d'où une maintenance l'avait évacuée.", note.CurrentNode, note.SourceNode),
                T("Ramener"), Icon: CommandIcons.Start,
                Target: new OperationTarget(_DatacenterRef, Scope(g), Passkey: PasskeyPlan.ForGuestsTool(ToolIds.ReturnGuests, [(g.Type, g.VmId)]).WithHa([g]))),
            () => _Api.ApplyToolAsync(DatacenterId, ToolIds.ReturnGuests,
                new ToolApplyRequest { Items = [new ToolTarget { VmId = VmId }], Choice = note.SourceNode }),
            T("Ramener — {0}", g.Name));
        if (job is not null)
            await LoadAsync();
    }

    private async Task OpenStaleAsync()
    {
        if (_StaleDialog is not null)
            await _StaleDialog.ShowAsync();
    }

    private async Task OpenOperationsAsync()
    {
        if (_OperationsDialog is not null)
            await _OperationsDialog.ShowAsync();
    }

    private async Task ShowTaskLogAsync(TaskDto task)
    {
        if (_LogDialog is not null)
            await _LogDialog.ShowAsync(task);
    }

    /// <summary>Lock removed (or free on re-reading): the page is read again, buttons open up again.</summary>
    private async Task OnUnlockedAsync()
    {
        _LockInfo = null;
        await LoadAsync();
    }

    // "Back up" of the header: the window of the Backups tab, its storages and settings read on click.
    private GuestBackupsDto? _BackupData;
    private GuestBackupDialog? _BackupDialog;
    private bool _OpenBackup;

    // A template is backed up too (Proxmox accepts it, the Inventory bulk bar already included it): only the function counts.
    private bool CanBackup => _Guest is { } guest && guest.Allows(Capabilities.VmBackups);

    private async Task OpenBackupAsync()
    {
        _Busy = true;
        var read = await _Api.GetBackupsAsync(DatacenterId, VmId);
        _Busy = false;
        if (!read.Success || read.Data is null)
        {
            _Toasts.ShowError(read.Error, T("Sauvegardes de la VM illisibles"));
            return;
        }

        (_BackupData, _OpenBackup) = (read.Data, true);
        StateHasChanged();
    }

    // "Connect to Docker" of the "…" menu: the window of the Docker page, VM address already filled in.
    private DockerConnectDialog? _DockerConnect;
    private string _DockerKey = "";

    private async Task OpenDockerConnectAsync()
    {
        _More?.Close();
        if (_Guest is null || _DockerConnect is null)
            return;
        var overview = await _Api.GetDockerAsync();
        if (!overview.Success || overview.Data is not { } docker)
        {
            _Toasts.ShowError(overview.Error, T("Page Docker illisible"));
            return;
        }

        var g = _Guest.Summary;
        _DockerKey = docker.PublicKey;
        var existing = docker.Hosts.FirstOrDefault(h => h.DatacenterId == DatacenterId && h.VmId == VmId);
        var address = VmDetailLabelRules.FirstIpv4(_Addresses ?? _Guest.Addresses);
        await _DockerConnect.OpenAsync(existing, DatacenterId, _DatacenterRef.Name, _DatacenterRef.Protection, VmId, g.Name, address, docker.StacksDir, docker.PublicKey);
    }

    private async Task OnDockerConnectedAsync(DockerHostDto host) => await LoadDockerAsync();

    private Task StopRunningBackupAsync() => BackupHolding is { } backup ? StopBackupAsync(backup) : Task.CompletedTask;

    /// <summary>
    ///     Lock set or lifted outside wilco while the page is open (scheduled backup job, without a VM no. in its task):
    ///     read again at the source at each watch round, the page is read again when it changes (buttons greyed out or reopened).
    /// </summary>
    private async Task WatchSourceLockAsync()
    {
        if (_Guest is null || _LockTask is not null)
            return;
        if (GuestLockRules.IsBusyLock(_Guest.Summary.Lock))
        {
            if (_LockInfoRead && _LockInfo is null)
                await LoadAsync();
            return;
        }

        var read = await _Api.GetGuestLockAsync(DatacenterId, VmId);
        if (read is { Success: true, Data: not null })
            await LoadAsync();
    }

    /// <summary>"Stop the backup": confirmation (datacenter and arming), then stop of the vzdump task that holds the VM.</summary>
    private async Task StopBackupAsync(TaskDto backup)
    {
        if (_Guest is null)
            return;
        var g = _Guest.Summary;
        _Busy = true;
        try
        {
            await _Runner.RunAsync(
                new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Lock_StopTitle, g.Name), Messages.Ui_Lock_StopMessage,
                    Messages.Ui_Lock_StopConfirm, Danger: true, Icon: CommandIcons.Interrupt,
                    Target: new OperationTarget(_DatacenterRef, Scope(g),
                        Passkey: PasskeyPlan.ForCode(OperationCodes.ForStopTask("vzdump", g.VmId.ToString(CultureInfo.InvariantCulture), isContainer: g.Type == GuestType.Lxc))),
                    Tone: ActionTone.Red),
                () => _Api.StopTaskAsync(backup.DatacenterId, backup.Upid), $"{Messages.Ui_Lock_StopConfirm} — {g.Name}");
        }
        finally
        {
            _Busy = false;
        }
    }

    /// <summary>Request to HA finished: time until which the banner waits for the real migration.</summary>
    private DateTimeOffset? _HaWaitUntil;

    /// <summary>
    ///     Task that locks the VM (the most recent one running) and its progress; read again at the pace of the log as long as it runs.
    ///     <paramref name="read" />: tasks already read with the page; otherwise read again, and the summary list takes them up.
    /// </summary>
    private async Task RefreshLockAsync(Task<ApiResponse<IReadOnlyList<TaskDto>>>? read)
    {
        _LockLoaded = true;
        var key = (DatacenterId, VmId);
        var tasks = await (read ?? _Api.GetGuestTasksAsync(DatacenterId, VmId));
        // Tasks of a VM left in the meantime (page reused): never applied to the next one.
        if (!tasks.Success || key != (DatacenterId, VmId) || _Disposed)
            return;
        if (read is null)
            _TasksRead = Task.FromResult(tasks);
        // Package update in progress (local task, returned with the VM's tasks): its bar as soon as the page opens.
        var updating = (tasks.Data ?? []).FirstOrDefault(t => !t.IsFinished && PackageBarRules.IsUpdateOf(t, DatacenterId, VmId));
        if (updating is not null)
            _PackageBar = updating;
        else if (_PackageBar is { IsFinished: false })
            _PackageBar = null;
        var task = GuestSheetRules.LockingTask(tasks.Data ?? []);
        if (task?.Upid != _LockTask?.Upid)
            _LockProgress = null;
        _LockTask = task;
        // Shutdown, start or reboot finished (here or in Proxmox): the page is read again, buttons according to the new state.
        var previousPower = _PowerTask;
        _PowerTask = GuestSheetRules.PowerTask(tasks.Data ?? []);
        // End already pushed live (Proxmox's list lagging): the task is finished, no longer "in progress".
        if (_PowerTask is not null && _EndedPower?.Upid == _PowerTask.Upid)
            _PowerTask = null;
        if (previousPower is not null && _PowerTask is null)
        {
            // End of a start: Proxmox's list still says "stopped" for a second; the page keeps the finished task until the new state.
            // Its outcome (list read again, or end pushed live): finished in failure, nothing is kept (GuestSheetRules.Settling).
            var ended = (tasks.Data ?? []).FirstOrDefault(t => t.Upid == previousPower.Upid && t.IsFinished)
                        ?? (_EndedPower?.Upid == previousPower.Upid ? _EndedPower : null) ?? previousPower;
            _SettlingPower = (ended, DateTimeOffset.UtcNow);
            _ = InvokeAsync(LoadAsync);
        }
        await RefreshLockInfoAsync(tasks.Data ?? []);
        if (key != (DatacenterId, VmId) || _Disposed)
            return;
        if (task is null)
        {
            StopLockTimer();
            StateHasChanged();
            return;
        }

        await RefreshProgressAsync();
        await StartLockTimerAsync();
    }

    private async Task RefreshProgressAsync()
    {
        if (_LockTask is not { } task)
            return;
        var log = await _Api.GetTaskLogAsync(task.DatacenterId, task.Upid);
        // Banner moved to another task (or to another VM) during the reading: this log is no longer its own.
        if (_LockTask?.Upid != task.Upid || _Disposed)
            return;
        if (log is { Success: true, Data: { } data })
        {
            if (data.State != TaskState.Running)
            {
                // Request to HA finished: the real migration starts a few seconds later; the banner stays and watches for it (2 min at most).
                if (GuestSheetRules.IsHaRequest(task.Type) && data.State == TaskState.Ok)
                {
                    _HaWaitUntil ??= DateTimeOffset.UtcNow.AddMinutes(2);
                    if (DateTimeOffset.UtcNow < _HaWaitUntil)
                    {
                        var tasks = await _Api.GetGuestTasksAsync(DatacenterId, VmId);
                        if (tasks.Success && GuestSheetRules.LockingTask(tasks.Data ?? []) is { } next && next.Upid != task.Upid)
                            (_LockTask, _LockProgress, _HaWaitUntil) = (next, null, null);
                        StateHasChanged();
                        return;
                    }
                }

                // Task finished: no more banner, the page is read again (lock lifted, node changed after a migration).
                _HaWaitUntil = null;
                _LockTask = null;
                _LockProgress = null;
                StopLockTimer();
                await LoadAsync();
                await LoadBadgesAsync();
                return;
            }

            _LockProgress = TaskProgressParser.Parse(data.Lines, DateTimeOffset.UtcNow - task.StartedAt);
        }

        StateHasChanged();
    }

    private async Task StartLockTimerAsync()
    {
        if (_LockTimer is not null)
            return;
        var period = TimeSpan.FromSeconds(Math.Max(1, await _Settings.GetIntegerAsync(TasksSettings.LogRefreshSeconds)));
        if (_Disposed || _LockTimer is not null)
            return;
        _LockTimer = new Timer(_ => _ = InvokeAsync(RefreshProgressAsync), null, period, period);
    }

    private void StopLockTimer()
    {
        _LockTimer?.Dispose();
        _LockTimer = null;
    }

    private async Task ShowLockTaskAsync()
    {
        if (_LockTask is not null && _LogDialog is not null)
            await _LogDialog.ShowAsync(_LockTask);
        else
            SelectTab("tasks");
    }


    private string SheetUrl(string key) => AppLinks.Guest(DatacenterId, VmId, key == "summary" ? null : key);

    private void SelectTab(string key)
    {
        _More?.Close();
        _FocusSnapshotName = false;
        // Embedded: the tab stays internal, the address of the host page does not change.
        if (Embedded)
            _EmbeddedTab = key == "summary" ? null : key;
        else
            _Navigation.NavigateTo(SheetUrl(key), replace: true);
    }

    // "Snapshot" of the header: Snapshots tab, cursor in the name (the most common action before a trial).
    private bool _FocusSnapshotName;

    private void OpenSnapshot()
    {
        SelectTab("snapshots");
        _FocusSnapshotName = true;
    }

    /// <summary>Previous page (inventory: its kept state is restored); opened directly, back to the inventory.</summary>
    /// <summary>VM's client: the one whose pool holds it on this datacenter, among those the person sees; none without the Clients space.</summary>
    private async Task LoadClientAsync(string datacenterId, GuestSummary guest)
    {
        _Client = null;
        if (!string.IsNullOrEmpty(guest.Pool) && _Access.Has(Capabilities.ClientsView)
            && (await _Api.GetVisibleClientsAsync()).Data is { } clients)
            _Client = PaletteCatalog.ClientOf(clients, datacenterId, guest.Pool);
        if (_Client is not null)
            _Ui.SetClientName(_Client.Code, _Client.Name);
        _Ui.SetGuestClient(datacenterId, guest.VmId, _Client?.Code ?? "");
    }

    private void GoBack()
    {
        if (NavigationTrail.IsInventory(_History.Previous ?? "/inventory"))
            _InventoryReturn.RequestRestore();
        _History.Back("/inventory");
    }

    /// <summary>Reason that greys out "Migrate": the function to act is required, the right to read the plan is not enough.</summary>
    private string? MigrateWhy => _Guest is null || !_Guest.Allows(Capabilities.VmMigrate)
        ? T("Il faut la fonction « {0} » sur cette VM", Messages.Function_VmMigrate)
        : _Access.IsViewingAs ? T("Lecture seule (voir comme)") : null;

    private async Task OpenMigrationAsync()
    {
        if (MigrateWhy is not null)
            return;
        if (_MigrationDialog is not null)
            await _MigrationDialog.ShowAsync();
    }

    /// <summary>"Relocate": to another datacenter, plan read again at each opening.</summary>
    private async Task OpenDefenderAsync()
    {
        if (_DefenderDialog is not null)
            await _DefenderDialog.ShowAsync();
    }

    private async Task OpenRelocationAsync()
    {
        if (_RelocationDialog is not null)
            await _RelocationDialog.ShowAsync();
    }

    /// <summary>Disks tile: the window of everything that changes there, unfolded on the action of the clicked button; null: the list alone.</summary>
    private Task OpenDisksAsync(WindowPanel? panel) => _DisksDialog?.OpenAsync(panel) ?? Task.CompletedTask;

    private Task OpenNetworksAsync(WindowPanel? panel) => _NetworksDialog?.OpenAsync(panel) ?? Task.CompletedTask;

    /// <summary>New name shown right away (header, breadcrumb), even if the page read again still gives the old one.</summary>
    private void ApplyName(string name)
    {
        if (_Guest is null)
            return;
        // The breadcrumb reads the name from UiState: without that it keeps the old one until reload.
        _Ui.SetGuestName(_DatacenterRef.Id, _Guest.Summary.VmId, name);
        if (_Guest.Summary.Name != name)
            _Guest = _Guest with { Summary = _Guest.Summary with { Name = name } };
    }

    /// <summary>Name changed: the page is read again, then the next VM of the item (if there is one) opens on "Rename".</summary>
    private async Task RenamedAsync(string name)
    {
        await LoadAsync();
        ApplyName(name);
        if (HealthSolutionRules.NextGuestUrl(DatacenterId, Action, Next, [.. HealthSolutionRules.TakenNames(Taken), name]) is { } url)
            _Navigation.NavigateTo(url);
    }

    /// <summary><paramref name="proposeFree" />: arrival from Health ("Same name"), a free name is proposed.</summary>
    private async Task OpenRenameAsync(bool proposeFree = false, IReadOnlyList<string>? taken = null)
    {
        if (_RenameDialog is not null)
            await _RenameDialog.ShowAsync(proposeFree, taken);
    }

    /// <summary>"Eject all" of the "…" menu: a confirmation (target and arming), then the ISOs of all drives removed.</summary>
    private async Task EjectAllAsync()
    {
        if (_Guest is null)
            return;
        var g = _Guest.Summary;
        var loaded = IsoRules.Loaded(_Guest.Disks);
        var result = await _Runner.RunAsync(
            new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Cd_EjectAllTitle, g.Name),
                ObjectList.Lines(loaded.Select(d => NewVmRules.IsoName($"{d.Storage}:{d.Volume}"))),
                Messages.Ui_Cd_Eject, Target: new OperationTarget(_DatacenterRef, Scope(g), Passkey: Passkey(g, AuditActions.Cdrom)), Icon: "bi-eject"),
            () => _Api.SetCdromAsync(DatacenterId, g.VmId, new GuestCdromRequest()), T("CD — {0}", g.Name));
        if (result is not null)
            await LoadAsync();
    }

    /// <summary>Protect or remove the protection: a confirmation with the targeted datacenter and the arming, then the page read again.</summary>
    private async Task ToggleProtectionAsync()
    {
        if (_Guest is null)
            return;
        var g = _Guest.Summary;
        var on = !_Guest.Protected;
        var label = on ? T("Protéger") : T("Retirer la protection");
        var result = await _Runner.RunAsync(
            new ConfirmDialogRequest(on ? T("Protéger {0}", g.Name) : T("Retirer la protection de {0}", g.Name),
                on ? T("Proxmox refusera de la supprimer et de la restaurer par-dessus, jusqu'au retrait de la protection.")
                    : T("La VM pourra de nouveau être supprimée ou restaurée par-dessus."),
                label, Target: new OperationTarget(_DatacenterRef, Scope(g), Passkey: Passkey(g, AuditActions.GuestProtection)), Icon: on ? CommandIcons.Protect : CommandIcons.Unprotect),
            () => _Api.SetProtectionAsync(DatacenterId, g.VmId, on), T("{0} — {1}", label, g.Name));
        if (result is not null)
            await LoadAsync();
    }

    /// <summary>"Convert to template": a window (target, arming, name to retype since there is no way back), then the page read again.</summary>
    private async Task ConvertToTemplateAsync()
    {
        if (_Guest is null)
            return;
        var g = _Guest.Summary;
        var label = T("Convertir en template");
        var result = await _Runner.RunAsync(
            new ConfirmDialogRequest(T("Convertir {0} en template", g.Name),
                T("Elle ne démarrera plus : on la clone pour créer des VM. Sans retour, d'où le nom à retaper."), label, Danger: true,
                HeavyTargetName: g.Name, Target: new OperationTarget(_DatacenterRef, Scope(g), Passkey: Passkey(g, AuditActions.TemplateConvert)), Icon: CommandIcons.ConvertToTemplate),
            () => _Api.ConvertToTemplateAsync(DatacenterId, g.VmId, g.Name), T("{0} — {1}", label, g.Name));
        if (result is not null)
            await LoadAsync();
    }

    // Deleted VM: the deletion read in the log (null: unknown, or without the log right).
    private GuestDeletionDto? _Deletion;

    private async Task OpenCloneAsync()
    {
        if (_CloneDialog is not null)
            await _CloneDialog.ShowAsync();
    }

    private async Task OpenHaAsync()
    {
        // Proxmox has not confirmed the last change yet: the window would open on the old state.
        if (_HaDialog is not null && _HaPending is null)
            await _HaDialog.ShowAsync();
    }

    // HA change awaiting confirmation from Proxmox (state re-read): the tile says "in progress", the window stays closed.
    private HaExpectation? _HaPending;
    private readonly CtsSlot _HaWait = new();

    private Task WaitHaAsync((string Datacenter, int VmId) sheet, HaExpectation expected)
    {
        // Change made on the VM shown before: it says nothing of this one.
        if (sheet != (DatacenterId, VmId))
            return Task.CompletedTask;
        var wait = _HaWait.Renew();
        _HaPending = expected;
        StateHasChanged();
        // The re-reading runs separately: the window closes and the page is read again without waiting for it.
        _ = InvokeAsync(() => PollHaAsync(expected, wait));
        return Task.CompletedTask;
    }

    private async Task PollHaAsync(HaExpectation expected, CancellationToken wait)
    {
        var key = (DatacenterId, VmId);
        var seconds = (int)Math.Clamp(await _Settings.GetIntegerAsync(TasksSettings.LogRefreshSeconds), 1, 60);
        try
        {
            while (!wait.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), wait);
                var read = await _Api.GetGuestAsync(DatacenterId, VmId, wait);
                if (wait.IsCancellationRequested || key != (DatacenterId, VmId))
                    return;
                // Missed reading: retried until the deadline; past the deadline, the page shows what Proxmox says, confirmed or not.
                if (read is { Success: true, Data: { } guest } && HaConfirmation.Confirmed(expected, guest.HaManaged, guest.HaState, guest.HaGroup))
                    break;
                if (HaConfirmation.Expired(expected, DateTimeOffset.UtcNow, seconds))
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (_HaWait.Token == wait)
        {
            _HaPending = null;
            StateHasChanged();
            await LoadAsync();
        }
    }

    /// <summary>Operation launched (migration, snapshot, disk move): page read again, banner and pills too.</summary>
    private async Task OnOperationDoneAsync()
    {
        await LoadAsync();
        await RefreshLockAsync();
    }

    private void OnArmingChanged(ArmingStatusDto status)
    {
        if (_Datacenter is not null)
            _Datacenter = _Datacenter with { Arming = status };
    }

    private static string StateTitle(GuestSummary g, string? status, string? lockLabel) => VmDetailLabelRules.StateTitle(g, status, lockLabel);

    private string? PowerTitle(PowerAction action) => (Locked ? StaleReason : RestoreCut && action == PowerAction.Start ? RestoreCutReason : null) ?? VmDetailLabelRules.PowerTitle(action, Locked, PowerShown?.Type, _Access.IsViewingAs, _Guest);

    private Task PowerAsync(PowerAction action) => PowerAsync(action, fromAddress: false);

    private async Task PowerAsync(PowerAction action, bool fromAddress)
    {
        if (_Guest is null)
            return;
        // Pending config changes: Reboot opens its window (list, Keep current, arming) instead of the confirmation.
        if (action == PowerAction.Reboot && _Guest.PendingConfig is { Changes.Count: > 0 } && _RebootDialog is not null)
        {
            await _RebootDialog.ShowAsync();
            return;
        }

        _Busy = true;
        try
        {
            await RunPowerAsync(_Runner, _Api, _DatacenterRef, _Guest.Summary, action, fromAddress: fromAddress,
                warning: action == PowerAction.Start && RollbackHalfway ? Messages.Guest_RollbackHalfway : null);
        }
        finally
        {
            _Busy = false;
        }
    }

    /// <summary>
    ///     A power action on a VM (page, inventory row, console window): confirmation (name to retype for a
    ///     forced stop or a reset), arming, call, toast and task follow-up. Null if nothing was launched.
    /// </summary>
    /// <remarks>
    ///     <paramref name="retryOf" />: "Retry" of the page of a failed operation, the relaunched no., noted in the audit.
    ///     <paramref name="fromAddress" />: action asked by the address of the page, always confirmed.
    ///     <paramref name="warning" />: what to know before this action, always confirmed too.
    /// </remarks>
    internal static Task<OperationResult?> RunPowerAsync(GuestActionRunner runner, IProxmoxApiClient api, DatacenterRef datacenter, GuestSummary g,
        PowerAction action, string? retryOf = null, bool fromAddress = false, string? warning = null)
    {
        var label = ActionWords.Of(action);
        // Test datacenter: Start goes in one click, toast and banner only.
        if (warning is null && GuestPowerRules.StartsInOneClick(action, datacenter.Protection, fromAddress))
            return runner.RunNowAsync(() => api.PowerAsync(datacenter.Id, g.VmId, action, null, retryOf), $"{label} — {g.Name}");
        // A single window template: the title already says "Start compta2", no repeat below; only the warnings remain.
        return runner.RunAsync(
            new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Title, label, g.Name),
                action == PowerAction.Shutdown ? Messages.Ui_Power_ShutdownChoiceInfo : warning ?? ActionWords.Warning(action), label,
                Danger: ActionWords.Danger(action),
                Target: new OperationTarget(datacenter, Scope(g), Passkey: PasskeyPlan.ForPower(action, g.Type, g.VmId)), Icon: ActionWords.Icon(action),
                Tone: ActionWords.Tone(action), ShutdownChoice: action == PowerAction.Shutdown),
            () => api.PowerAsync(datacenter.Id, g.VmId, action, runner.ChosenShutdown, retryOf),
            $"{label} — {g.Name}");
    }

    /// <summary>"N pending config changes ›" of the Resources frame: the Reboot window.</summary>
    private async Task OpenRebootAsync()
    {
        if (_RebootDialog is not null)
            await _RebootDialog.ShowAsync();
    }

    /// <summary>▾ menu of Snapshot: the window of the chosen action on this VM.</summary>
    private async Task OpenSnapshotLastAsync(SnapshotLastAction action)
    {
        if (_SnapshotLastDialog is not null)
            await _SnapshotLastDialog.ShowAsync(_DatacenterRef, [new GuestTarget { DatacenterId = DatacenterId, VmId = VmId }], action);
    }

    /// <summary>QEMU agent enabled or disabled on a running VM: the "Restart now / Later / Cancel" window.</summary>
    private async Task OpenAgentAsync(bool enable)
    {
        if (_AgentDialog is not null)
            await _AgentDialog.ShowAsync(enable);
    }

    internal static string Scope(GuestSummary g) => VmDetailLabelRules.Scope(g);

    /// <summary>What the passkey signs for actions done together on this guest (one operation per action).</summary>
    internal static PasskeyPlan Passkey(GuestSummary g, params string[] audits) => PasskeyPlan.ForGuest(g.Type, g.VmId, audits);

    /// <summary>What the passkey signs for a single action among these (according to the window's choice).</summary>
    internal static PasskeyPlan PasskeyAny(GuestSummary g, params string[] audits) => PasskeyPlan.ForGuestAny(g.Type, g.VmId, audits);

    // Running/stopped state followed live: subscription to this VM (even stopped), re-reading when the reading contradicts the page.
    private LiveWatch? _LiveWatch;
    private (string Datacenter, int VmId)? _LiveKey;
    private DateTimeOffset? _LiveContradictionAt;
    private DateTimeOffset? _LiveReloadedAt;

    /// <summary>Page left: a reading still in flight no longer subscribes to live updates and no longer creates a timer.</summary>
    private bool _Disposed;

    private async Task WatchLiveStateAsync()
    {
        var key = (DatacenterId, VmId);
        if (_LiveKey == key)
            return;
        _LiveKey = key;
        _LiveContradictionAt = null;
        var previous = _LiveWatch;
        _LiveWatch = await _Live.WatchAsync([LiveTarget.ForGuest(DatacenterId, VmId)]);
        if (previous is not null)
            await previous.DisposeAsync();
        if (_Disposed && _LiveWatch is { } late)
        {
            _LiveWatch = null;
            await late.DisposeAsync();
        }
    }

    private void OnLiveChanged(string datacenterId)
    {
        if (datacenterId != DatacenterId)
            return;
        _ = InvokeAsync(() =>
        {
            if (_Guest is not { } guest || _Loading)
                return;
            var samples = _Live.Samples(datacenterId);
            var latest = samples.Count > 0 ? samples[^1] : null;
            if (!GuestLiveStateRules.Contradicts(guest.Summary.IsRunning, guest.Summary.Node, latest, VmId))
            {
                _LiveContradictionAt = null;
                return;
            }

            if (_LiveContradictionAt is null)
            {
                _LiveContradictionAt = latest!.At;
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (GuestLiveStateRules.ShouldReload(_LiveContradictionAt, latest!.At, _LiveReloadedAt, now))
            {
                (_LiveContradictionAt, _LiveReloadedAt) = (null, now);
                _ = InvokeAsync(ReloadQuietlyAsync);
            }
        });
    }

    private void OnInventoryChanged(string datacenterId)
    {
        if (datacenterId == DatacenterId)
            _ = InvokeAsync(ReloadQuietlyAsync);
    }

    /// <summary>Task of this VM that starts or finishes (launched here): banner read again; a finished task also reads the pills again.</summary>
    private void OnTaskUpdated(TaskDto task)
    {
        if (task.DatacenterId != DatacenterId || task.TargetId != VmId.ToString(CultureInfo.InvariantCulture))
            return;
        if (task.IsLocal)
        {
            // Package update: its bar follows the pushed progress; finished, it stays (green) until the refresh.
            _ = InvokeAsync(async () =>
            {
                _PackageBar = task;
                _TasksRead = null;
                StateHasChanged();
                if (task.IsFinished)
                    await LoadBadgesAsync();
            });
            return;
        }

        _ = InvokeAsync(async () =>
        {
            // Summary list: it follows the task itself; reopened later, it reads again (the page's reading is no longer up to date).
            _TasksRead = null;
            if (task.IsFinished && GuestSheetRules.IsPowerTask(task.Type))
                _EndedPower = task;
            if (GuestSheetRules.IsLockingTask(task.Type) || GuestSheetRules.IsPowerTask(task.Type) || _LockTask is not null || _PowerTask is not null)
                await RefreshLockAsync();
            if (task.IsFinished)
                await LoadBadgesAsync();
        });
    }

    public async ValueTask DisposeAsync()
    {
        _Disposed = true;
        _Live.Changed -= OnLiveChanged;
        if (_LiveWatch is { } watch)
        {
            _LiveWatch = null;
            await watch.DisposeAsync();
        }

        _Hub.InventoryChanged -= OnInventoryChanged;
        _Hub.TaskUpdated -= OnTaskUpdated;
        _HaWait.Dispose();
        _GoneWatch.Dispose();
        StopLockTimer();
        _TaskWatch?.Dispose();
    }
}
