using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;
using Flag = Entities.Services.ServicesTile;
using View = Entities.Services.ServicesView;
using VmFilter = Entities.Services.ServicesVmFilter;

namespace Wilco.Pages.Reports;

/// <summary>Reports › Services: page state, loading and actions (the markup stays in ServicesReport.razor, the calculations in ServicesReportRules).</summary>
public sealed partial class ServicesReport
{
    private static readonly (View View, string Label)[] Views = [(View.ByService, "Par catégorie"), (View.ByVm, "Par VM"), (View.Links, "Liens"), (View.Reading, "Lecture")];

    private IReadOnlyList<DatacenterServicesDto>? _Read;
    private LinksDto _Links = new();
    private ErrorDetail? _Error;
    private string _DatacenterId = "";
    private string _Search = "";
    private View _View;
    private VmFilter _VmFilter;
    private Flag? _Flag;
    private ServicesProgressDto? _Progress;
    private Timer? _Timer;

    /// <summary>"List" display: one row per service (otherwise the cards), kept for the person.</summary>
    private bool _List;

    /// <summary>The badges say the severity of the vulnerability, kept for the person.</summary>
    private bool _Severity = true;

    private GuestPackagesDialog? _PackagesDialog;

    /// <summary>Period for new and gone services (24 h by default), kept for the person.</summary>
    private ServicePeriod _Period = ServicePeriod.Default;

    /// <summary>Period refused: the reason, under the round buttons (nothing is read again).</summary>
    private string? _PeriodError;

    /// <summary>Settings › "Services: re-read": interval of the background reading, stated in the header of the Reading view.</summary>
    private long _RefreshHours = 24;

    private ServiceListColumn _SortColumn = ServiceListColumn.Vm;
    private bool _SortDescending;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;
        try
        {
            if (await _Js.InvokeAsync<string?>("uiPrefs.get", ServiceListRules.DisplayPreference) is ServiceListRules.ListValue or "liste")
            {
                _List = true;
                StateHasChanged();
            }

            if (await _Js.InvokeAsync<string?>("uiPrefs.get", ServiceListRules.SeverityPreference) == ServiceListRules.HiddenValue)
            {
                _Severity = false;
                StateHasChanged();
            }
        }
        catch (JSException)
        {
            // Unreadable preference: the cards, with the severity.
        }

