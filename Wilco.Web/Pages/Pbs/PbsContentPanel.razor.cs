using Wilco.Services;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using static Entities.Localization.Text;

namespace Wilco.Pages.Pbs;

public sealed partial class PbsContentPanel
{
    // Filters: each one is counted on the groups kept by the others (Apply).
    private const string TypeKey = "type";
    private const string NamespaceKey = "namespace";
    private const string StateKey = "state";
    private const string OwnerKey = "owner";
    private const string MatchKey = "match";

    private static IReadOnlyList<SelectOption<string>> _TypeChoices =>
    [
        new("vm", "VM") { Icon = "bi-pc-display" }, new("ct", "CT") { Icon = "bi-box" }, new("host", T("Hôtes")) { Icon = "bi-hdd-network" }
    ];

    private static IReadOnlyList<SelectOption<PbsMatchKind>> _MatchChoices =>
    [
        .. new[] { PbsMatchKind.Matched, PbsMatchKind.Probable, PbsMatchKind.Ambiguous, PbsMatchKind.Orphan, PbsMatchKind.Unread, PbsMatchKind.Host }
            .Select(k => new SelectOption<PbsMatchKind>(k, PbsContentRules.MatchLabel(k)))
    ];

    private PbsDatastoreContentDto? _Content;
    private ErrorDetail? _Error;
    private bool _Loading;
    /// <summary>Server and datastore shown: the same datastore name on another server is read again.</summary>
    private string? _LoadedKey;

    private string Key => $"{ServerId}|{Store}";

    private string _Search = "";
    private IReadOnlySet<string> _Types = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _Namespaces = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _States = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _Owners = new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<PbsMatchKind> _Matches = new HashSet<PbsMatchKind>();
    private PbsGroupSort _Sort = PbsGroupSort.Last;
    private bool _Descending;

    // Values from the settings catalog, replaced by the configured ones (public settings) on opening.
    private int _PageSize = (int)Default(PbsSettings.GroupsPerPage);
    private int _Visible = (int)Default(PbsSettings.GroupsPerPage);
    private long _WarningHours = Default(PbsSettings.AgeWarningHours);
    private long _AlertHours = Default(PbsSettings.AgeAlertHours);
    private int _SizeDropPercent = (int)Default(PbsSettings.SizeDropPercent);

    private string? _Open;
    private IReadOnlyList<PbsSnapshotDto>? _Snapshots;
    private ErrorDetail? _SnapshotsError;

    private PbsGroupsDialog? _GroupsDialog;
    private PbsSnapshotDialog? _SnapshotDialog;

    /// <summary>Checked groups ("namespace|vm/101" key), kept when a filter hides them.</summary>
    private readonly HashSet<string> _Selected = new(StringComparer.Ordinal);

    /// <summary>Row whose "…" menu is open (group, or "snapshot|time" in the detail).</summary>
    private string? _Menu;

    /// <summary>Placed "…" menu (fixed position, above the page): never cut off by the bottom of the table.</summary>
    private string? _PlacedMenu;

