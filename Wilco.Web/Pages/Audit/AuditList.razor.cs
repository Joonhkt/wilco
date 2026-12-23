using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Audit;

/// <summary>Audit log: page state, filters, loading and export (the markup and the line of an entry stay in AuditList.razor).</summary>
public sealed partial class AuditList : IDisposable
{
    /// <summary>Entries read at a time ("securite.audit.page" setting), reread on every reload.</summary>
    private int _PageSize = (int)SettingRules.DefaultInteger(AuditSettings.PageSize);

    // Module of each action (detail in the actions menu, which can also be searched by module, and tooltip of a line's action).
    private static readonly IReadOnlyDictionary<string, string> _ModuleOfAction = AuditModules.Actions
        .SelectMany(m => m.Value.Select(action => (Action: action, Module: m.Key)))
        .DistinctBy(x => x.Action)
        .ToDictionary(x => x.Action, x => x.Module, StringComparer.Ordinal);

    private readonly IReadOnlyList<SelectOption<string>> _ModuleOptions =
        [.. AuditModules.Names.Select(m => new SelectOption<string>(m, AuditModules.Label(m)) { Hint = Words.N(AuditModules.Actions[m].Count, "action", "actions") })];

    // Entity types in French, the technical name (that of the CSV export and the API) as a detail.
    private readonly IReadOnlyList<SelectOption<string>> _TypeOptions =
        [.. AuditEntityTypes.All.Select(t => new SelectOption<string>(t, AuditDisplay.EntityLabel(t)) { Hint = t })];

    private readonly List<AuditEntryDto> _Entries = [];

    /// <summary>Rereads (filters changed quickly): only the answer of the last one is displayed.</summary>
    private readonly RequestSequence _Requests = new();
    private long? _NextCursor;
    private long? _Total;
    private bool _TotalCapped;
    private ErrorDetail? _Error;
    private string? _Invalid;
    private bool _Loading;
    private string _Search = "";
    private string _User = "";
    private string _Correlation = "";
    private string _Target = "";
    private bool _FailuresOnly;
    private bool _HideLogins;

    /// <summary>"Failures only": a button that lights up and acts immediately.</summary>
    private async Task ToggleFailuresOnlyAsync()
    {
        _FailuresOnly = !_FailuresOnly;
        await ReloadAsync();
    }

    /// <summary>"Hide sign-ins": a button that lights up and acts immediately.</summary>
    private async Task ToggleHideLoginsAsync()
    {
        _HideLogins = !_HideLogins;
        await ReloadAsync();
    }
    private IReadOnlySet<string> _Origins = new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlyList<SelectOption<string>> _OriginOptions => [.. AuditOrigins.All.Select(o => new SelectOption<string>(o, AuditDisplay.OriginLabel(o)))];
    private DateTime? _From;

    /// <summary>"24 h", "7 d": now minus <paramref name="days" /> days, up to now (the date fields show the days covered).</summary>
    private async Task LastDaysAsync(int days)
    {
        SetLastDays(days);
        await ReloadAsync();
    }

    private void SetLastDays(int days)
    {
        _Since = AuditPeriod.LastDays(DateTimeOffset.Now, days);
        (_From, _To) = (_Since.Value.LocalDateTime.Date, DateTime.Today);
    }

    /// <summary>Dates typed by hand: period in whole days, the rolling period is forgotten.</summary>
    private async Task DatesChangedAsync()
    {
        _Since = null;
        await ReloadAsync();
    }

    /// <summary>Exact start of "24 h" or "7 d"; null when the dates are typed by hand.</summary>
    private DateTimeOffset? _Since;

    private DateTime? _To;
    private IReadOnlySet<string> _Modules = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _Actions = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _EntityTypes = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _DatacenterIds = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _Roles = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Roles of the "Role" filter: those of the Permissions page if it can be read, otherwise the built-in roles.</summary>
    private IReadOnlyList<SelectOption<string>> _RoleOptions = [];

    /// <summary>Entry whose detail is unfolded under its line (one at a time).</summary>
    private long? _Expanded;

    private TaskLogDialog? _LogDialog;

    /// <summary>Datacenters and PBS servers present in the log (empty if unreadable: the filter then has nothing to offer).</summary>
    private IReadOnlyList<AuditDatacenterDto> _Datacenters = [];

    private readonly CtsSlot _SearchDebounce = new();
    private (string?, string?, string?, string?, string?, bool, int?)? _AppliedParameters;

    /// <summary>Correlation ID filter at opening ("the whole chain" link of a job's detail).</summary>
    [SupplyParameterFromQuery(Name = "correlation")]
    public string? CorrelationParameter { get; set; }

    /// <summary>Exact key of a target (the history of a setting, <c>?target=Audit.PageSize</c>).</summary>
    [SupplyParameterFromQuery(Name = "target")]
    public string? TargetParameter { get; set; }