        try
        {
            var period = ServicePeriods.Parse(await _Js.InvokeAsync<string?>("uiPrefs.get", ServicePeriods.Preference));
            if (period != _Period)
            {
                SetPeriod(period);
                await LoadAsync();
                StateHasChanged();
            }
        }
        catch (JSException)
        {
            // Unreadable preference: 24 h.
        }
    }

    /// <summary>"Only items to handle" on the Reports page: services to check, exposed or new, VMs not read.</summary>
    [Parameter]
    public bool OnlyToTreat { get; set; }

    /// <summary>Changes at each "Read now" of the Reports page.</summary>
    [Parameter]
    public int RefreshKey { get; set; }

    /// <summary>New reading announced in the header ("Read now"): in progress, then finished with the time of the reading.</summary>
    [Parameter]
    public EventCallback<ReportReading> Reading { get; set; }

    private int _LoadedKey = -1;

    /// <summary>Custom types, one card each at the top (Settings › Services: custom types).</summary>
    private IReadOnlyList<CustomServiceType> _Types = ServiceCategories.ParseTypes(ServicesSettings.CustomTypes.Default);

    private bool Filtered => _Flag is not null || OnlyToTreat || !string.IsNullOrWhiteSpace(_Search);

    protected override async Task OnParametersSetAsync()
    {
        if (_LoadedKey == RefreshKey)
            return;
        _LoadedKey = RefreshKey;
        _Types = ServiceCategories.ParseTypes(await _Settings.GetTextAsync(ServicesSettings.CustomTypes));
        _RefreshHours = await _Settings.GetIntegerAsync(ServicesSettings.RefreshHours);
        await _Access.EnsureLoadedAsync();
        try
        {
            await LoadAsync();
        }
        finally
        {
            await Reading.InvokeAsync(new ReportReading(false));
        }
        if (_Timer is null)
        {
            _IdlePollSeconds = await _Settings.GetIntegerAsync(ServicesSettings.IdlePollSeconds);
            _Timer = new Timer(_ => _ = InvokeAsync(ReadProgressAsync), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        _Disposed = true;
        _Timer?.Dispose();
    }

    private async Task LoadAsync()
    {
        // Same rule as the API (which validates again): a refused period is not sent, the figures shown stay.
        var bounds = ServicePeriods.Bounds(_Period, DateTimeOffset.Now, TimeZoneInfo.Local);
        _PeriodError = bounds is { } b ? ServicePeriods.Validate(b.From, b.To, DateTimeOffset.Now) : null;
        if (bounds is not { } period || _PeriodError is not null)
            return;
        var request = _Loads.Next();
        var reading = _Api.GetServicesAsync(period.From, period.To);
        var links = _Api.GetLinksAsync();
        var software = _Api.GetPortsSoftwareAsync();
        var response = await reading;
        var linked = await links;
        var ports = (await software).Data;
        // Reading of another period (24 h at opening, then the saved period) overtaken by the next one: never applied after it.
        if (!_Loads.IsCurrent(request) || _Disposed)
            return;
        (_Read, _Error) = response.Success ? (response.Data, null) : (_Read, response.Error);
        _Links = linked.Data ?? _Links;
        // Fresh reading of the list: the rows re-read one by one (Reading view) no longer need to be kept apart.
        _Refreshed.Clear();
        if (ports is not null && _Read is not null)
            _Software = ServicesReportRules.PortsByGuest(_Read, ports);
    }

    /// <summary>
    ///     Software behind the ports (Versions and vulnerabilities): engine and version, exposed version, risk, grouped by VM read (same object as
    ///     its services, since two datacenters can have the same number).
    /// </summary>
    private Dictionary<GuestServicesDto, Dictionary<int, PortSoftwareDto>> _Software = new(ReferenceEqualityComparer.Instance);

    /// <summary>CSV of the list as displayed (filtered, sorted): one row per service, without secrets.</summary>
    private string ListCsv(IReadOnlyList<ServiceListRow> rows) => CsvExport.Build(rows,
    [
        new CsvColumn<ServiceListRow>("VM", r => r.Guest.Name),
        new CsvColumn<ServiceListRow>(T("Datacenter"), r => r.DatacenterName),
        new CsvColumn<ServiceListRow>(T("Nœud"), r => r.Guest.Node),
        new CsvColumn<ServiceListRow>(T("Adresse"), r => r.Guest.Address),
        new CsvColumn<ServiceListRow>(T("Service"), r => r.Role),
        new CsvColumn<ServiceListRow>(T("Interne"), r => r.Service.Internal),
        new CsvColumn<ServiceListRow>(T("Port"), r => r.Service.Port),
        new CsvColumn<ServiceListRow>(T("Moteur et version"), r => PortSoftware(r.Guest, r.Service.Port)?.Engine),
        new CsvColumn<ServiceListRow>(T("Version exposée"), r => PortSoftware(r.Guest, r.Service.Port)?.Exposed),
        new CsvColumn<ServiceListRow>(T("Failles"), r => PortSoftware(r.Guest, r.Service.Port) is { Risk: var risk } && VulnerabilityDisplay.Shown(risk) ? VulnerabilityDisplay.Label(risk) : ""),
        new CsvColumn<ServiceListRow>(T("Lien"), r => r.Service.Internal ? "" : r.Service.Url)
    ]);

    private PortSoftwareDto? PortSoftware(GuestServicesDto guest, int port) =>
        _Software.TryGetValue(guest, out var ports) && ports.TryGetValue(port, out var software) ? software : null;

    /// <summary>Progress of the background reading; when a reading ends, the services are read again.</summary>
    /// <summary>Reading of the services replaced by the next one (period changed): the older one is never applied.</summary>
    private readonly Entities.Services.RequestSequence _Loads = new();

    private async Task ReadProgressAsync()
    {
        if (_Disposed)
            return;
        var wasRunning = _Progress?.Running == true;
        try
        {
            _Progress = (await _Api.GetServicesProgressAsync()).Data;
            if (wasRunning && _Progress?.Running != true)
                await LoadAsync();
        }
        finally
        {
            // Only one retry at a time: 2 s during a reading, the setting (30 s) otherwise.
            if (!_Disposed)
                _Timer?.Change(ServicesReportRules.PollDelay(_Progress?.Running == true, _IdlePollSeconds), Timeout.InfiniteTimeSpan);
        }
        if (wasRunning || _Progress?.Running == true)
            StateHasChanged();
    }

    /// <summary>Service kept by the filters: flag of the chosen tile, "Only items to handle", search (title, databases, container included).</summary>
    private bool Keep(GuestServicesDto guest, GuestServiceDto service) =>
        (ServiceSquares.Matches(guest, service, _Search)
         || (_Search.Trim() is { Length: > 0 } text && PortSoftware(guest, service.Port)?.Engine?.Contains(text, StringComparison.OrdinalIgnoreCase) == true))
        && ServicesReportRules.FlagKeeps(service, _Flag, OnlyToTreat);

    /// <summary>
    ///     Chosen view, kept in the address ("?view=links&amp;dc=…", can be pasted); links open on one datacenter (the first that has some),
    ///     all together they would be unreadable.
    /// </summary>
    private void ShowView(View view)
    {
        _View = view;
        if (view == View.Links && _DatacenterId.Length == 0 && _Read is { Count: > 1 })
            _DatacenterId = _Links.Links.Select(l => l.From.DatacenterId ?? l.To.DatacenterId).FirstOrDefault(d => d is not null) ?? _Read[0].DatacenterId;
        SaveInAddress();
    }

    /// <summary>Tabs of the datacenter bar: the number of services read.</summary>
    private IReadOnlyList<DatacenterTabItem> DcTabs =>
        [.. (_Read ?? []).Select(dc => new DatacenterTabItem(dc.DatacenterId, dc.DatacenterName, Count: ServicesReportRules.ServiceCount([dc], dc.DatacenterId)))];

    private void SelectDatacenter(string id)
    {
        _DatacenterId = id;
        SaveInAddress();
    }

    private void SaveInAddress() =>
        _Nav.NavigateTo(_Nav.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["view"] = ServicesReportRules.QueryOf(_View), ["dc"] = _DatacenterId.Length > 0 ? _DatacenterId : null,
            // Old link "?affichage=liste": removed, the list is the "Cards / List" choice kept for the person.
            ["affichage"] = null
        }), replace: true);

    /// <summary>Client filter ("?client="): VMs of the chosen client; null: all. While its VMs are being read, none is shown.</summary>
    [SupplyParameterFromQuery(Name = "client")]
    public string? ClientQuery { get; set; }

    private ReportClientVms? _Client;

    private IReadOnlySet<(string DatacenterId, int VmId)>? ClientScope =>
        string.IsNullOrEmpty(ClientQuery) ? null : _Client is { } c && c.Code == ClientQuery ? c.Vms : new HashSet<(string, int)>();

    protected override void OnInitialized()
    {
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(_Nav.Uri).Query);
        _View = ServicesReportRules.ViewOf(query["view"]);
        // "?dc=labo": the Reports page has already re-read the name, the table knows it.
        _DatacenterId = RouteNames.DatacenterId(query["dc"]) ?? query["dc"] ?? "";
        _List = query["affichage"] == "liste";
    }

    /// <summary>Hover on the name: the datacenter when the page shows several (two VMs can have the same name).</summary>
    private string VmHint(ServiceVmSquare square) => _Read is { Count: > 1 } ? $"{square.Guest.Name} · {square.DatacenterName}" : square.Guest.Name;

    /// <summary>Small round buttons for the period: 1 d, 1 w, 1 m, All (short label, full duration on hover).</summary>
    private static readonly (ServicePeriodKind Kind, string Chip, string Label)[] PeriodChoices =
        [(ServicePeriodKind.Day, "1 j", "Sur 24 h"), (ServicePeriodKind.Week, "1 s", "Sur 7 jours"), (ServicePeriodKind.Month, "1 m", "Sur 30 jours"), (ServicePeriodKind.All, "Tous", "Sur tout l'historique")];

    /// <summary>A custom period saved by an older version has no round button: back to 24 h.</summary>
    private void SetPeriod(ServicePeriod period) => _Period = period.Kind == ServicePeriodKind.Custom ? ServicePeriod.Default : period;

    /// <summary>Chosen round button: saved for the person, then read again.</summary>
    private async Task OnPeriodKindAsync(ServicePeriodKind kind)
    {
        SetPeriod(new ServicePeriod(kind));
        await ApplyPeriodAsync();
    }

    private async Task ApplyPeriodAsync()
    {
        await LoadAsync();
        if (_PeriodError is not null)
            return;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", ServicePeriods.Preference, ServicePeriods.Format(_Period));
        }
        catch (JSException)
        {
            // Preference not saved: the period changes anyway.
        }
    }

    private bool Linked(string datacenterId, int vmId) => ServicesReportLinkRules.Linked(_Links.Links, datacenterId, vmId);

    private bool Shows(DatacenterServicesDto dc, GuestServicesDto g) =>
        ServicesReportRules.Shows(g, Linked(dc.DatacenterId, g.VmId), _VmFilter, Filtered, OnlyToTreat, _Search, s => Keep(g, s));

    /// <summary>Services of a VM shown by its card: those kept by the filters, all of them when nothing is filtered.</summary>
    private List<GuestServiceDto> VisibleServices(GuestServicesDto guest) => guest.Services.Where(s => Keep(guest, s) || !Filtered).ToList();

    /// <summary>Rows of the Reading view, from the page's readings and those re-read one by one.</summary>
    private List<ServicesReadingRow> ReadingRows(IReadOnlyList<DatacenterServicesDto> shown) => ServicesReadingRows.Of(shown, _Refreshed);

    /// <summary>Rows re-read one by one ("Read again"), by datacenter and VM: the row changes at once, without waiting for the next reading.</summary>
    private readonly Dictionary<(string DatacenterId, int VmId), GuestServicesDto> _Refreshed = [];

    /// <summary>VMs being re-read ("Read again" button greyed out, spinning icon).</summary>
    private readonly HashSet<(string DatacenterId, int VmId)> _Rereading = [];

    private bool _ReloadingAll;
    private bool _Detecting;
    private bool _Disposed;
    private long _IdlePollSeconds = 30;

    /// <summary>"Read again" on a VM: immediate reading through its node (read-only, no effect on the VM), then the row updates.</summary>
    private async Task RereadAsync(ServicesReadingRow row)
    {
        var key = (row.DatacenterId, row.VmId);
        if (!_Rereading.Add(key))
            return;
        try
        {
            var response = await _Api.RefreshGuestServicesAsync(row.DatacenterId, row.VmId);
            if (response.Success && response.Data is { } fresh)
            {
                _Refreshed[key] = fresh;
                _Error = null;
            }
            else
            {
                _Error = response.Error;
            }
        }
        finally
        {
            _Rereading.Remove(key);
        }
    }

    /// <summary>
    ///     "Run the detection": starts the pass that reads all VMs (same code as the 24 h one, refused if it is already running), then follows
    ///     the progress bar to the end and re-reads the list.
    /// </summary>
    private async Task DetectAllAsync()
    {
        if (_Detecting)
            return;
        _Detecting = true;
        try
        {
            var response = await _Api.DetectServicesAsync();
            if (!response.Success)
            {
                _Error = response.Error;
                return;
            }

            _Error = null;
            // The pass starts a moment after the job: we wait to see it running (10 s at most), then to see it finished.
            var seen = false;
            for (var tries = 0; !_Disposed && (tries < 20 || seen); tries++)
            {
                await Task.Delay(500);
                _Progress = (await _Api.GetServicesProgressAsync()).Data;
                StateHasChanged();
                if (_Progress?.Running == true)
                    seen = true;
                else if (seen)
                    break;
            }

            await LoadAsync();
        }
        finally
        {
            _Detecting = false;
        }
    }

    /// <summary>Refresh the display (small icon): the reading already done in the background is read again, without restarting anything; progress updated.</summary>
    private async Task ReloadAllAsync()
    {
        _ReloadingAll = true;
        try
        {
            await LoadAsync();
            await ReadProgressAsync();
        }
        finally
        {
            _ReloadingAll = false;
        }
    }

    private static ServiceListRow Row(DatacenterServicesDto dc, GuestServicesDto guest, GuestServiceDto service) =>
        new(dc.DatacenterId, dc.DatacenterName, guest, service, GuestServiceDisplay.Role(service));

    private void SortBy(ServiceListColumn column)
    {
        _SortDescending = _SortColumn == column && !_SortDescending;
        _SortColumn = column;
    }

    /// <summary>The window that updates this software on its VM.</summary>
    private async Task OpenUpdateAsync(string datacenterId, int vmId, string package, FixDto fix)
    {
        if (_PackagesDialog is not null)
            await _PackagesDialog.OpenForPackageAsync([new GuestTarget { DatacenterId = datacenterId, VmId = vmId }], package, fix.Version, fix.Packages, fix.Fixed);
    }

    /// <summary>"Cards" or "List": choice saved for the person (interface preferences).</summary>
    private Task ShowDisplayAsync(bool list)
    {
        _List = list;
        return SavePreferenceAsync(ServiceListRules.DisplayPreference, list ? ServiceListRules.ListValue : "");
    }

    /// <summary>"Vulnerability severity": on the badges or not, choice saved for the person.</summary>
    private Task ShowSeverityAsync(bool shown)
    {
        _Severity = shown;
        return SavePreferenceAsync(ServiceListRules.SeverityPreference, shown ? "" : ServiceListRules.HiddenValue);
    }

    private async Task SavePreferenceAsync(string key, string value)
    {
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", key, value);
        }
        catch (JSException)
        {
            // Preference not saved: the display changes anyway.
        }
    }
}
