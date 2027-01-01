using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components;
using Wilco.Shared.Components.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Pages.Reports;

/// <summary>Vulnerabilities report: filters, loading, scan, package updates, CSV export (the markup and its fragments stay in VulnerabilitiesReport.razor).</summary>
public sealed partial class VulnerabilitiesReport
{
    /// <summary>Preference of the person: the view by VM (otherwise by software).</summary>
    private const string ViewPreference = "failles-vue";

    private const string ByVmValue = "vm";

    /// <summary>Quoted VMs shown by default on one line; the rest as "+N".</summary>
    private const int ShownGuests = 4;

    /// <summary>Changes at each "Read now" of the Reports page.</summary>
    [Parameter]
    public int RefreshKey { get; set; }

    /// <summary>New reading announced in the header ("Read now"): in progress, then finished with the time of the reading.</summary>
    [Parameter]
    public EventCallback<ReportReading> Reading { get; set; }

    /// <summary>Open rows (software and version): several at once, a new click closes.</summary>
    private readonly HashSet<string> _Open = new(StringComparer.Ordinal);

    private int _LoadedKey = -1;
    private VulnerabilityReportDto? _Report;
    private ErrorDetail? _Error;
    private bool _ByVm;
    private bool _ShowUnread;
    private bool _Retrying;
    private string _Dc = "";
    private string _Search = "";

    /// <summary>"My VMs" pressed: only the VMs created by the person.</summary>
    private bool _Mine;

    /// <summary>Their visible VMs (datacenter, number), read from the audit log; null: not read yet or unreadable.</summary>
    private HashSet<(string DatacenterId, int VmId)>? _MineSet;

    /// <summary>VM / Node filter (host vulnerabilities): "vm", "node", empty for all.</summary>
    [SupplyParameterFromQuery(Name = "object")]
    public string? Kind { get; set; }

    /// <summary>Object ("?object=") and VM ("?vm=") filters, which the list also applies: the tiles follow them.</summary>
    private bool InScope(GuestRefDto guest) => VulnerabilitiesReportRules.InScope(Kind, _Vm, guest);

    private static IReadOnlyList<SelectOption<string>> KindOptions => [new("", T("Tout")), new("vm", T("VM")), new("node", T("Hôtes"))];

    /// <summary>Hosts read in this report: without any, the VM or host buttons are not shown.</summary>
    private bool HasHosts => _Report is { } report && (report.ReadNodes > 0 || report.Guests.Any(g => g.Guest.Node is not null));

    private IReadOnlyList<SelectOption<string>> OsOptions =>
        [.. OsChoices.Select(c => new SelectOption<string>(c.Value, c.Value == OsMajorRules.Unknown ? T("OS inconnu") : c.Value) { Count = c.Count })];

    private IReadOnlySet<string> OsSelected => OsMajorRules.Parse(OsQuery);

    private void OsChanged(IReadOnlySet<string> selected) => NavigateFilter("os", OsMajorRules.Format(selected) ?? "");

    /// <summary>Tabs of the datacenter bar: the number of machines that have a vulnerability.</summary>
    private static IReadOnlyList<DatacenterTabItem> DcTabs(VulnerabilityReportDto report) =>
        [.. report.Datacenters.Select(dc => new DatacenterTabItem(dc.DatacenterId, dc.DatacenterName, Count: VulnerabilitiesReportRules.FlawedMachineCount(report, dc.DatacenterId)))];

    /// <summary>Chosen datacenter (empty: all), written in the address without stacking the history.</summary>
    private void SelectDatacenter(string id)
    {
        _Dc = id;
        _Nav.NavigateTo(_Nav.GetUriWithQueryParameter("dc", id.Length > 0 ? id : null), replace: true);
    }

    private void NavigateFilter(string name, string value) => _Nav.NavigateTo(_Nav.GetUriWithQueryParameter(name, value.Length > 0 ? value : null));

    /// <summary>Page of the VM (Software tab) or of the node (Vulnerabilities tab).</summary>
    private static string GuestHref(GuestRefDto guest) => VulnerabilitiesReportRules.GuestHref(guest);

