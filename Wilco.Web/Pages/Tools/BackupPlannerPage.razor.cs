using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Wilco.Pages.Datacenters;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Tools;

/// <summary>Backup planner: state, loading and actions (the markup stays in BackupPlannerPage.razor).</summary>
public sealed partial class BackupPlannerPage
{
    private const string ViewAgenda = "agenda";
    private const string ViewJobs = "jobs";
    private const string ViewHistory = "history";

    /// <summary>Displayed hours of the calendar, kept for the person (uiPrefs): "18-8", empty for those of the backups.</summary>
    private const string HoursPreference = "planner-hours";

    private BackupPlannerDto? _Plan;
    private ErrorDetail? _Error;
    private bool _Loading;
    private DateTimeOffset? _ReadAt;
    private string _View = ViewAgenda;
    private bool _Longest;
    private PlanningRange _Range = PlanningAgendaRules.RangeOf(PlanningView.Week, DateOnly.FromDateTime(DateTime.Now));
    private IReadOnlyList<PlanningAgendaItem> _Items = [];
    private IReadOnlyList<(string Key, int Pairs)> _Overlaps = [];
    private readonly HashSet<string> _Selected = new(StringComparer.Ordinal);
    private string? _ColorFor;
    private bool _FailedOnly;
    private (string DatacenterId, string JobId)? _JobFilter;
    private PlannerChangeDialog? _Change;
    private TaskLogDialog? _Log;
    private BackupJobDialog? _JobDialog;
    private JobEdit? _Edit;
    private (BackupJobsDto Jobs, BackupJobDto? Job, string? Schedule)? _PendingEdit;

    private sealed record JobEdit(DatacenterRef Datacenter, IReadOnlyList<string> Nodes, IReadOnlyList<GuestSummary> Guests);

    /// <summary>Datacenter of the tab; empty: "All".</summary>
    [SupplyParameterFromQuery(Name = "dc")]
    public string? Dc { get; set; }

    /// <summary>"?dc=" by name ("?dc=labo") or id: the datacenter is found before any loading.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        Dc = await _Routes.DatacenterQueryAsync(Dc);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    /// <summary>History of a single backup ("History" of its menu, from the datacenter page): its Proxmox identifier.</summary>
    [SupplyParameterFromQuery(Name = "job")]
    public string? Job { get; set; }

    /// <summary>Open view: agenda, jobs (Backups) or history.</summary>
    [SupplyParameterFromQuery(Name = "view")]
    public string? View { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (View is ViewJobs or ViewHistory)
            _View = View;
        if (View == ViewHistory && Job is { Length: > 0 } job && Dc is { Length: > 0 } dc)
            _JobFilter = (dc, job);
        // Prerendering (F5, typed address): the page and the spinner right away, the readings once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        await LoadAsync(false);
    }

    /// <summary>Datacenter changed by the address (link, "Back"): the selection of the other one is forgotten, the calendar built again.</summary>
    protected override void OnParametersSet()
    {
        if (_Plan is null || _BuiltFor == CurrentDc)
            return;
        _Selected.Clear();
        _JobFilter = null;
        Rebuild();
    }