    /// <summary>"Failures only" at opening (<c>?failures=1</c>).</summary>
    [SupplyParameterFromQuery(Name = "failures")]
    public string? FailuresParameter { get; set; }

    /// <summary>User filter at opening.</summary>
    [SupplyParameterFromQuery(Name = "user")]
    public string? UserParameter { get; set; }

    /// <summary>Action filter at opening ("Changes" link of the backup scheduler).</summary>
    [SupplyParameterFromQuery(Name = "action")]
    public string? ActionParameter { get; set; }

    /// <summary>Datacenter filter at opening.</summary>
    [SupplyParameterFromQuery(Name = "dc")]
    public string? DatacenterParameter { get; set; }

    /// <summary>Period at opening, in days ("?days=1" = "24 h" button): link of the refusals on the Administration page.</summary>
    [SupplyParameterFromQuery(Name = "days")]
    public int? DaysParameter { get; set; }

    /// <summary>"?dc=" by name ("?dc=labo") or id: the datacenter is found before any loading.</summary>
    public override async Task SetParametersAsync(ParameterView parameters)
    {
        parameters.SetParameterProperties(this);
        DatacenterParameter = await _Routes.DatacenterQueryAsync(DatacenterParameter);
        await base.SetParametersAsync(ParameterView.Empty);
    }

    private bool HasFilters => !string.IsNullOrEmpty(_Search) || !string.IsNullOrEmpty(_User) || !string.IsNullOrEmpty(_Correlation) || !string.IsNullOrEmpty(_Target) || _FailuresOnly || _HideLogins || _Origins.Count > 0 || _From.HasValue ||
                               _To.HasValue || _Modules.Count > 0 || _Actions.Count > 0 || _EntityTypes.Count > 0 || _DatacenterIds.Count > 0
                               || _Roles.Count > 0;

    // Datacenters of the log, and the checked ones the list no longer cites (kept visible so they can be unchecked).
    private IReadOnlyList<SelectOption<string>> DatacenterOptions =>
    [
        .. _Datacenters.Select(dc => new SelectOption<string>(dc.Id, dc.Name)),
        .. _DatacenterIds.Where(id => _Datacenters.All(dc => dc.Id != id)).Select(id => new SelectOption<string>(id, id))
    ];

    protected override async Task OnInitializedAsync()
    {
        // Prerender (F5, typed address): the page and its spinner right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        _Datacenters = (await _Api.GetAuditDatacentersAsync()).Data ?? [];
        var roles = await _Api.GetRolesAsync();
        _RoleOptions = roles is { Success: true, Data: { } list }
            ? [.. list.Select(r => new SelectOption<string>(r.Id, r.Name))]
            : [.. FunctionCatalog.BuiltInRoles.Select(r => new SelectOption<string>(r.Id, r.Name))];
    }

    // Actions of the checked modules (all without a module), with their module as a detail.
    private IReadOnlyList<SelectOption<string>> ActionOptions =>
    [
        .. (_Modules.Count == 0 ? AuditActions.All : ModuleActions())
            .Select(a => new SelectOption<string>(a, AuditDisplay.ActionLabel(a)) { Hint = ModuleOf(a) })
    ];

    private List<string> ModuleActions() =>
        _Modules.SelectMany(m => AuditModules.Actions.TryGetValue(m, out var actions) ? actions : []).Distinct(StringComparer.Ordinal).ToList();

    protected override async Task OnParametersSetAsync()
    {
        // Prerender (F5, typed address): the page and its spinner right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
        {
            _Loading = true;
            return;
        }

        // Filters of the address ("the whole chain" link of a job): applied at opening and on every navigation that changes them.
        var parameters = (CorrelationParameter, UserParameter, ActionParameter, DatacenterParameter, TargetParameter, FailuresParameter is "1" or "true", DaysParameter);
        if (_AppliedParameters == parameters)
            return;
        // What the previous link had set (action, datacenter, period) leaves with it when the new one no longer carries it.
        var (_, _, previousAction, previousDc, _, _, previousDays) = _AppliedParameters ?? default;
        _AppliedParameters = parameters;
        _Correlation = CorrelationParameter?.Trim() ?? "";
        _User = UserParameter?.Trim() ?? "";
        _Target = TargetParameter?.Trim() ?? "";
        _FailuresOnly = FailuresParameter is "1" or "true";
        _Actions = AuditDisplay.LinkFilter(_Actions, previousAction, ActionParameter is { } action && AuditActions.All.Contains(action) ? action : null);
        _DatacenterIds = AuditDisplay.LinkFilter(_DatacenterIds, previousDc, DatacenterParameter);
        if (DaysParameter is > 0 and <= 3660 and var days)
            SetLastDays(days);
        else if (previousDays is > 0 and <= 3660)
            (_From, _To, _Since) = (null, null, null);
        await ReloadAsync();
    }