    private ErrorDetail? _MineError;

    /// <summary>Filter of a tile ("?risk=kev", "?risk=critical"…), read from the address at each navigation; null: the whole list.</summary>
    [SupplyParameterFromQuery(Name = "risk")]
    public string? RiskQuery { get; set; }

    private string? Risk => VulnerabilityTileFilter.Parse(RiskQuery);

    /// <summary>VM from the address ("?vm=dc:n"), null: all.</summary>
    private (string DatacenterId, int VmId)? _Vm;

    /// <summary>"Real risk" sort (otherwise "Severity"): the one in the address, otherwise the session's.</summary>
    private bool _RealRisk;

    private void SortBy(bool realRisk)
    {
        _RealRisk = realRisk;
        _Sort.Set(realRisk, _Nav);
    }

    /// <summary>VM from the address ("?vm=dc:n") and datacenter ("?dc="), re-read at each navigation (browser Back included).</summary>
    [SupplyParameterFromQuery(Name = "vm")]
    public string? VmQuery { get; set; }

    [SupplyParameterFromQuery(Name = "dc")]
    public string? DcQuery { get; set; }

    private (string? Vm, string? Dc)? _SeenAddress;

    protected override void OnInitialized() => _RealRisk = _Sort.Read(_Nav);

    /// <summary>?vm and ?dc changed (same report, other address): the VM and the datacenter tab follow the address.</summary>
    private void FollowAddress()
    {
        if (_SeenAddress == (VmQuery, DcQuery))
            return;
        _SeenAddress = (VmQuery, DcQuery);
        _Vm = VulnerabilitiesReportRules.ParseVm(VmQuery);
        _Dc = RouteNames.DatacenterId(DcQuery) ?? DcQuery ?? "";
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;
        try
        {
            if (await _Js.InvokeAsync<string?>("uiPrefs.get", ViewPreference) == ByVmValue)
            {
                _ByVm = true;
                StateHasChanged();
            }
        }
        catch (JSException)
        {
            // Unreadable preference: by software.
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        FollowAddress();
        if (_LoadedKey == RefreshKey)
            return;
        _LoadedKey = RefreshKey;
        try
        {
            await LoadAsync();
        }
        finally
        {
            await Reading.InvokeAsync(new ReportReading(false));
        }
    }

    /// <summary>Their VMs, re-read from the audit log: if unreadable, "My VMs" is greyed out and the list stays complete.</summary>
    private async Task LoadMineAsync()
    {
        var response = await _Api.GetMyGuestsAsync();
        if (response.Success && response.Data is { } mine)
            (_MineSet, _MineError) = (mine.Guests.Select(g => (g.DatacenterId, g.VmId)).ToHashSet(), null);
        else
            (_MineSet, _MineError, _Mine) = (null, response.Error ?? ErrorDetail.FromMessage(T("Journal d'audit injoignable.")), false);
    }

    private bool IsMine(GuestRefDto guest) =>
        (!_Mine || (_MineSet?.Contains((guest.DatacenterId, guest.VmId)) ?? true)) && ReportClientScope.Keeps(ClientScope, guest.DatacenterId, guest.VmId);

    /// <summary>Client filter ("?client="): VMs of the chosen client; null: all. While its VMs are being read, none is shown.</summary>
    [SupplyParameterFromQuery(Name = "client")]
    public string? ClientQuery { get; set; }

    private ReportClientVms? _Client;

    private IReadOnlySet<(string DatacenterId, int VmId)>? ClientScope =>
        string.IsNullOrEmpty(ClientQuery) ? null : _Client is { } c && c.Code == ClientQuery ? c.Vms : new HashSet<(string, int)>();

    private VulnerabilityHistoryDto? _History;

    /// <summary>
    ///     First time the worst vulnerability of a row was seen on one of its VMs, if it is after the start of the history (otherwise it was
    ///     already there); null: not new, or history not read yet.
    /// </summary>
    private DateTimeOffset? NewSince(VulnerableSoftwareDto row)
    {
        if (_History is not { Since: { } start } history || row.Worst is not { } worst)
            return null;
        var seen = history.Open.Where(o => o.VulnerabilityId == worst.Id && row.Guests.Any(g => g.DatacenterId == o.DatacenterId && g.VmId == o.VmId))
            .Select(o => (DateTimeOffset?)o.FirstSeen).Min();
        return seen is { } at && at > start.AddDays(1) ? at : null;
    }

    private async Task LoadAsync()
    {
        // The three readings together (one after the other, the page would wait for three round trips).
        var mine = _MineSet is null ? LoadMineAsync() : Task.CompletedTask;
        var reading = _Api.GetVulnerabilitiesAsync();
        var muting = _Api.GetVulnerabilityMutesAsync();
        var history = _Api.GetVulnerabilityHistoryAsync();
        await mine;
        var response = await reading;
        (_Report, _Error) = response.Success ? (response.Data, null) : (_Report, response.Error);
        // Current mutes: a review date that has passed no longer counts, the vulnerability comes back into the report by itself.
        var mutes = await muting;
        _Mutes = mutes.Success && mutes.Data is { } listed ? VulnerabilitiesReportRules.ActiveMutes(listed, DateOnly.FromDateTime(DateTime.Today)) : _Mutes;
        // Reports in the database: "new since" and "fixed on", from the saved passes; if unreadable, the page stays complete.
        var stored = await history;
        _History = stored.Success ? stored.Data : _History;
        if (_Report?.ScanBlocked is not null)
            WatchScan();
        else
            _Started = null;
    }

    private bool _Scanning;

    /// <summary>Job number of the scan started by this click (empty if unknown): "Scan started ›" instead of the greyed state, until it ends.</summary>
    private string? _Started;
    private readonly CtsSlot _Watch = new();
    private bool _Watching;

    /// <summary>"Scan all VMs and LXCs": the job starts, the button is greyed out until it ends.</summary>
    private async Task ScanAsync()
    {
        if (_Scanning)
            return;

        _Scanning = true;
        var response = await _Api.ScanVulnerabilitiesAsync();
        _Scanning = false;
        if (!response.Success)
        {
            _Toasts.ShowError(response.Error, T("Scan non lancé"), T("Scanner toutes les VM et LXC"));
            await LoadAsync();
            return;
        }

        _Started = response.Data!.JobId;
        // Scan as a job: My tasks shows it, without a toast; without a job (nothing to scan), the success message.
        if (_Started.Length == 0)
            _Toasts.ShowSuccess(string.Format(CultureInfo.CurrentCulture, Messages.Vuln_Scan_Started, response.Data.Count));
        await LoadAsync();
    }

    /// <summary>Scan in progress: the report re-read every 10 s, until the button is released (only one loop at a time).</summary>
    private void WatchScan()
    {
        if (_Watching)
            return;
        _Watching = true;
        var token = _Watch.Renew();
        _ = InvokeAsync(async () =>
        {
            try
            {
                while (_Report?.ScanBlocked is not null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), token);
                    var response = await _Api.GetVulnerabilitiesAsync(ct: token);
                    if (response.Success)
                        _Report = response.Data;
                    if (_Report?.ScanBlocked is null)
                        _Started = null;
                    StateHasChanged();
                }
            }
            catch (OperationCanceledException)
            {
                // Page left.
            }
            finally
            {
                _Watching = false;
            }
        });
    }

    public void Dispose()
    {
        _Watch.Dispose();
    }

    /// <summary>"Retry": re-reads the databases right away (the last reading stays if they still do not answer).</summary>
    private async Task RetryAsync()
    {
        if (_Retrying)
            return;

        _Retrying = true;
        var response = await _Api.GetVulnerabilitiesAsync(refresh: true);
        (_Report, _Error) = response.Success ? (response.Data, null) : (_Report, response.Error);
        _Retrying = false;
    }

    private async Task ShowByVmAsync(bool byVm)
    {
        _ByVm = byVm;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", ViewPreference, byVm ? ByVmValue : "");
        }
        catch (JSException)
        {
            // Preference not saved: the view changes anyway.
        }
    }

    private void ClearVm()
    {
        _Vm = null;
        _Nav.NavigateTo(_Nav.GetUriWithQueryParameter("vm", (string?)null), replace: true);
    }

    private string? VmName((string DatacenterId, int VmId) vm) => VulnerabilitiesReportRules.VmName(_Report, vm);

    /// <summary>Hidden families of the banner of up-to-date machines waiting for a fix ("?hide-awaiting=vm,docker"): their up-to-date systems waiting for a fix leave the list, the tiles and the counts.</summary>
    [SupplyParameterFromQuery(Name = "hide-awaiting")]
    public string? AwaitingHiddenQuery { get; set; }

    /// <summary>Chosen systems ("?os=Debian 12" or "?os=Debian 12,Ubuntu 24.04", "?" for unknown ones; several = union): only their machines remain, in the list, tiles and banner.</summary>
    [SupplyParameterFromQuery(Name = "os")]
    public string? OsQuery { get; set; }

    private VulnerabilityReportDto? _OsFor;
    private IReadOnlyList<(string Value, int Count)> _OsChoices = [];

    /// <summary>Systems present in the report (once per machine), with their number of machines.</summary>
    private IReadOnlyList<(string Value, int Count)> OsChoices
    {
        get
        {
            if (!ReferenceEquals(_OsFor, _Report))
            {
                _OsFor = _Report;
                _OsChoices = _Report is null
                    ? []
                    : OsMajorRules.Options(_Report.Guests.Select(g => g.Guest).Concat(_Report.Unread.Select(u => u.Guest)).Concat(_Report.Awaiting.Select(a => a.Guest))
                        .DistinctBy(g => (g.DatacenterId, g.VmId, g.Node)).Select(g => g.Os));
            }

            return OsMajorRules.WithCurrent(_OsChoices, OsQuery);
        }
    }

    private AwaitingFamilies HiddenFamilies => AwaitingFamilies.Parse(AwaitingHiddenQuery);

    private bool Keeps(GuestRefDto guest) =>
        KeepsBase(guest) && !(HiddenFamilies is { Hidden.Count: > 0 } hidden && hidden.Hides(guest.Family) && AwaitingKeys(_Report).Contains((guest.DatacenterId, guest.VmId, guest.Node)));

    private VulnerabilityReportDto? _AwaitingFor;
    private HashSet<(string DatacenterId, int VmId, string? Node)> _AwaitingSet = [];

    /// <summary>The up-to-date systems waiting for a fix, as a set (recomputed at each new report).</summary>
    private HashSet<(string DatacenterId, int VmId, string? Node)> AwaitingKeys(VulnerabilityReportDto? report)
    {
        if (!ReferenceEquals(_AwaitingFor, report))
        {
            _AwaitingFor = report;
            _AwaitingSet = [.. report?.Awaiting.Select(a => (a.Guest.DatacenterId, a.Guest.VmId, a.Guest.Node)) ?? []];
        }

        return _AwaitingSet;
    }

    /// <summary>Common filters without the hidden families: the banner badges are counted with them, otherwise a hidden badge would disappear.</summary>
    private bool KeepsBase(GuestRefDto guest) =>
        VulnerabilitiesReportRules.KeepsBase(guest, _Dc, Kind, OsQuery, _Vm) && IsMine(guest);

    /// <summary>VMs read that are shown (chosen datacenter); "My VMs": their own running ones, minus those not read.</summary>
    private int Read(VulnerabilityReportDto report)
    {
        return VulnerabilitiesReportRules.ReadCount(report, _Dc, _Mine, _MineSet);
    }

    /// <summary>Rows by software kept by the filters (datacenter, VM, search), their VMs reduced to those kept.</summary>
    private List<VulnerableSoftwareDto> Rows(VulnerabilityReportDto report)
    {
        var search = _Search.Trim();
        return
        [
            .. report.Software.Select(s => s with { Guests = [.. s.Guests.Where(Keeps)] })
                .Where(s => s.Guests.Count > 0)
                .Where(s => VulnerabilitiesReportRules.MatchesSoftware(s, search, VulnerabilityDisplay.Category(s.Category)))
        ];
    }

    private static string RowKey(VulnerableSoftwareDto row) => VulnerabilitiesReportRules.RowKey(row);

    private static List<GuestTarget> Targets(IEnumerable<GuestRefDto> guests) => VulnerabilitiesReportRules.Targets(guests);

    private void Toggle(VulnerableSoftwareDto row)
    {
        if (!_Open.Remove(RowKey(row)))
        {
            _Open.Add(RowKey(row));
            if (CanUpdateRow(row) && row.Fix?.Package is not null && !_Blocked.ContainsKey(RowKey(row)))
                _ = InvokeAsync(() => LoadBlockedAsync(row));
        }
    }

    // ------------------------------------------------------------------ package updates

    private GuestPackagesDialog? _PackagesDialog;

    /// <summary>Checked VMs of the view by VM (datacenter, number).</summary>
    private readonly HashSet<(string, int)> _Checked = [];

    /// <summary>Open rows: what greys out "Update" (none of their VMs qualifies), null: enabled; absent: not read yet.</summary>
    private readonly Dictionary<string, string?> _Blocked = new(StringComparer.Ordinal);

    /// <summary>The right to update VM packages (Configure VMs).</summary>
    private bool CanUpdate => _Access.Has(Capabilities.VmConfig);

    /// <summary>"Update" for a VM: "Configure VMs" on it, its pool or its datacenter; for a host: its maintenance.</summary>
    private bool CanUpdateGuest(GuestRefDto guest) => CanUpdate && (guest.Node is { } node ? _Access.HoldsMaintenance(guest.DatacenterId, node)
        : _Access.HoldsOnGuest(Capabilities.VmConfig, guest.DatacenterId, guest.VmId, guest.Pool));

    /// <summary>"Update" for a software: the right on at least one of its VMs (the API sets aside the others), never offered just to be refused on click.</summary>
    private bool CanUpdateRow(VulnerableSoftwareDto row) => row.Guests.Any(CanUpdateGuest);

    private VulnerabilityMuteDialog? _MuteDialog;
    private VulnerabilityMutesDialog? _MutesDialog;
    private IReadOnlyList<VulnerabilityMuteDto> _Mutes = [];

    private async Task ShowMutesAsync()
    {
        if (_MutesDialog is not null)
            await _MutesDialog.ShowAsync();
    }

    private async Task MuteAsync((VulnerabilityDto Vulnerability, string? Package) target)
    {
        if (_MuteDialog is not null)
            await _MuteDialog.ShowAsync(target.Vulnerability, target.Package);
    }


    /// <summary>An open row: its VMs read by the window; if all are set aside (SSH key script, Windows, stopped), the first reason.</summary>
    private async Task LoadBlockedAsync(VulnerableSoftwareDto row)
    {
        // Hosts only: nothing to ask, the window says what to do with them.
        if (Targets(row.Guests).Count == 0)
            return;
        var response = await _Api.PlanGuestPackagesAsync(new GuestPackagesPlanRequest { Targets = Targets(row.Guests), Packages = row.Fix?.Packages ?? [] });
        _Blocked[RowKey(row)] = response.Data is { Guests: { Count: > 0 } guests } && guests.All(g => g.Blocked is not null) ? guests[0].Blocked : null;
        StateHasChanged();
    }

    private string? UpdateBlocked(VulnerableSoftwareDto row) =>
        _Access.IsViewingAs ? T("Lecture seule (voir comme)") : _Blocked.GetValueOrDefault(RowKey(row));

    /// <summary>"Update openssl on 2 VMs" in the detail of a row: the window on its VMs, this package and those of its source (or these KBs).</summary>
    private async Task OpenPackageAsync(VulnerableSoftwareDto row, FixDto fix)
    {
        if (_PackagesDialog is not null && fix.Package is { } package)
            await _PackagesDialog.OpenForPackageAsync(Targets(row.Guests), package, fix.Version, fix.Packages, fix.Fixed, VulnerabilitiesReportRules.Hosts(row.Guests));
    }

    /// <summary>Checked rows of the view by software (<see cref="VulnerabilitiesReportRules.RowKey" />); those hidden by a filter no longer count.</summary>
    private readonly HashSet<string> _CheckedSoftware = new(StringComparer.Ordinal);

    private void CheckSoftware(string key, bool on)
    {
        if (on)
            _CheckedSoftware.Add(key);
        else
            _CheckedSoftware.Remove(key);
    }

    /// <summary>Hosts that carry a software of these rows with a fix.</summary>
    private static List<GuestRefDto> HostsOf(IEnumerable<VulnerableSoftwareDto> rows) =>
        VulnerabilitiesReportRules.Hosts(rows.Where(VulnerabilitiesReportRules.HasUpdate).SelectMany(r => r.Guests));

    /// <summary>What the window does for these rows: their VMs alone when there are some; only hosts, the window opens on their maintenance.</summary>
    private SoftwareUpdateTargets SoftwarePlan(IReadOnlyList<VulnerableSoftwareDto> rows)
    {
        var onVms = rows.Where(r => r.Guests.Any(g => g.Node is null)).ToList();
        var plan = VulnerabilitiesReportRules.SoftwareUpdatePlan(onVms.Count > 0 ? onVms : rows, _Access.IsViewingAs);
        return plan.Guests.Count == 0 && plan.Packages.Count > 0 && !_Access.IsViewingAs ? plan with { Blocked = null } : plan;
    }

    /// <summary>Update of rows by software (checkboxes, "Update everything"): the window on all their VMs and their packages or KBs.</summary>
    private async Task UpdateSoftwareAsync(IReadOnlyList<VulnerableSoftwareDto> rows)
    {
        var plan = SoftwarePlan(rows);
        if (_PackagesDialog is not null && plan.Blocked is null)
            await _PackagesDialog.OpenForPackageAsync(Targets(plan.Guests), plan.Packages[0], null, plan.Packages, 0, HostsOf(rows));
    }

    private void Check((string, int) key, bool on)
    {
        if (on)
            _Checked.Add(key);
        else
            _Checked.Remove(key);
    }

    /// <summary>"Update packages" of the grouped bar: the window on the checked VMs (those that do not qualify are set aside with their reason).</summary>
    private async Task OpenPackagesAsync(IReadOnlyList<VulnerableGuestDto> guests)
    {
        if (_PackagesDialog is not null && guests.Count > 0)
            await _PackagesDialog.OpenAsync(Targets(guests.Select(g => g.Guest)), VulnerabilitiesReportRules.Hosts(guests.Select(g => g.Guest)));
    }

    /// <summary>"Fix" of the bulk bar greyed out: view as, nothing fixable, Windows and Linux mixed, too many packages; null: enabled.</summary>
    private string? ResolveBlocked(IReadOnlyList<VulnerableGuestDto> guests) => VulnerabilitiesReportRules.ResolveBlocked(VmsFirst(guests), _Access.IsViewingAs);

    /// <summary>What the bar counts: VMs, hosts, or both.</summary>
    private static string CheckedNoun(IReadOnlyCollection<VulnerableGuestDto> rows) =>
        rows.All(g => g.Guest.Node is null) ? T("VM") : rows.Any(g => g.Guest.Node is null) ? T("machines") : rows.Count == 1 ? T("hôte") : T("hôtes");

    /// <summary>Tooltip of an update: <paramref name="onVms" />, or how the hosts are updated when there are only hosts.</summary>
    private static string UpdateHint(IEnumerable<GuestRefDto> guests, string onVms) =>
        guests.All(g => g.Node is not null) ? T("Un hôte à la fois, par la clé SSH ; les VM restent en place") : onVms;

    /// <summary>The VMs when there are some with a fix, otherwise the hosts: the packages of a host are never asked from a VM.</summary>
    private static IReadOnlyList<VulnerableGuestDto> VmsFirst(IReadOnlyList<VulnerableGuestDto> guests) =>
        guests.Any(g => g.Guest.Node is null && g.Fixes.Count > 0) ? [.. guests.Where(g => g.Guest.Node is null)] : guests;

    /// <summary>"Fix" for the checked VMs: the updates window on the packages or KBs that fix their vulnerabilities.</summary>
    private async Task ResolveAsync(IReadOnlyList<VulnerableGuestDto> guests)
    {
        var chosen = VmsFirst(guests).Where(g => g.Fixes.Count > 0).ToList();
        var fixes = chosen.SelectMany(g => g.Fixes).Distinct(StringComparer.Ordinal).ToList();
        if (_PackagesDialog is not null && ResolveBlocked(guests) is null && fixes.Count > 0)
            await _PackagesDialog.OpenForPackageAsync(Targets(chosen.Select(g => g.Guest)), fixes[0], null, fixes, 0, VulnerabilitiesReportRules.Hosts(guests.Where(g => g.Fixes.Count > 0).Select(g => g.Guest)));
    }

    /// <summary>At-risk packages of a system, in their own rows ("openssl, sudo").</summary>
    private static IReadOnlyList<string> SystemPackages(IReadOnlyList<VulnerableSoftwareDto> rows, VulnerableSoftwareDto system) =>
        VulnerabilitiesReportRules.SystemPackages(rows, system);

    /// <summary>What to do for the closed row: "No fix yet" (greyed out) for vulnerabilities without a fixed version, outside end of support.</summary>
    private static bool NoFixYet(VulnerableSoftwareDto row) => VulnerabilitiesReportRules.NoFixYet(row);

    private static int Percent(int done, int total) => VulnerabilitiesReportRules.Percent(done, total);

    private static string FreshText(DateTimeOffset at) => VulnerabilitiesReportRules.FreshText(at, DateTime.Now);

    private static string FamilyLabel(GuestFamily family) => VulnerabilitiesReportRules.FamilyLabel(family);

    /// <summary>Rows shown at the last render (filters included): the CSV export takes them as they are.</summary>
    private IReadOnlyList<VulnerableSoftwareDto> _CsvSoftware = [];

    private IReadOnlyList<VulnerableGuestDto> _CsvVms = [];

    private string BuildCsv() => _ByVm
        ? CsvExport.Build(_CsvVms,
        [
            new CsvColumn<VulnerableGuestDto>(T("VM"), g => g.Guest.Name),
            new CsvColumn<VulnerableGuestDto>(T("Datacenter"), g => g.Guest.DatacenterName),
            new CsvColumn<VulnerableGuestDto>(T("Système"), g => g.Guest.Os),
            new CsvColumn<VulnerableGuestDto>(T("Fin de support"), g => g.Guest.OsSupport is { State: OsSupportState.Ended or OsSupportState.EndingSoon, Date: { } end } ? end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : ""),
            new CsvColumn<VulnerableGuestDto>(T("Pire gravité"), g => VulnerabilityDisplay.Label(g.Risk)),
            new CsvColumn<VulnerableGuestDto>(T("Logiciels"), g => ObjectList.Values(g.Software))
        ])
        : CsvExport.Build(_CsvSoftware,
        [
            new CsvColumn<VulnerableSoftwareDto>(T("Logiciel"), r => r.Name),
            new CsvColumn<VulnerableSoftwareDto>(T("Version"), r => r.Version),
            new CsvColumn<VulnerableSoftwareDto>(T("Pire faille"), r => r.Worst?.Id),
            new CsvColumn<VulnerableSoftwareDto>(T("Support"), r => r.Support.State == SupportState.EndOfLife
                ? T("Fin de support") + (r.Support.Date is { } end ? " " + end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "")
                : ""),
            new CsvColumn<VulnerableSoftwareDto>(T("VM"), r => ObjectList.Values(r.Guests.Select(g => g.Name)))
        ]);
}