    private ElementReference _Root;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_Menu == _PlacedMenu)
            return;
        _PlacedMenu = _Menu;
        if (_Menu is not null)
            await _Js.TryVoidAsync("placeOpenMenu", _Root);
    }

    /// <summary>Operate on groups and backups: "Operate PBS" function, outside "View as".</summary>
    private bool CanOperate => _Access.Has(Capabilities.PbsOperate) && !_Access.IsViewingAs;

    private int Columns => PbsContentPanelRules.Columns(CanOperate);

    private PbsRestoreDialog? _RestoreDialog;
    private PbsRestoreTestDialog? _TestDialog;
    private IReadOnlyList<PbsRestoreTestDto>? _Tests;

    /// <summary>Datacenter that tests the restore of the group: the first one that writes to this datastore and this namespace.</summary>
    private PbsWriterDto? TestWriter(PbsGroupDto group) =>
        PbsRestoreRules.Writers(_Content?.Writers ?? [], Store, group.Namespace, null) is { Count: > 0 } writers ? writers[0] : null;

    /// <summary>"Test the restore": VM creation on the datacenter that tests (as the API checks it), at least one backup, outside "View as".</summary>
    private bool CanTest(PbsGroupDto group) =>
        group.Count > 0 && CanRestore(group) && TestWriter(group) is { } writer && _Access.CanOnDatacenter(Capabilities.VmCreate, writer.DatacenterId);

    private async Task OpenTestAsync(PbsGroupDto group)
    {
        if (_TestDialog is not null && TestWriter(group) is { } writer)
            await _TestDialog.ShowAsync(group, writer);
    }

    /// <summary>Latest tests of the open group (newest first); none if the reading fails.</summary>
    private async Task LoadTestsAsync(PbsGroupDto group)
    {
        _Tests = null;
        if (TestWriter(group) is not { } writer || !CanRestore(group))
            return;
        var response = await _Api.GetPbsRestoreTestsAsync(writer.DatacenterId, ServerId, Store, group.Namespace, group.BackupType, group.BackupId);
        if (_Open == group.Key)
            // A test made on the backup of a previous VM with the same number is not that of this VM.
            _Tests = response.Success ? (response.Data ?? []).Where(t => group.OwnSince is not { } since || t.BackupTime >= since).ToList() : [];
    }

    private async Task ReloadTestsAsync()
    {
        if ((_Content?.Groups ?? []).FirstOrDefault(g => g.Key == _Open) is { } group)
            await LoadTestsAsync(group);
    }

    /// <summary>
    ///     Restore a backup of the group: VM or container, a datacenter that writes to this datastore and this namespace, the
    ///     "VM creation" (new VM) or "VM backups" (in its place) function, outside "View as".
    /// </summary>
    private bool CanRestore(PbsGroupDto group) =>
        !_Access.IsViewingAs && (_Access.Has(Capabilities.VmCreate) || _Access.Has(Capabilities.VmBackups))
                             && PbsRestoreRules.GuestTypeOf(group.BackupType) is not null
                             && PbsRestoreRules.Writers(_Content?.Writers ?? [], Store, group.Namespace, null).Count > 0;

    /// <summary>"Recover the VM": orphan group of a deleted VM (VMID not reused), same rights as "Restore".</summary>
    private bool CanRecover(PbsGroupDto group) =>
        group.Match is { Kind: PbsMatchKind.Orphan, VmIdReused: false } && group.Count > 0 && CanRestore(group);

    /// <summary>Opens the restore on the latest backup of the group; the window takes the place of the deleted VM by default.</summary>
    private async Task RecoverAsync(PbsGroupDto group)
    {
        var response = await _Api.GetPbsGroupSnapshotsAsync(ServerId, Store, group.Namespace, group.BackupType, group.BackupId);
        if (!response.Success)
        {
            _Error = response.Error;
            return;
        }

        if (response.Data?.MaxBy(s => s.Time) is { } latest)
            await OpenRestoreAsync(latest, group);
    }

    private async Task OpenRestoreAsync(PbsSnapshotDto snapshot, PbsGroupDto group)
    {
        if (_RestoreDialog is not null)
            await _RestoreDialog.ShowAsync(snapshot, group, _Content?.Writers ?? []);
    }

    private List<PbsGroupDto> SelectedGroups => [.. (_Content?.Groups ?? []).Where(g => _Selected.Contains(g.Key))];

    private void Toggle(PbsGroupDto group)
    {
        if (!_Selected.Remove(group.Key))
            _Selected.Add(group.Key);
    }

    /// <summary>Check everything (the displayed groups), or uncheck everything if they already were.</summary>
    private void ToggleAll(List<PbsGroupDto> rows)
    {
        if (PbsContentPanelRules.AllSelected(rows, _Selected))
            _Selected.ExceptWith(rows.Select(g => g.Key));
        else
            _Selected.UnionWith(rows.Select(g => g.Key));
    }

    private async Task OpenAsync(PbsGroupAction action, IReadOnlyList<PbsGroupDto> groups)
    {
        _Menu = null;
        if (_GroupsDialog is not null && groups.Count > 0)
            await _GroupsDialog.ShowAsync(action, groups);
    }

    /// <summary>Job started: selection forgotten; deleted groups leave the list right away, the rest is read again when the job ends.</summary>
    private void OnLaunched((PbsGroupAction Action, IReadOnlyList<PbsGroupDto> Groups) launched)
    {
        _Selected.Clear();
        if (launched.Action == PbsGroupAction.Delete && _Content is { } content)
        {
            _Content = content with { Groups = PbsContentPanelRules.WithoutGroups(content.Groups, launched.Groups) };
        }
    }

    /// <summary>Job of this datastore finished (operation on groups): the content is read again.</summary>
    private void OnJobUpdated(JobDto job)
    {
        // A restore test displayed as "in progress" is read again when its job finishes.
        if (job is { Tool: ToolIds.PbsRestoreTest, IsFinished: true } && _Tests is [{ Status: PbsRestoreTestStatus.Running }, ..])
        {
            _ = InvokeAsync(async () =>
            {
                await ReloadTestsAsync();
                StateHasChanged();
            });
            return;
        }

        if (job is not { Tool: ToolIds.PbsGroups, IsFinished: true } || job.Origin != PbsContentPanelRules.JobOrigin(ServerId, Store))
            return;
        _ = InvokeAsync(async () =>
        {
            await LoadAsync(true);
            StateHasChanged();
        });
    }

    private async Task OpenSnapshotAsync(PbsSnapshotAction action, PbsSnapshotDto snapshot)
    {
        _Menu = null;
        if (_SnapshotDialog is not null)
            await _SnapshotDialog.ShowAsync(action, snapshot);
    }

    /// <summary>Backup changed: the detail of the open group and the content are read again.</summary>
    private async Task ReloadSnapshotsAsync()
    {
        if (_Content?.Groups.FirstOrDefault(g => g.Key == _Open) is { } group)
        {
            _Open = null;
            await ToggleAsync(group);
        }

        await LoadAsync(true);
    }

    public void Dispose() => _Hub.JobUpdated -= OnJobUpdated;

    [Parameter, EditorRequired]
    public string ServerId { get; set; } = "";

    [Parameter, EditorRequired]
    public DatacenterDto Server { get; set; } = null!;

    [Parameter, EditorRequired]
    public string Store { get; set; } = "";

    /// <summary>PBS jobs (null: unreadable): "Prune" leaves out the groups that no active prune job covers.</summary>
    [Parameter]
    public IReadOnlyList<PbsJobDto>? Jobs { get; set; }

    /// <summary>Initial filter: "owner" = groups with an inconsistent owner (link from the Health page).</summary>
    [Parameter]
    public string? InitialFilter { get; set; }

    /// <summary>Datastore actions (Verify, Prune, Clean up), at the top right of the content.</summary>
    [Parameter]
    public RenderFragment? Actions { get; set; }

    /// <summary>Initial search ("vm/101", link from the Ctrl+K palette).</summary>
    [Parameter]
    public string? InitialSearch { get; set; }

    private string? _AppliedSearch;

    /// <summary>Group action chosen before arriving here ("verify", "prune", "protect"…; server actions menu).</summary>
    [Parameter]
    public string? InitialAction { get; set; }

    private string? InitialActionLabel => InitialAction switch
    {
        "verify" => T("Vérifier"),
        "prune" => T("Purger"),
        "changeowner" => T("Propriétaire"),
        "protect" => T("Protéger"),
        "unprotect" => T("Déprotéger"),
        "delete" => T("Supprimer"),
        _ => null
    };

    [Parameter]
    public EventCallback OnClose { get; set; }

    protected override async Task OnInitializedAsync()
    {
        _Hub.JobUpdated += OnJobUpdated;
        if ((await _PublicSettings.GetValuesAsync()) is { } values)
        {
            _WarningHours = Read(values, PbsSettings.AgeWarningHours);
            _AlertHours = Read(values, PbsSettings.AgeAlertHours);
            _SizeDropPercent = (int)Read(values, PbsSettings.SizeDropPercent);
            _PageSize = _Visible = (int)Read(values, PbsSettings.GroupsPerPage);
        }

        static long Read(IReadOnlyDictionary<string, string> values, SettingDefinition setting) =>
            SettingRules.IntegerOf(setting, values);
    }

    private static long Default(SettingDefinition setting) => SettingRules.DefaultInteger(setting);

    protected override async Task OnParametersSetAsync()
    {
        if (InitialSearch != _AppliedSearch)
        {
            _AppliedSearch = InitialSearch;
            _Search = InitialSearch ?? "";
            ResetPage();
        }

        if (_LoadedKey == Key)
            return;
        _LoadedKey = Key;
        _Content = null;
        _Open = null;
        _Selected.Clear();
        _Owners = InitialFilter == "owner" ? OwnerMismatchOnly() : new HashSet<string>(StringComparer.Ordinal);
        await LoadAsync(false);
    }

    private async Task LoadAsync(bool refresh)
    {
        _Loading = true;
        _Error = null;
        StateHasChanged();
        var key = Key;
        var response = await _Api.GetPbsContentAsync(ServerId, Store, refresh);
        // Another datastore chosen during the reading: its own reading is authoritative, this one is thrown away.
        if (key != Key)
            return;
        _Loading = false;
        (_Content, _Error) = response.Success ? (response.Data, null) : (_Content, response.Error);
        _Visible = Math.Max(_Visible, _PageSize);
    }

    private bool OnlyOwnerMismatch => PbsContentPanelRules.OnlyOwnerMismatch(_Owners);

    private static HashSet<string> OwnerMismatchOnly() => new(StringComparer.Ordinal) { PbsContentPanelRules.OwnerMismatch };

    /// <summary>
    ///     Groups kept by the search and the filters, except <paramref name="except" />: the values of a filter are counted without it
    ///     filtering itself.
    /// </summary>
    private IEnumerable<PbsGroupDto> Apply(string? except)
    {
        var now = DateTimeOffset.UtcNow;
        var search = _Search.Trim();
        return (_Content?.Groups ?? [])
            .Where(g => except == TypeKey || SelectionRules.Matches(_Types, g.BackupType))
            .Where(g => except == NamespaceKey || SelectionRules.Matches(_Namespaces, g.Namespace))
            .Where(g => except == OwnerKey || SelectionRules.MatchesAny(_Owners, PbsContentPanelRules.OwnerValues(g)))
            .Where(g => except == MatchKey || SelectionRules.Matches(_Matches, g.Match.Kind))
            .Where(g => except == StateKey || _States.Count == 0
                        || SelectionRules.MatchesAny(_States, PbsContentRules.GroupStates(g, now, _WarningHours, _AlertHours, _SizeDropPercent)))
            .Where(g => PbsContentPanelRules.MatchesSearch(g, search));
    }

    private IReadOnlyList<SelectOption<string>> TypeOptions => SelectionRules.WithCounts(_TypeChoices, Apply(TypeKey), g => [g.BackupType]);

    // Namespaces of the datastore, in PBS order.
    private IReadOnlyList<SelectOption<string>> NamespaceOptions => SelectionRules.WithCounts(
        [.. (_Content?.Namespaces ?? []).Distinct().Select(ns => new SelectOption<string>(ns, PbsContentRules.NamespaceLabel(ns)))],
        Apply(NamespaceKey), g => [g.Namespace]);

    // Age thresholds configured in Settings; a group carries an age level and, if needed, other states.
    private IReadOnlyList<SelectOption<string>> StateOptions
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return SelectionRules.WithCounts(
            [
                new SelectOption<string>("ok", T("Récente (moins de {0} h)", _WarningHours)),
                new SelectOption<string>("warning", T("Ancienne (plus de {0} h)", _WarningHours)),
                new SelectOption<string>("danger", T("Très ancienne (plus de {0} h)", _AlertHours)),
                new SelectOption<string>(PbsContentRules.StateFailed, T("Vérification en échec")),
                new SelectOption<string>(PbsContentRules.StateUnverified, T("Jamais vérifiée")),
                new SelectOption<string>(PbsContentRules.StateError, T("Échec vzdump récent")),
                new SelectOption<string>(PbsContentRules.StateSmaller, T("Taille anormale"))
            ], Apply(StateKey), g => PbsContentRules.GroupStates(g, now, _WarningHours, _AlertHours, _SizeDropPercent));
        }
    }

    // "Inconsistent owner" first, then the owners of the groups.
    private IReadOnlyList<SelectOption<string>> OwnerOptions => SelectionRules.WithCounts(
    [
        new SelectOption<string>(PbsContentPanelRules.OwnerMismatch, T("Propriétaire incohérent")) { Icon = "bi-person-x" },
        .. SelectionRules.FromValues((_Content?.Groups ?? []).Select(g => g.Owner).OfType<string>())
    ], Apply(OwnerKey), PbsContentPanelRules.OwnerValues);

    private IReadOnlyList<SelectOption<PbsMatchKind>> MatchOptions => SelectionRules.WithCounts(_MatchChoices, Apply(MatchKey), g => [g.Match.Kind]);

    private List<PbsGroupDto> Filtered => PbsContentPanelRules.Sorted(Apply(null), _Sort, _Descending);

    private void SortBy(PbsGroupSort key)
    {
        _Descending = _Sort == key ? !_Descending : PbsContentPanelRules.DescendingFirst(key);
        _Sort = key;
        ResetPage();
    }

    private void SetFilter(Action apply)
    {
        apply();
        ResetPage();
    }

    private void ResetPage() => _Visible = _PageSize;

    private string AgeLevel(PbsGroupDto group) => PbsContentRules.AgeLevel(group.LastBackup, DateTimeOffset.UtcNow, _WarningHours, _AlertHours);

    private static string Age(DateTimeOffset last) => PbsContentPanelRules.Age(DateTimeOffset.UtcNow - last);

    private async Task ToggleAsync(PbsGroupDto group)
    {
        if (_Open == group.Key)
        {
            _Open = null;
            return;
        }

        _Open = group.Key;
        _Snapshots = null;
        _SnapshotsError = null;
        var response = await _Api.GetPbsGroupSnapshotsAsync(ServerId, Store, group.Namespace, group.BackupType, group.BackupId);
        if (_Open != group.Key)
            return;
        _Snapshots = response.Success ? response.Data ?? [] : null;
        _SnapshotsError = response.Success ? null : response.Error;
        await LoadTestsAsync(group);
    }

    private string Export() => CsvExport.Build(Filtered,
    [
        new CsvColumn<PbsGroupDto>(T("Namespace"), g => PbsContentRules.NamespaceLabel(g.Namespace)), new(T("Type"), g => g.BackupType), new("ID", g => g.BackupId),
        new("VM", g => g.Match.Name), new(T("Datacenter"), g => g.Match.DatacenterName), new(T("Correspondance"), g => PbsContentRules.MatchLabel(g.Match.Kind)),
        new(T("Dernière sauvegarde"), g => g.LastBackup), new(T("Snapshots"), g => g.Count), new(T("Dernière taille"), g => g.LastSize is { } s ? DisplayFormat.Bytes(s) : ""),
        new(T("Vérification"), g => g.LastVerification ?? ""), new(T("Propriétaire"), g => g.Owner),
        new(T("Propriétaire attendu"), g => g.OwnerAlert?.ExpectedOwner ?? ""), new(T("Commentaire"), g => g.Comment)
    ]);

    private string ExportSnapshots() => CsvExport.Build(_Snapshots ?? [],
    [
        new CsvColumn<PbsSnapshotDto>(T("Date"), s => s.Time), new(T("Taille"), s => DisplayFormat.Bytes(s.Size)), new(T("Vérification"), s => s.Verification ?? T("non vérifiée")),
        new(T("Protégée"), s => s.Protected), new(T("Notes"), s => s.Comment)
    ]);
}