    private AuditQuery Query(long? before) => new()
    {
        Search = TextRules.NullIfBlank(_Search),
        User = TextRules.NullIfBlank(_User),
        CorrelationId = TextRules.NullIfBlank(_Correlation),
        EntityId = TextRules.NullIfBlank(_Target),
        FailuresOnly = _FailuresOnly,
        HideLogins = _HideLogins,
        Origins = _Origins.Count == 0 ? null : [.. _Origins],
        From = _Since ?? (_From is { } from ? DayBoundRules.StartOfDay(from, TimeZoneInfo.Local) : null),
        To = _Since is not null ? null : _To is { } to ? DayBoundRules.EndExclusive(to, TimeZoneInfo.Local) : null,
        Modules = _Modules.Count == 0 ? null : [.. _Modules],
        Actions = _Actions.Count == 0 ? null : [.. _Actions],
        EntityTypes = _EntityTypes.Count == 0 ? null : [.. _EntityTypes],
        DatacenterIds = _DatacenterIds.Count == 0 ? null : [.. _DatacenterIds],
        Roles = _Roles.Count == 0 ? null : [.. _Roles],
        Before = before,
        PageSize = _PageSize
    };

    private async Task ReloadAsync()
    {
        var request = _Requests.Next();
        _PageSize = (int)Math.Max(1, await _Settings.GetIntegerAsync(AuditSettings.PageSize));
        _Entries.Clear();
        _NextCursor = null;
        _Total = null;
        _TotalCapped = false;
        _Expanded = null;
        await LoadPageAsync(null, request);
    }

    // One page at a time: a double click does not reread the same page (its lines were added twice).
    private async Task LoadMoreAsync()
    {
        if (_Loading)
            return;
        await LoadPageAsync(_NextCursor, _Requests.Current);
    }

    private async Task LoadPageAsync(long? before, long request)
    {
        var query = Query(before);
        // Same rule as the API (which revalidates): an inverted period is not sent.
        _Invalid = HistoryValidator.Audit(query);
        if (_Invalid is not null)
        {
            // A previous read still running will not hand back control (stale answer): the page does not stay "loading".
            _Loading = false;
            StateHasChanged();
            return;
        }

        _Loading = true;
        var response = await _Api.GetAuditAsync(query);
        // Filters changed during the read: the answer of the next reread wins.
        if (!_Requests.IsCurrent(request))
            return;
        _Loading = false;
        if (response.Success && response.Data is not null)
        {
            _Entries.AddRange(response.Data.Items);
            _NextCursor = response.Data.NextCursor;
            // The count only arrives with the first page.
            if (before is null)
            {
                _Total = response.Data.Total;
                _TotalCapped = response.Data.TotalCapped;
            }

            _Error = null;
        }
        else
            _Error = response.Error;
        StateHasChanged();
    }

    // Search as you type: a single request after a 300 ms pause.
    private async Task OnSearchChangedAsync()
    {
        _SearchDebounce.Renew();
        try
        {
            await Task.Delay(300, _SearchDebounce.Token);
            await ReloadAsync();
        }
        catch (TaskCanceledException)
        {
            // Next keystroke: this search is replaced.
        }
    }

    // The checked actions that are no longer offered (module unchecked) are removed: they would filter without being seen.
    private async Task OnModulesChangedAsync()
    {
        if (_Modules.Count > 0)
        {
            var allowed = ModuleActions();
            if (_Actions.Any(a => !allowed.Contains(a)))
                _Actions = _Actions.Where(allowed.Contains).ToHashSet(StringComparer.Ordinal);
        }

        await ReloadAsync();
    }

    /// <summary>
    ///     Click on the correlation ID of a line: the whole chain of this action (request, background operations, job, end of job). The other
    ///     filters are removed: a checked action or period only showed part of it.
    /// </summary>
    private async Task FilterCorrelationAsync(string correlation)
    {
        ClearFilters();
        _Correlation = correlation;
        await ReloadAsync();
    }

    private async Task ResetAsync()
    {
        ClearFilters();
        await ReloadAsync();
    }

    private void ClearFilters()
    {
        _Search = "";
        _User = "";
        _Correlation = "";
        _Target = "";
        _FailuresOnly = false;
        _HideLogins = false;
        _Origins = new HashSet<string>(StringComparer.Ordinal);
        _From = null;
        _To = null;
        _Since = null;
        _Modules = new HashSet<string>(StringComparer.Ordinal);
        _Actions = new HashSet<string>(StringComparer.Ordinal);
        _EntityTypes = new HashSet<string>(StringComparer.Ordinal);
        _DatacenterIds = new HashSet<string>(StringComparer.Ordinal);
        _Roles = new HashSet<string>(StringComparer.Ordinal);
    }