    /// <summary>Datacenter of the calendar on screen (null: all).</summary>
    private string? _BuiltFor;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_PendingEdit is { } pending && _JobDialog is not null)
        {
            _PendingEdit = null;
            await _JobDialog.ShowAsync(pending.Jobs, pending.Job, pending.Schedule);
        }
    }

    /// <summary>Open datacenter: that of the tab, or the only one (no "All" tab with a single datacenter); null: all.</summary>
    private string? CurrentDc =>
        _Plan is null ? null
        : _Plan.Datacenters.Any(d => d.Id == Dc) ? Dc
        : _Plan.Datacenters.Count == 1 ? _Plan.Datacenters[0].Id : null;

    private bool IsAll => CurrentDc is null;

    // Key of "All" in the "⋯" menu of the datacenter bar (an identifier is never "*").
    private const string AllDcKey = "*";

    private static IReadOnlyList<SheetTab> DcTabs(BackupPlannerDto plan) =>
    [
        .. plan.Datacenters.Count > 1 ? [new SheetTab(AllDcKey, "Tout", "bi-grid", plan.Jobs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))] : Array.Empty<SheetTab>(),
        .. plan.Datacenters.Select(dc => new SheetTab(dc.Id, dc.Name, "bi-buildings", plan.Jobs.Count(j => j.DatacenterId == dc.Id).ToString(System.Globalization.CultureInfo.InvariantCulture),
            dc.Error is null ? null : "critical", dc.Error))
    ];
    private int DayStart => _Plan?.DayStartHour ?? 12;
    private int Snap => Math.Max(5, _Plan?.SnapMinutes ?? 15);

    /// <summary>Actions on the backups of a datacenter: the "node maintenance" function on it, never in "view as".</summary>
    private bool CanManage(string? datacenterId) => _Access.CanOnDatacenter(Capabilities.NodesMaintenance, datacenterId);

    private bool CanManageAny => VisibleDatacenters.Any(d => CanManage(d.Id));

    /// <summary>Color of a datacenter: the right is that of the datacenter of the tab, not of the first one.</summary>
    private bool CanColor(string datacenterId) => _Access.CanOnDatacenter(Capabilities.Datacenters, datacenterId);

    private string AuditHref => AppLinks.Audit(CurrentDc, AuditActions.BackupJob);

    private IReadOnlyList<SheetTab> Views =>
    [
        new(ViewAgenda, T("Agenda"), "bi-calendar-week"),
        new(ViewJobs, T("Sauvegardes"), "bi-archive", DisplayFormat.Count(VisibleJobs.Count)),
        new(ViewHistory, T("Historique"), "bi-clock-history")
    ];

    private IReadOnlyList<BackupPlannerDatacenterDto> VisibleDatacenters =>
        _Plan is null ? [] : [.. _Plan.Datacenters.Where(d => IsAll || d.Id == CurrentDc)];

    private IReadOnlyList<BackupPlannerJobDto> VisibleJobs =>
        _Plan is null ? [] : [.. _Plan.Jobs.Where(j => IsAll || j.DatacenterId == CurrentDc).OrderBy(j => NameOf(j), StringComparer.CurrentCulture)];

    private IReadOnlyList<BackupRunDto> VisibleRuns => _Plan is null ? [] : [.. _Plan.Runs.Where(r => IsAll || r.DatacenterId == CurrentDc)];

    // Average end of each scheduled backup that has finished runs.
    private IReadOnlyList<(string Name, BackupPlannerRules.EndStats End)> EndTiles => _Plan is null ? [] :
    [
        .. VisibleRuns.Where(r => !r.Manual && !r.Missed && r.End is not null)
            .GroupBy(r => (r.DatacenterId, r.JobId))
            .Select(g => (Name: RunName(g.Key.DatacenterId, g.Key.JobId), End: BackupPlannerRules.AverageEnd(g, _Plan.DayStartHour, _Plan.DeadlineHour, _Plan.LateRuns, TimeZoneInfo.Local)))
            .Where(t => t.End is not null)
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => (t.Name, t.End!))
    ];

    private IReadOnlyList<BackupRunDto> FilteredRuns =>
    [
        .. JobRuns.Where(r => !_FailedOnly || BackupPlannerRules.IsFailure(r))
    ];

    /// <summary>Runs of the chosen backup (all otherwise): "n failed" is counted on those, not on the whole datacenter.</summary>
    private IReadOnlyList<BackupRunDto> JobRuns => BackupPlannerRules.OfJob(VisibleRuns, _JobFilter);

    private async Task LoadAsync(bool refresh)
    {
        _Loading = true;
        var response = await _Api.GetBackupPlannerAsync(refresh);
        _Loading = false;
        if (!response.Success || response.Data is null)
        {
            _Error = response.Error;
            return;
        }

        (_Plan, _Error, _ReadAt) = (response.Data, null, DateTimeOffset.Now);
        _Selected.RemoveWhere(k => _Plan.Jobs.All(j => Key(j) != k));
        Rebuild();
    }

    /// <summary>Calendar items for the displayed period (week or month) and overlaps of the week; rebuilt after a filter, a re-read, the duration choice or another period.</summary>
    private void Rebuild()
    {
        if (_Plan is null)
            return;
        _BuiltFor = CurrentDc;
        var jobs = _Plan.Jobs.Where(j => IsAll || j.DatacenterId == CurrentDc).ToList();
        var items = new List<PlanningAgendaItem>();
        _Overlaps = [];
        for (var monday = _Range.From; monday <= _Range.To; monday = monday.AddDays(7))
        {
            var week = BackupPlannerRules.Layout(BackupPlannerRules.Blocks(jobs, monday, _Plan.DayStartHour, _Plan.UnknownMinutes, TimeZoneInfo.Local, _Longest, _Plan.MaxOccurrences));
            if (monday == _Range.From)
                _Overlaps = BackupPlannerRules.Overlaps(week);
            items.AddRange(week.Select(block => ToItem(block, monday)));
        }

        _Items = items;
    }

    /// <summary>A planned run for the common calendar: orange if it overlaps, grey without a known duration, otherwise the color of its datacenter.</summary>
    private PlanningAgendaItem ToItem(PlannerBlock block, DateOnly monday)
    {
        var job = JobOf(block);
        var start = monday.ToDateTime(new TimeOnly(DayStart, 0)).AddMinutes((block.Day * 24 * 60) + block.Start);
        return new PlanningAgendaItem($"{block.DatacenterId}/{block.JobId}", start, block.Minutes, job is null ? block.JobId : NameOf(job))
        {
            Tooltip = BlockTitle(block, job),
            Color = block.Overlap || !block.Known ? null : ColorOf(block.DatacenterId),
            Tone = block.Overlap ? PlanningTone.Warning : block.Known ? PlanningTone.Normal : PlanningTone.Unknown,
            Draggable = CanDrag(job)
        };
    }

    /// <summary>The calendar changes period (week, month): the items are rebuilt for it.</summary>
    private void RangeChanged(PlanningRange range)
    {
        _Range = range;
        Rebuild();
    }

    private void SetLongest(bool longest)
    {
        _Longest = longest;
        Rebuild();
    }

    private void SelectDatacenter(string? id)
    {
        Dc = id;
        _Selected.Clear();
        _JobFilter = null;
        _FailedOnly = false;
        Rebuild();
        _Navigation.NavigateTo(AppLinks.BackupPlanner(id), replace: true);
    }

    private static string Key(BackupPlannerJobDto job) => $"{job.DatacenterId}/{job.Job.Id}";

    private BackupPlannerJobDto? JobOf(PlannerBlock block) =>
        _Plan?.Jobs.FirstOrDefault(j => j.DatacenterId == block.DatacenterId && j.Job.Id == block.JobId);

    // The displayed scheduled backups: active, name, when, estimated duration, storage.
    private string BuildJobsCsv() => CsvExport.Build(VisibleJobs,
    [
        new CsvColumn<BackupPlannerJobDto>(T("Active"), j => j.Job.Enabled), new(T("Sauvegarde"), NameOf), new(T("Datacenter"), j => DatacenterName(j.DatacenterId)),
        new(T("Quand"), j => BackupJobRules.Schedule(j.Job.Schedule)), new(T("Durée estimée"), EstimateText), new(T("Stockage"), j => j.Job.Storage)
    ]);

    // The scheduled runs of the calendar period (displayed week or month), in time order.
    private string BuildAgendaCsv() => CsvExport.Build(_Items.OrderBy(i => i.Start),
    [
        new CsvColumn<PlanningAgendaItem>(T("Date"), i => i.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        new(T("Heure"), i => i.Start.ToString("HH:mm", CultureInfo.InvariantCulture)),
        new(T("Sauvegarde"), i => i.Title),
        new(T("Cible"), i => JobOfKey(i.Key) is { } job ? BackupPlannerRules.Name(job.Job with { Comment = null }) : ""),
        new(T("Datacenter"), i => JobOfKey(i.Key) is { } job ? DatacenterName(job.DatacenterId) : ""),
        new(T("Durée estimée"), i => BackupPlannerRules.Duration(i.Minutes))
    ]);

    // The displayed runs (period read, filters applied).
    private string BuildHistoryCsv(IReadOnlyList<BackupRunDto> runs) => CsvExport.Build(runs,
    [
        new CsvColumn<BackupRunDto>(T("Quand"), r => r.Missed ? r.ScheduledAt : r.Start),
        new(T("Sauvegarde"), r => r.Manual ? r.VmId is { } vm ? r.VmName ?? $"VM {vm}" : T("Plusieurs VM") : RunName(r.DatacenterId, r.JobId)),
        new(T("Hors planning"), r => r.Manual),
        new(T("Résultat"), r => r.Missed ? T("non lancée") : r.End is null ? T("en cours") : r.Ok ? T("réussie") : r.Warning ? $"{T("avertissements")} : {r.Status}" : $"{T("échec")} : {r.Error ?? r.Status}"),
        new(T("Durée"), r => r.Missed ? "" : r.End is { } end ? BackupPlannerRules.Duration((int)Math.Floor((end - r.Start).TotalMinutes)) : T("en cours")),
        new(T("Écrit"), WrittenText)
    ]);

    private string DatacenterName(string datacenterId) => _Plan?.Datacenters.FirstOrDefault(d => d.Id == datacenterId)?.Name ?? datacenterId;

    private static string NameOf(BackupPlannerJobDto job) => BackupPlannerRules.Name(job.Job);

    private string RunName(string datacenterId, string jobId) =>
        _Plan?.Jobs.FirstOrDefault(j => j.DatacenterId == datacenterId && j.Job.Id == jobId) is { } job ? NameOf(job) : jobId;

    /// <summary>Under the name: what it backs up and where to (the name is a comment), otherwise its datacenter.</summary>
    private string SubOf(BackupPlannerJobDto job) =>
        string.IsNullOrWhiteSpace(job.Job.Comment)
            ? _Plan?.Datacenters.FirstOrDefault(d => d.Id == job.DatacenterId)?.Name ?? job.DatacenterId
            : BackupPlannerRules.Name(job.Job with { Comment = null });

    private static string EstimateText(BackupPlannerJobDto job) =>
        job.EstimatedMinutes is not { } mean ? T("première fois")
        : job.LongestMinutes is { } longest && longest > mean ? T("≈ {0}, jusqu'à {1}", BackupPlannerRules.Duration(mean), BackupPlannerRules.Duration(longest))
        : $"≈ {BackupPlannerRules.Duration(mean)}";

    /// <summary>Page of the run (that of the mail link): scheduled by its planned time, off schedule by its first task.</summary>
    private static string RunHref(BackupRunDto run) =>
        run.Manual ? AppLinks.BackupRun(run.DatacenterId, null, run.ScheduledAt, run.Tasks is [var first, ..] ? first.Upid : null) : AppLinks.BackupRun(run.DatacenterId, run.JobId, run.ScheduledAt);

    private static string WrittenText(BackupRunDto run) => run.Bytes switch
    {
        null => "—",
        0 => T("rien de nouveau"),
        var bytes => DisplayFormat.Bytes(bytes.Value)
    };

    private string ColorOf(string datacenterId) => _Plan?.Datacenters.FirstOrDefault(d => d.Id == datacenterId)?.Color ?? DatacenterColors.Palette[0];

    /// <summary>"on pbs1" (same destination), "on Labo, same node".</summary>
    private string OverlapLabel(string key)
    {
        if (key.StartsWith("target:", StringComparison.Ordinal))
        {
            var target = key["target:".Length..];
            return T("sur {0}", _Plan?.Jobs.FirstOrDefault(j => j.TargetKey == target)?.TargetLabel ?? target);
        }

        var dc = key["node:".Length..];
        return T("sur {0}, même nœud", _Plan?.Datacenters.FirstOrDefault(d => d.Id == dc)?.Name ?? dc);
    }

    private string BlockTitle(PlannerBlock block, BackupPlannerJobDto? job)
    {
        var name = job is null ? block.JobId : NameOf(job);
        var span = $"{BackupPlannerRules.Clock(block.Start, DayStart)} → {BackupPlannerRules.Clock(block.End, DayStart)}";
        var length = block.Known ? $"≈ {BackupPlannerRules.Duration(block.Minutes)}" : T("première fois");
        var target = job?.TargetLabel is { } t ? $" · {t}" : "";
        var overlap = block.Overlap ? T(" · même destination ou même nœud au même moment") : "";
        // Block that cannot be dragged: the reason on hover, rather than a mute block.
        var fixedHint = job is null ? T(" · passage hors planning")
            : !CanDrag(job) && CanManage(job.DatacenterId) ? T(" · horaire « {0} » à changer dans sa fenêtre", job.Job.Schedule) : "";
        return $"{name} · {span} · {length}{target}{overlap}{fixedHint}";
    }

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        var day = CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek);
        return $"{char.ToUpper(day[0], CultureInfo.CurrentCulture)}{day[1..]} {local:dd/MM HH:mm}";
    }

    // ------------------------------------------------------------------ Color of a datacenter

    /// <summary>A send in progress: a second click is ignored.</summary>
    private bool _Sending;

    private async Task SetColorAsync(BackupPlannerDatacenterDto dc, string color)
    {
        if (_Sending)
            return;

        _Sending = true;
        try
        {
            _ColorFor = null;
            if (_Plan is null || color == dc.Color)
                return;
            var response = await _Api.SetDatacenterColorAsync(dc.Id, color);
            if (!response.Success)
            {
                _Toasts.ShowError(response.Error?.Message ?? T("Couleur non enregistrée"));
                return;
            }

            _Plan = _Plan with { Datacenters = [.. _Plan.Datacenters.Select(d => d.Id == dc.Id ? d with { Color = color } : d)] };
        }
        finally
        {
            _Sending = false;
        }
    }

    // ------------------------------------------------------------------ Dragging a block

    private bool CanDrag(BackupPlannerJobDto? job) =>
        job is not null && CanManage(job.DatacenterId) && BackupPlannerRules.Shift(job.Job.Schedule, 0, DayStart) is not null;

    private BackupPlannerJobDto? JobOfKey(string key) => _Plan?.Jobs.FirstOrDefault(j => Key(j) == key);

    /// <summary>A block dropped on another time: new schedule of the backup, a single change window.</summary>
    private async Task MoveAsync(PlanningMove move)
    {
        if (JobOfKey(move.Item.Key) is not { } job)
            return;
        var schedule = BackupPlannerRules.Shift(job.Job.Schedule, move.ToMinute, DayStart);
        if (schedule is null || schedule == job.Job.Schedule)
            return;
        var detail = T("Tous ses passages : {0} → {1}, {2}", BackupPlannerRules.Clock(move.FromMinute, DayStart), BackupPlannerRules.Clock(move.ToMinute, DayStart), BackupJobRules.Schedule(schedule));
        await OpenChangeAsync(BackupJobsChange.Schedule, [job], schedule, detail);
    }

    /// <summary>Click on a cell of the week: the "New backup" window, every week on that day at that time.</summary>
    private Task AddAtAsync(DateTime start) =>
        OpenJobAsync(null, PlanningAgendaRules.BackupSchedule(start.DayOfWeek, TimeOnly.FromDateTime(start)));

    /// <summary>Click on a day of the month: the "New backup" window, every week on that day at the default suggested time (21:00).</summary>
    private Task AddOnAsync(DateOnly day) => OpenJobAsync(null, PlanningAgendaRules.BackupSchedule(day.DayOfWeek, new TimeOnly(21, 0)));

    private Task OpenItemAsync(PlanningAgendaItem item) => OpenJobAsync(JobOfKey(item.Key));

    // ------------------------------------------------------------------ Selection and changes

    private IReadOnlyList<BackupPlannerJobDto> SelectedItems => _Plan is null ? [] : [.. _Plan.Jobs.Where(j => _Selected.Contains(Key(j)))];

    private string? SelectedWhere
    {
        get
        {
            var dcs = SelectedItems.Select(j => j.DatacenterId).Distinct().ToList();
            return dcs.Count > 1 ? $"{dcs.Count} datacenters" : null;
        }
    }

    private IEnumerable<BackupPlannerJobDto> Checkable => VisibleJobs.Where(j => CanManage(j.DatacenterId));

    private bool AllChecked => Checkable.Any() && Checkable.All(j => _Selected.Contains(Key(j)));

    private void Toggle(string key)
    {
        if (!_Selected.Remove(key))
            _Selected.Add(key);
    }

    private void ToggleAll()
    {
        if (AllChecked)
            _Selected.ExceptWith(Checkable.Select(Key));
        else
            _Selected.UnionWith(Checkable.Select(Key));
    }

    /// <summary>"History" of a backup's menu: its runs only.</summary>
    private void ShowHistory(BackupPlannerJobDto job) => (_JobFilter, _View, _FailedOnly) = ((job.DatacenterId, job.Job.Id), ViewHistory, false);

    /// <summary>"Delete" of the menu: a single window, name to type (like the datacenter page); the backups already made remain.</summary>
    /// <summary>
    ///     "Run now": the whole backup starts right away, as from the
    ///     datacenter page; a confirmation with the targeted datacenter and the arming.
    /// </summary>
    private async Task RunJobAsync(BackupPlannerJobDto job)
    {
        if (_Plan?.Datacenters.FirstOrDefault(d => d.Id == job.DatacenterId) is not { } dc || !CanManage(dc.Id))
            return;
        var id = job.Job.Id;
        var done = await _Runner.RunClientAsync(
            new ConfirmDialogRequest(T("Lancer {0} maintenant", BackupPlannerRules.Name(job.Job)),
                T("Les VM de cette sauvegarde sont sauvegardées tout de suite, sur leur nœud, avec ses réglages. Elle garde son horaire."), T("Lancer"),
                Target: new OperationTarget(new DatacenterRef(dc.Id, dc.Name, dc.Protection), T("Sauvegardes"), Passkey: PasskeyPlan.ForAudits([AuditActions.BackupJobRun], count: 1)),
                Icon: "bi-play-circle"),
            () => _Api.RunBackupJobAsync(dc.Id, id), T("Lancement de {0}", id), T("Sauvegarde {0} lancée", id));
        if (done is not null)
            await AfterChangeAsync();
    }

    private async Task DeleteJobAsync(BackupPlannerJobDto job)
    {
        if (_Plan?.Datacenters.FirstOrDefault(d => d.Id == job.DatacenterId) is not { } dc || !CanManage(dc.Id))
            return;
        var id = job.Job.Id;
        var deleted = await _Runner.RunClientAsync(
            new ConfirmDialogRequest(T("Supprimer {0}", id), T("Ces VM ne seront plus sauvegardées par elle. Les sauvegardes faites restent."),
                T("Supprimer"), Danger: true, HeavyTargetName: id, Target: new OperationTarget(new DatacenterRef(dc.Id, dc.Name, dc.Protection), T("Sauvegardes"), Passkey: PasskeyPlan.ForAudits([AuditActions.BackupJob], count: 1)),
                Icon: CommandIcons.Delete),
            () => _Api.DeleteBackupJobAsync(dc.Id, id, _Dialogs.Typed), T("Suppression de {0}", id), T("Sauvegarde {0} supprimée", id));
        if (deleted is not null)
            await AfterChangeAsync();
    }

    private Task ToggleEnabledAsync(BackupPlannerJobDto job) =>
        OpenChangeAsync(job.Job.Enabled ? BackupJobsChange.Disable : BackupJobsChange.Enable, [job]);

    private Task BulkAsync(BackupJobsChange change) => OpenChangeAsync(change, SelectedItems);

    private async Task OpenChangeAsync(BackupJobsChange change, IReadOnlyList<BackupPlannerJobDto> jobs, string? value = null, string? detail = null)
    {
        if (_Plan is null || _Change is null || jobs.Count == 0)
            return;
        var items = jobs
            .Where(j => CanManage(j.DatacenterId))
            .Select(j => (Job: j, Dc: _Plan.Datacenters.FirstOrDefault(d => d.Id == j.DatacenterId)))
            .Where(x => x.Dc is not null)
            .Select(x => new PlannerChangeDialog.Item(x.Dc!, x.Job, NameOf(x.Job)))
            .ToList();
        if (items.Count > 0)
            await _Change.ShowAsync(change, items, value, detail);
    }

    private async Task AfterChangeAsync()
    {
        _Selected.Clear();
        await LoadAsync(true);
    }

    /// <summary>Full window of a backup (that of the datacenter page): VMs and nodes read first; null: new.</summary>
    private async Task OpenJobAsync(BackupPlannerJobDto? job, string? schedule = null)
    {
        if (_Plan is null)
            return;
        var dcId = job?.DatacenterId ?? CurrentDc;
        if (!CanManage(dcId) || _Plan.Datacenters.FirstOrDefault(d => d.Id == dcId) is not { } dc)
            return;
        var jobsTask = _Api.GetBackupJobsAsync(dc.Id);
        var dashboardTask = _Api.GetDashboardAsync(dc.Id);
        var (jobs, dashboard) = (await jobsTask, await dashboardTask);
        if (!jobs.Success || jobs.Data is null)
        {
            _Toasts.ShowError(jobs.Error?.Message ?? T("Sauvegardes illisibles"));
            return;
        }

        // Unreadable nodes and VMs: the window does not open without them (it would offer empty lists).
        if (!dashboard.Success || dashboard.Data is not { } data)
        {
            _Toasts.ShowError(dashboard.Error, T("Nœuds et VM illisibles"));
            return;
        }

        _Edit = new JobEdit(new DatacenterRef(dc.Id, dc.Name, dc.Protection),
            [.. data.Nodes.Where(n => n.DatacenterId == dc.Id).Select(n => n.Name).Order(StringComparer.Ordinal)],
            [.. data.Guests.Where(g => g.DatacenterId == dc.Id)]);
        _PendingEdit = (jobs.Data, job is null ? null : jobs.Data.Jobs.FirstOrDefault(j => j.Id == job.Job.Id) ?? job.Job, schedule);
        StateHasChanged();
    }

    private async Task OpenLogAsync(BackupRunDto run, BackupRunTaskDto task)
    {
        if (_Log is null || _Plan is null)
            return;
        var dc = _Plan.Datacenters.FirstOrDefault(d => d.Id == run.DatacenterId);
        await _Log.ShowAsync(new TaskDto
        {
            Upid = task.Upid, DatacenterId = run.DatacenterId, DatacenterName = dc?.Name ?? run.DatacenterId, Node = task.Node, Type = "vzdump",
            StartedAt = task.Start
        });
    }
}