    private const string ViewPreference = "audit.vue";
    private const string ByTimeView = "heure";

    /// <summary>"Grouped" view (default): the entries of a single read of the Logs on one line; "By time": one line per entry.</summary>
    private bool _GroupReads = true;

    private readonly HashSet<string> _OpenGroups = new(StringComparer.Ordinal);

    private IReadOnlyList<AuditRow> Rows => AuditDisplay.Rows(_Entries, _GroupReads);

    private void ToggleGroup(string correlation)
    {
        if (!_OpenGroups.Remove(correlation))
            _OpenGroups.Add(correlation);
    }

    private async Task SetGroupReadsAsync(bool group)
    {
        _GroupReads = group;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", ViewPreference, group ? "regroupees" : ByTimeView);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Choice not kept: it applies to this page only.
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;
        try
        {
            if (await _Js.InvokeAsync<string?>("uiPrefs.get", ViewPreference) == ByTimeView)
            {
                _GroupReads = false;
                StateHasChanged();
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Default view.
        }
    }

    private void Toggle(AuditEntryDto entry) => _Expanded = _Expanded == entry.Id ? null : entry.Id;

    // Detail of an entry as text (Copy button of the detail), for a ticket.
    // Gathered entries of a job, most recent first: date and detail, one per line.
    private static string GroupedDetails(AuditRow row) =>
        string.Join(Environment.NewLine, row.Grouped.Select(e => $"{DisplayFormat.DateTime(e.Timestamp)}  {T("{0} : {1}", AuditDisplay.EntryLabel(e), e.Details)}"));

    private static string DetailText(AuditEntryDto e)
    {
        var lines = new List<string>
        {
            T("Date        : {0}", DisplayFormat.DateTime(e.Timestamp)),
            T("Utilisateur : {0} ({1})", e.UserEmail, e.UserId),
            T("Action      : {0} ({1})", AuditDisplay.EntryLabel(e), e.Action),
            T("Entité      : {0} {1} {2}", e.EntityType, e.EntityId, e.EntityName),
            T("Datacenter  : {0}", e.DatacenterName ?? "—"),
            T("Statut      : {0}", AuditDisplay.StatusLabel(AuditDisplay.Status(e))),
            T("Durée       : {0} ms", e.DurationMs),
            T("Adresse IP  : {0}", e.IpAddress ?? "—"),
            T("Corrélation : {0}", e.CorrelationId ?? "—")
        };
        if (e.Upid is not null)
        {
            lines.Add(T("Tâche UPID  : {0}", e.Upid));
            lines.Add(T("Issue tâche : {0}", e.TaskStatus));
        }

        if (!string.IsNullOrWhiteSpace(e.Details))
            lines.Add("\n" + T("Détails :") + "\n" + e.Details);
        return string.Join("\n", lines);
    }

    // Computed on click: the displayed entries (loaded pages included), in table order.
    private string CopyText() => ClipboardText.AuditEntries(_Entries);

    // One export at a time: a double click launches neither two reads of the log, nor two files, nor two audit lines.
    private bool _Exporting;

    private async Task ExportCsvAsync()
    {
        if (_Exporting)
            return;
        _Exporting = true;
        try
        {
            await ExportCsvOnceAsync();
        }
        finally
        {
            _Exporting = false;
        }
    }

    private async Task ExportCsvOnceAsync()
    {
        var query = Query(null);
        if (HistoryValidator.Audit(query) is { } invalid)
        {
            _Invalid = invalid;
            return;
        }

        var response = await _Api.ExportAuditCsvAsync(query);
        if (!response.Success || response.Data is null)
        {
            _Toasts.ShowError(response.Error, Messages.Ui_Audit_ExportFailed);
            return;
        }

        var fileName = $"audit-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.csv";
        await _Js.InvokeVoidAsync("downloadFileFromBytes", fileName, "text/csv;charset=utf-8", Convert.ToBase64String(response.Data.Content));
        // Cap reached: the file only has the most recent entries, the page says so (the file too, on its first line).
        if (response.Data.TruncatedAt is { } limit)
            _Toasts.ShowWarning(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Audit_ExportTruncated, limit.ToString("N0", CultureInfo.CurrentCulture)));
        // The downloaded file is confirmed by its name.
        _Toasts.ShowSuccess(T("Fichier téléchargé : {0}", fileName));
    }

    private static string? ModuleOf(string action) => _ModuleOfAction.GetValueOrDefault(action) is { } module ? AuditModules.Label(module) : null;

    private static string EntityName(AuditEntryDto entry) => AuditDisplay.EntityName(entry) ?? entry.EntityId;

    /// <summary>Page left while waiting for a keystroke: the pending search is cancelled.</summary>
    public void Dispose() => _SearchDebounce.Dispose();
}
