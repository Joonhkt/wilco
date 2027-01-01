using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;

namespace Wilco.Pages.Vms;

/// <summary>New VM, LXC or Docker stack: window state, loading and creation (the markup stays in NewVmDialog.razor).</summary>
public sealed partial class NewVmDialog
{
    /// <summary>Typing pause before checking the last number of the IP with the API.</summary>
    private static readonly TimeSpan _CheckPause = TimeSpan.FromMilliseconds(300);
    private OperationTargetCard? _TargetCard;
    private bool _Ready;

    /// <summary>What the window creates: a VM, an LXC or a Docker stack.</summary>
    private enum CreateKind
    {
        Vm,
        Lxc,
        Stack
    }

    /// <summary>Choices as pills, each with the icon of its type in the inventory.</summary>
    private static (CreateKind Kind, string Label, string Icon)[] _Kinds =>
        [(CreateKind.Vm, "VM", "bi-display"), (CreateKind.Lxc, "LXC", "bi-box"), (CreateKind.Stack, T("Pile Docker"), "bi-boxes")];
    private CreateKind _Kind = CreateKind.Vm;
    private NewStackForm? _StackForm;

    // LXC: template (present on the node, or from the repository to download), RAM in MB (by 512), root access.
    private IReadOnlyList<SelectOption<string>> _LxcTemplateOptions = [];
    private string? _LxcTemplate;
    private int _LxcMemoryMb = 2048;
    private string _LxcPassword = "";
    // The reason for root access is only said after the first click on "Create" (or on leaving the field), never on opening.
    private bool _AccessAsked;
    private readonly Dictionary<int, string> _MountPaths = [];

    // Helper-Scripts script: catalog kept (read once per opening, never read again at the source), chosen script, search.
    private const int ScriptsShown = 9;
    private bool _FromScript;
    private HelperScriptCatalogDto? _Catalog;
    private HelperScriptDto? _Script;
    private string _ScriptQuery = "";

    /// <summary>Name proposed from the script, replaced on script change as long as it has not been edited by hand.</summary>
    private string _ScriptName = "";

    /// <summary>Scripts shown: the first ones found, the chosen script always visible.</summary>
    private IReadOnlyList<HelperScriptDto> ShownScripts(IReadOnlyList<HelperScriptDto> found) => NewVmSourceRules.ShownScripts(found, _Script, ScriptsShown);

    /// <summary>Template or script: the kept catalog is read on the first switch to "Helper-Scripts script"; an LXC by script has only one disk.</summary>
    private async Task SelectSourceAsync(bool fromScript)
    {
        _FromScript = fromScript;
        _ExtraDisks = [];
        _ActiveDisk = 0;
        ResetDiskOptions();
        _MountPaths.Clear();
        if (fromScript && _Catalog is null)
        {
            var response = await _Api.GetHelperScriptsAsync(Datacenter.Id);
            _Catalog = response.Data ?? new HelperScriptCatalogDto();
            _Error = response.Success ? null : response.Error;
        }
    }

    /// <summary>Chosen script: its proposed values (editable), and its name if the displayed one was not typed by hand.</summary>
    private void SelectScript(HelperScriptDto script)
    {
        _Script = script;
        (_Cores, _LxcMemoryMb, _DiskGb) = HelperScriptRules.Defaults(script);
        if (string.IsNullOrWhiteSpace(_Name) || _Name == _ScriptName)
            _Name = _ScriptName = HelperScriptRules.Hostname(script);
        OnDiskChanged();
    }

    /// <summary>Target recalled at the bottom: the datacenter, and what will be created.</summary>
    private OperationTarget Target => new(Datacenter, _Kind == CreateKind.Stack ? _StackForm?.Summary ?? T("Nouvelle pile Docker")
        : Series ? SeriesScope
        : NewVmFormRules.Scope(_Name, CheckedVmId, NodeShown, GuestKindLabel.Of(_Kind == CreateKind.Lxc)),
        // No target: the guest does not exist yet, and the question of the core names none.
        Passkey: PasskeyPlan.ForTool(_Kind switch
        {
            CreateKind.Stack => ToolIds.NewStack,
            CreateKind.Lxc => _FromScript ? ToolIds.HelperScript : ToolIds.NewLxc,
            _ => ToolIds.NewVm
        }));

    // VMs in series: "Count" (1 by default), one line per VM (name, last number of the IP), each IP checked
    // by the API (results kept for the current VNet and node), the first line bound to the name and IP at the top.
    private int? _Count = 1;
    private List<NewVmSeriesItem> _Series = [];
    private readonly Dictionary<int, NewVmCheckDto> _RowChecks = [];

    /// <summary>Numbers whose check failed without an answer (timeout, server error): an answer is not kept, they are checked again.</summary>
    private readonly HashSet<int> _RowCheckFailed = [];
    private readonly CtsSlot _RowCheckPending = new();

    /// <summary>More than one VM requested (VM only, neither LXC nor stack).</summary>
    private bool Series => _Kind == CreateKind.Vm && _Series.Count > 1;

    private IReadOnlyList<string> UsedNames => _Options?.UsedNames ?? [];

    /// <summary>What the list would be without edits: "changed" is compared with it, "Restore the sequence" puts it back.</summary>
    private IReadOnlyList<NewVmSeriesItem> SeriesProposal =>
        _Series.Count == 0 ? [] : NewVmSeriesRules.Propose(_Series[0].Name, _Series[0].Octet > 0 ? _Series[0].Octet : null, _Series.Count, UsedNames);

    /// <summary>"web-01 to web-03 (120041 to 120043) on pve-node-03"; the no. once all the IPs are checked.</summary>
    private string SeriesScope =>
        _Series.Select((_, i) => RowCheck(i)?.VmId).ToList() is var ids && ids.All(id => id is not null)
            ? T("{0} à {1} ({2} à {3}) sur {4}", _Series[0].Name.Trim(), _Series[^1].Name.Trim(), ids[0], ids[^1], NodeShown ?? "?")
            : T("{0} à {1} sur {2}@@nœud", _Series[0].Name.Trim(), _Series[^1].Name.Trim(), NodeShown ?? "?");

    /// <summary>Check of the line's IP for the current VNet, null as long as it has not come back.</summary>
    private NewVmCheckDto? RowCheck(int index) =>
        _Vnet is { } vnet && _Series[index].Octet > 0 && _RowChecks.TryGetValue(_Series[index].Octet, out var check) && check.Vnet == vnet.Name ? check : null;

    private string? RowNameRefusal(int index) => NewVmSeriesRules.NameRefusal(_Series, index, UsedNames);

    /// <summary>Line's IP: to be entered, out of range, repeated, or refused by the API (who holds it); null if free, not checked yet, or on a bridge.</summary>
    private string? RowIpRefusal(int index) =>
        _Bridge is not null ? null
        : _Series[index].Octet <= 0 ? Messages.Clone_Ip_Missing
        : IpRange.Refusal(_Series[index].Octet) ?? NewVmSeriesRules.OctetRepeated(_Series, index) ?? RowCheck(index)?.Refusal;

    /// <summary>Last numbers refused by the API: never offered in one click.</summary>
    private IReadOnlyList<int> RefusedOctets => [.. _RowChecks.Values.Where(c => c.Refusal is not null && c.Vnet == _Vnet?.Name).Select(c => c.Octet)];

    /// <summary>"2 VMs to fix: IP of web-02, name of VM 3", or waiting for the checks; null if all is well.</summary>
    private string? SeriesBlocker
    {
        get
        {
            if (!Series)
                return null;
            var problems = _Series.Select((item, i) => new NewVmSeriesProblem(i, item.Name.Trim(), RowNameRefusal(i) is not null, RowIpRefusal(i) is not null))
                .Where(p => p.NameBad || p.IpBad).ToList();
            return NewVmSeriesRules.Blocker(problems)
                   ?? (_Bridge is null && _Series.Select((_, i) => i).Any(i => RowCheck(i) is null) ? Messages.NewVm_Block_IpPending : null);
        }
    }

    /// <summary>Number of VMs outside 1 to N: said under the field, nothing is corrected in the person's place.</summary>
    private string? CountRefusal =>
        _Kind == CreateKind.Vm && _Options is { Defaults: var d } && NewVmFormRules.CountRefusal(_Count, d.SeriesMax) is { } refusal ? refusal : null;

    private async Task OnCountChangedAsync()
    {
        if (CountRefusal is not null)
            return;
        var count = Math.Clamp(_Count ?? 1, 1, Math.Max(1, _Options?.Defaults.SeriesMax ?? 1));
        _Count = count;
        if (count <= 1)
        {
            // Back to a single VM: the first line remains the one at the top.
            if (_Series.Count > 0 && _Series[0].Octet > 0 && _Series[0].Octet != _Octet)
            {
                _Octet = _Series[0].Octet;
                await OnOctetChangedAsync();
            }

            _Series = [];
            return;
        }

        _Series = _Series.Count > 1 ? [.. NewVmSeriesRules.Resize(_Series, count, UsedNames)] : [.. NewVmSeriesRules.Propose(_Name, _Octet, count, UsedNames)];
        // The first line carries its number ("web" → "web-01"): the name at the top follows it.
        _Name = _Series[0].Name;
        await CheckRowsAsync();
    }

    /// <summary>Name at the top changed: the first line follows, and the next ones with it unless typed by hand.</summary>
    private void SyncFirstRow() => _Series = [.. NewVmSeriesRules.Rename(_Series, _Name, UsedNames)];

    private void SetRowName(int index, object? value)
    {
        if (index >= _Series.Count)
            return;
        var name = value?.ToString() ?? "";
        if (index > 0)
        {
            _Series[index] = _Series[index] with { Name = name };
            return;
        }

        _Name = name;
        SyncFirstRow();
    }

    private async Task SetRowOctetAsync(int index, object? value)
    {
        if (index >= _Series.Count)
            return;
        var octet = int.TryParse(value?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        _Series[index] = _Series[index] with { Octet = octet };
        if (index == 0)
            _Octet = octet > 0 ? octet : null;
        await CheckRowsAsync();
    }

    /// <summary>"Restore the sequence": the names and IPs proposed from the first line.</summary>
    private async Task ResumeSeriesAsync()
    {
        _Series = [.. SeriesProposal];
        await CheckRowsAsync();
    }

    /// <summary>Checks, after a typing pause, each IP of the list not checked yet on this VNet from this node.</summary>
    private async Task CheckRowsAsync()
    {
        _RowCheckPending.Cancel();
        _VnetOrigin = null;
        var token = _RowCheckPending.Renew();
        if (_Vnet is not { } vnet || !Series)
            return;
        try
        {
            await Task.Delay(_CheckPause, token);
            var node = AutoNode ? null : _Node;
            foreach (var octet in _Series.Select(s => s.Octet).Where(o => IpRange.Refusal(o) is null).Distinct().ToList())
            {
                if (_RowChecks.TryGetValue(octet, out var known) && known.Vnet == vnet.Name && !_RowCheckFailed.Contains(octet))
                    continue;
                var response = await _Api.CheckNewVmIpAsync(Datacenter.Id, vnet.Name, octet, node, token);
                if (token.IsCancellationRequested)
                    return;
                var answered = response.Success && response.Data is not null;
                _RowChecks[octet] = answered ? response.Data! : new NewVmCheckDto(vnet.Name, octet, null, response.Error?.Message ?? "");
                _ = answered ? _RowCheckFailed.Remove(octet) : _RowCheckFailed.Add(octet);
                StateHasChanged();
            }
        }
        catch (OperationCanceledException)
        {
            // Next keystroke: these checks are replaced.
        }
    }

    /// <summary>VNet or node changed: the checks of the list are to be done again.</summary>
    private void RecheckRows()
    {
        _RowChecks.Clear();
        _RowCheckFailed.Clear();
        if (Series)
            _ = InvokeAsync(CheckRowsAsync);
    }

    private string KindTitle => _Kind switch { CreateKind.Lxc => T("Nouveau LXC"), CreateKind.Stack => T("Nouvelle pile Docker"), _ => T("Nouvelle VM") };

    /// <summary>Helper-Scripts script: the window widens, catalog on the left and values on the right.</summary>
    private bool ScriptMode => _Kind == CreateKind.Lxc && _FromScript;

    /// <summary>A script runs as root on the host: node maintenance on this whole datacenter, as the API checks it.</summary>
    /// <summary>Docker stack: root in the guest, "VM command" function.</summary>
    private bool CanCreateStacks => _Access.Has(Capabilities.VmCommand);

    private bool CanRunScripts => _Access.CanOnDatacenter(Capabilities.NodesMaintenance, Datacenter.Id);

    /// <summary>RAM added to the chosen node by the machine created (node rings).</summary>
    private long AddedMemoryBytes => NewVmSizeRules.AddedMemoryBytes(_Kind == CreateKind.Lxc, _LxcMemoryMb, _MemoryGb);

    /// <summary>Template to download (from the repository, absent from the node) and the storage that will receive it; null: present.</summary>
    private (string File, string Storage)? LxcDownload =>
        _Kind == CreateKind.Lxc && _Options is { } o && NewLxcRules.ApplianceFile(_LxcTemplate) is { } file
        && o.TemplateStorages.FirstOrDefault(s => s.Node == _Node) is { } storage
            ? (file, storage.Storage)
            : null;

    private string? LxcAccessRefusal => NewLxcRules.AccessRefusal(string.IsNullOrEmpty(_LxcPassword) ? null : _LxcPassword, _CiKeys);

    private string MountPath(int row) => _MountPaths.GetValueOrDefault(row) ?? "";

    private void SetMountPath(int row, string? path) => _MountPaths[row] = path ?? "";

    private IReadOnlyList<NewLxcMountRequest> Mounts => [.. _ExtraDisks.Select((d, i) => new NewLxcMountRequest(d.Storage, d.SizeGb, MountPath(i)))];

    /// <summary>Type chosen: storages and templates of the node read again, root access proposed (team keys ticked by default).</summary>
    private async Task SelectKind(CreateKind kind)
    {
        _Kind = kind;
        _AccessAsked = false;
        _ExtraDisks = [];
        _ActiveDisk = 0;
        ResetDiskOptions();
        _MountPaths.Clear();
        // Once per opening: read again, the keys unticked by the person would be ticked again.
        if (kind == CreateKind.Lxc && !_KeysRead)
        {
            await LoadKeysAsync();
        }

        SelectNode(_Node);
    }

    private DetailDialog? _Dialog;
    private ElementReference _NameInput;
    private NewVmOptionsDto? _Options;
    private ErrorDetail? _Error;

    /// <summary>API refusal for the creation: shown in the window, not as a toast under it.</summary>
    private ErrorDetail? _ActionError;
    private IReadOnlyList<SelectOption<string>> _VnetOptions = [];
    private NewVmVnetDto? _Vnet;
    private NewVmCheckDto? _Check;
    private readonly CtsSlot _CheckPending = new();
    private int? _Octet;
    private string _Name = "";
    private string? _Node;
    private string? _Storage;
    private string? _Iso;

    /// <summary>Windows without VirtIO drivers on the node: have them downloaded by the creation job, the VM in SCSI and virtio.</summary>
    private bool _DownloadDrivers;
    private string? _WantedNode;
    private int? _DiskGb;

    /// <summary>Disk size typed in this window: it prevails over that of the chosen template.</summary>
    private bool _DiskTyped;

    /// <summary>Size proposed without a template (last choice or setting), taken again when going back to an ISO without having touched the disk.</summary>
    private int? _DiskBase;
    private int? _Cores;
    private int? _MemoryGb;
    private List<NewVmDiskRequest> _ExtraDisks = [];
    private bool _Start = true;
    private string _Pool = "";
    private IReadOnlyList<string> _Tags = [];
    private IReadOnlyList<SelectOption<string>> _PoolOptions = [];
    private bool _Busy;

    // CPU type ("Advanced" under the resources): null, the best common to the hosts.
    private string? _CpuType;
    private bool _CpuOpen;
    private NewVmSystem _System = NewVmSystem.Iso;

    // ISOs of the node sorted into Linux / Windows / Other.
    private IReadOnlyList<NewVmIsoGroup> _IsoGroups = [];

    // Ready image or home-made template ("From a template"): chosen template and first configuration, summed up as long as it is not opened.
    private IReadOnlyList<SelectOption<int>> _TemplateOptions = [];
    private bool _CiOpen;
    private int? _Template;
    private IReadOnlyList<CloudInitTeamKeyDto> _Team = [];
    private bool _KeysRead;
    private List<string> _CiKeys = [];
    private IReadOnlyList<LaboSshKeyDto> _Mine = [];
    private string _CiUser = "";

    // Proposed account: the template's one (CloudImages.TemplateUser), otherwise the one from Settings; replaced on template change as long
    // as it has not been edited by hand.
    private string _LinuxUser = "";
    private string _CiUserProposed = "";

    // "Ready for Docker": wilco's Docker key is added to the keys of the first configuration.
    private bool _DockerReady;
    private bool _WantDocker;
    private string? _DockerKey;
    private string? _DockerError;
    private string _CiDns = "";
    private string _CiDomain = "";
    private bool _CiUpgrade = true;
    private bool _Pasting;
    private string _Pasted = "";

    /// <summary>Clone of a ready image or of a home-made template (otherwise: empty VM installed from an ISO); never for an LXC.</summary>
    private bool Clone => _Kind == CreateKind.Vm && _System != NewVmSystem.Iso;

    /// <summary>Clone of a ready image (not of a home-made template): the texts say "the image".</summary>
    private bool FromImage => _System == NewVmSystem.Image;

    private CloudTemplateDto? SelectedTemplate => Clone ? _Options?.Templates.FirstOrDefault(t => t.VmId == _Template) : null;

    /// <summary>Hardware of a chosen Windows ISO (VirtIO drivers mounted by default if the node has some); null for another ISO.</summary>
    private NewVmHardware? WindowsHardware =>
        _System == NewVmSystem.Iso && _Iso is { } iso && _Options is { } options && EffectiveFamily == NewVmOsFamily.Windows
            ? NewVmRules.Hardware(NewVmRules.IsoName(iso), NewVmRules.DriversIso(options.Isos, _Node), NewVmOsFamily.Windows)
            : null;

    /// <summary>System family chosen by hand; null: the one the ISO name says.</summary>
    private NewVmOsFamily? _OsFamily;

    /// <summary>Family of the installed system: the choice, otherwise Windows or Linux according to the name of the chosen ISO.</summary>
    private NewVmOsFamily EffectiveFamily => _OsFamily ?? (_Iso is { } iso ? NewVmRules.FamilyOf(NewVmRules.IsoName(iso)) : NewVmOsFamily.Linux);

    private static string FamilyLabel(NewVmOsFamily family) => family switch
    {
        NewVmOsFamily.Windows => "Windows",
        NewVmOsFamily.Bsd => "BSD",
        NewVmOsFamily.Solaris => "Solaris",
        NewVmOsFamily.Other => T("Autre"),
        _ => "Linux"
    };

    /// <summary>Invalid first configuration (account, keys), like the Cloud-init window.</summary>
    /// <summary>Chosen template ready to use: wilco sets the IP, the system name, the account and the keys.</summary>
    private bool ReadyTemplate => SelectedTemplate is { } ready && TemplateReadinessRules.IsReady(ready);

    /// <summary>"Automatic IP (DHCP)" of a ready-to-use template; unticked: the fixed address of the network.</summary>
    private bool _Dhcp;

    private string? CloudInitError => SelectedTemplate is { } template && TemplateReadinessRules.IsReady(template)
        ? (template.Windows ? null : CloudInitRules.PastedRefusal(Pasted)) ?? ProxmoxValidator.CloudInit(new CloudInitUpdateRequest { User = _CiUser.Trim(), Keys = CiKeys, Dns = _CiDns, SearchDomain = _CiDomain }, template.Windows)
        : null;

    /// <summary>
    ///     Keys set: those chosen, the one still pasted in the area (without "Add"), plus the Docker key if the VM is "Ready for
    ///     Docker" (Linux).
    /// </summary>
    private IReadOnlyList<string> CiKeys
    {
        get
        {
            var keys = SelectedTemplate is { Windows: true } ? _CiKeys : CloudInitRules.WithPasted(_CiKeys, Pasted);
            return _DockerReady && _DockerKey is { } key && SelectedTemplate is not { Windows: true } && !keys.Contains(key) ? [.. keys, key] : keys;
        }
    }

    /// <summary>Text of the "Paste a key" area while it is open.</summary>
    private string? Pasted => _Pasting ? _Pasted : null;

    /// <summary>Is the proposed account the template's one (its ciuser, or that of its image) rather than the one from Settings?</summary>
    private bool TemplateUserKnown => SelectedTemplate is { } t && CloudImages.TemplateUser(t, "").Length > 0;

    /// <summary>Minimum disk size: that of the cloned template, otherwise the minimum from Settings.</summary>
    private int MinDiskGb => _Kind == CreateKind.Lxc ? NewLxcRules.MinRootGb
        : SelectedTemplate is { } t ? Math.Max(_Options!.Defaults.DiskGbMin, NewVmRules.TemplateDiskGb(t)) : _Options?.Defaults.DiskGbMin ?? 1;

    [Parameter, EditorRequired]
    public DatacenterRef Datacenter { get; set; } = null!;

    /// <summary>Possible datacenters when the window is opened from "All": the window's one as a pill, editable; null: no pill.</summary>
    [Parameter]
    public IReadOnlyList<CreateTarget>? Targets { get; set; }

    /// <summary>Another datacenter chosen in the pill: the page gives it in <see cref="Datacenter" />, the window reads its choices again for it.</summary>
    [Parameter]
    public EventCallback<string> DatacenterChanged { get; set; }

    /// <summary>Datacenter whose choices are displayed (window open); null: window closed.</summary>
    private string? _ShownFor;

    private bool _DcMenuOpen;

    protected override async Task OnParametersSetAsync()
    {
        if (_ShownFor is not null && _ShownFor != Datacenter.Id)
            await SwitchDatacenterAsync();
    }

    private async Task ChooseDatacenterAsync(string datacenterId)
    {
        _DcMenuOpen = false;
        if (datacenterId != Datacenter.Id)
            await DatacenterChanged.InvokeAsync(datacenterId);
    }

    // Closed: the root password and the key being pasted do not stay in the memory of the page.
    private void OnClosed() => (_ShownFor, _DcMenuOpen, _LxcPassword, _Pasted, _Pasting) = (null, false, "", "", false);

    /// <summary>
    ///     Datacenter changed, window open: what depends on it (node, storage, network, source, extra disks) is started over;
    ///     the type, the name and the resources stay (within the bounds of the new datacenter). The arming is read again (target changed).
    /// </summary>
    private async Task SwitchDatacenterAsync()
    {
        _ShownFor = Datacenter.Id;
        var (cores, memoryGb, diskGb) = (_Cores, _MemoryGb, _DiskGb);
        _CheckPending.Cancel();
        _RowCheckPending.Cancel();
        (_Options, _Error, _VnetOptions, _IsoGroups, _Vnet, _Check, _Octet) = (null, null, [], [], null, null, null);
        ResetBridge();
        (_Count, _Series) = (1, []);
        _RowChecks.Clear();
        _RowCheckFailed.Clear();
        _ExtraDisks = [];
        _ActiveDisk = 0;
        ResetDiskOptions();
        _MountPaths.Clear();
        // The pool and the CPU type belong to a datacenter: those of the previous one never go to the new one.
        (_Pool, _CpuType, _CpuOpen) = ("", null, false);
        _Node = _Storage = _Iso = _WantedNode = _LxcTemplate = null;
        _System = NewVmSystem.Iso;
        (_Template, _TemplateOptions, _CiOpen) = (null, [], false);
        _Catalog = null;
        StateHasChanged();
        await LoadAsync();
        if (_Options is { Defaults: var d })
        {
            _Cores = NewVmSizeRules.Within(cores, d.CoresMin, d.CoresMax) ?? _Cores;
            _MemoryGb = NewVmSizeRules.Within(memoryGb, d.MemoryGbMin, d.MemoryGbMax) ?? _MemoryGb;
            if (NewVmSizeRules.Within(diskGb, MinDiskGb, d.DiskGbMax) is { } disk)
            {
                _DiskGb = disk;
                OnDiskChanged();
            }
        }

        if (_FromScript)
            await SelectSourceAsync(true);
    }

    /// <summary>Storages of the chosen node: for VM disks, or for containers for an LXC.</summary>
    private IReadOnlyList<NewVmStorageDto> NodeStorages =>
        _Options is null ? [] : NewVmRules.NodeStorages(_Kind == CreateKind.Lxc ? _Options.ContainerStorages : _Options.Storages, _Node);

    private string? NameError => string.IsNullOrEmpty(_Name) ? null : ProxmoxValidator.GuestName(_Name);

    /// <summary>Does the check match the displayed VNet and number?</summary>
    private bool CheckIsCurrent => _Check is not null && _Vnet is not null && _Check.Vnet == _Vnet.Name && _Check.Octet == _Octet;

    private string? OctetRefusal => CheckIsCurrent ? _Check!.Refusal : null;

    private int? CheckedVmId => CheckIsCurrent && _Check!.Refusal is null ? _Check.VmId : null;

    /// <summary>Disk size refused, written under the field (template minimum included).</summary>
    private string? DiskRefusal => _Options is { } o
        ? NewVmFormRules.DiskRefusal(_DiskGb, MinDiskGb, o.Defaults.DiskGbMax, SelectedTemplate is { } t && NewVmRules.TemplateDiskGb(t) > o.Defaults.DiskGbMin ? t.Name : null)
        : null;

    private string? CoresRefusal => _Options is { Defaults: var d } ? NewVmFormRules.RangeRefusal(_Cores, d.CoresMin, d.CoresMax, Messages.NewVm_Refusal_Cores) : null;

    private string? MemoryRefusal =>
        _Options is { Defaults: var d } ? NewVmFormRules.RangeRefusal(_MemoryGb, d.MemoryGbMin, d.MemoryGbMax, Messages.NewVm_Refusal_Memory) : null;

    /// <summary>Creation limited to its object groups: the VM is born in one of its pools (the API checks again).</summary>
    private string? PoolBlocker => LimitedToGroups && _Pool.Length == 0 ? T("Choisissez un pool de vos groupes d'objets.") : null;

    /// <summary>What greys out "Create the VM", written next to the button (null: nothing blocks).</summary>
    private string? Blocker
    {
        get
        {
            if (_Options is not { } options)
                return null;
            if (_Kind == CreateKind.Lxc)
                return LxcBlocker(options);
            var node = options.Nodes.FirstOrDefault(n => n.Name == _Node);
            var storage = NodeStorages.FirstOrDefault(s => s.Storage == _Storage);
            return CountRefusal ?? PoolBlocker ?? NewVmFormRules.Blocker(new NewVmFormFacts
            {
                Name = _Name, NameRefusal = Series ? null : NameError,
                SourceRefusal = NewVmFormRules.SourceRefusal(_System, _IsoGroups.Any(g => g.Isos.Any(i => i.VolId == _Iso)), SelectedTemplate, _Node, CloudInitError),
                HasVnet = _Vnet is not null || _Bridge is not null, IpChecked = Series || _Bridge is not null || CheckedVmId is not null,
                IpRefusal = Series || _Bridge is not null ? null : _Octet is null ? Messages.Clone_Ip_Missing : IpRange.Refusal(_Octet) ?? OctetRefusal,
                HasNode = node is not null, NodeRefusal = node is null ? null : NewVmRules.NodeRefusal(node, _Kind == CreateKind.Lxc),
                DiskRefusal = DiskRefusal,
                // In series: the room for all the VMs.
                HasStorage = storage is not null,
                StorageRefusal = storage is not null && _DiskGb is { } disk
                    ? CloneStorageRefusal(storage) ?? NewVmRules.StorageRefusal(storage, disk * Copies)
                    : CloneNoSharedRefusal,
                CoresRefusal = CoresRefusal, MemoryRefusal = MemoryRefusal
            }) ?? ExtraDisksRefusal ?? NodeMemoryRefusal(node) ?? SeriesBlocker ?? BridgeRefusal;
        }
    }

    /// <summary>Node of the cloned template; null outside a template clone.</summary>
    private string? CloneSourceNode => Clone ? SelectedTemplate?.Node : null;

    /// <summary>Clone to a node other than the template's: local storage is refused (Proxmox cannot reach it), with the reason.</summary>
    private string? CloneStorageRefusal(NewVmStorageDto storage) => NewVmRules.CloneStorageRefusal(storage.Storage, storage.Shared, CloneSourceNode, _Node);

    /// <summary>No shared storage on the chosen node while the template is elsewhere: the reason, otherwise null.</summary>
    private string? CloneNoSharedRefusal => NewVmRules.CloneNoSharedStorageRefusal(NodeStorages.Select(s => s.Shared), CloneSourceNode, _Node);

    /// <summary>Clone to another node: the default storage of disk 1 is a shared storage (the local one is greyed out, with its reason).</summary>
    private void EnsureCloneStorage()
    {
        if (_Options is null || CloneSourceNode is null || _Storage is null || NodeStorages.FirstOrDefault(s => s.Storage == _Storage) is not { } current
            || CloneStorageRefusal(current) is null)
            return;
        var size = _DiskGb ?? _Options.Defaults.DiskGb;
        _Storage = NewVmRules.DefaultStorage(NodeStorages.Where(s => CloneStorageRefusal(s) is null), _Node, size);
    }

    /// <summary>Only root access is missing (container): "Create" stays clickable to say so, without turning the field red before the click.</summary>
    private bool AccessPending => _Kind == CreateKind.Lxc && !_FromScript && _Options is not null && !_AccessAsked && LxcAccessRefusal is not null && Blocker == LxcAccessRefusal;

    /// <summary>Root password: from the first keystroke the access is "requested", its reason is written live and "Create" is greyed out with it.</summary>
    private string LxcPassword
    {
        get => _LxcPassword;
        set
        {
            _LxcPassword = value;
            _AccessAsked = true;
        }
    }

    private bool AccessReasonShown => _AccessAsked && LxcAccessRefusal is not null;

    private bool CanCreate => !_Busy && !_Access.IsViewingAs && _Options is not null && Blocker is null;

    /// <summary>What greys out "Create the LXC": name, template, IP, node, disks, root access.</summary>
    private string? LxcBlocker(NewVmOptionsDto options)
    {
        var node = options.Nodes.FirstOrDefault(n => n.Name == _Node);
        if (_FromScript && !CanRunScripts)
            return T("Maintenance des nœuds exigée : le script tourne en root sur le nœud");
        if (string.IsNullOrWhiteSpace(_Name))
            return Messages.NewVm_Block_Name;
        return NameError
               ?? (_FromScript ? (_Script is null ? T("Script à choisir") : null) : _LxcTemplate is null ? T("Modèle à choisir") : null)
               ?? (!_FromScript && NewLxcRules.ApplianceFile(_LxcTemplate) is not null && LxcDownload is null ? Messages.NewVm_Error_StorageUnavailable : null)
               ?? (_Vnet is null && _Bridge is null ? T("Réseau à choisir") : null)
               ?? BridgeRefusal
               ?? (_Bridge is not null ? null : _Octet is null ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Block_Ip, Messages.Clone_Ip_Missing) : IpRange.Refusal(_Octet) ?? OctetRefusal)
               ?? (_Bridge is null && CheckedVmId is null ? T("IP en cours de vérification") : null)
               ?? (node is null ? T("Nœud à choisir") : NewVmRules.NodeRefusal(node, container: true))
               ?? (_DiskGb is not { } disk || disk < NewLxcRules.MinRootGb ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Refusal_Disk, NewLxcRules.MinRootGb, options.Defaults.DiskGbMax) : null)
               ?? (_Storage is null ? T("Stockage à choisir") : null)
               ?? ExtraDisksRefusal
               ?? (NodeStorages.FirstOrDefault(s => s.Storage == _Storage) is { } storage && _DiskGb is { } root ? NewVmRules.StorageRefusal(storage, root) : null)
               ?? NewLxcRules.MountsRefusal(Mounts)
               ?? CoresRefusal
               ?? NodeMemoryRefusal(node)
               ?? (_FromScript ? null : LxcAccessRefusal);
    }

    /// <summary>Requested RAM larger than all of the node's: the VM could never start.</summary>
    private string? NodeMemoryRefusal(NewVmNodeDto? node) => NewVmSizeRules.NodeMemoryRefusal(node, AddedMemoryBytes);

    private async Task CreateStackAsync()
    {
        if (_StackForm is null)
            return;
        _Busy = true;
        var done = await _StackForm.CreateAsync();
        _Busy = false;
        if (done && _Dialog is not null)
            await _Dialog.CloseAsync();
    }

    [CascadingParameter]
    private Task<AuthenticationState>? _AuthenticationState { get; set; }

    /// <summary>The Settings page is open to them; otherwise the advice says "ask an administrator for it".</summary>
    private bool _SeesSettings = true;

    /// <summary>
    ///     Opens the window and reads the choices again; <paramref name="node" />: node to propose by default if it fits ("New VM here" link);
    ///     <paramref name="docker" />: "Ready for Docker" ticked by default (link of the empty Docker page).
    /// </summary>
    /// <param name="node">Node proposed by default.</param>
    /// <param name="docker">"Ready for Docker" ticked by default.</param>
    /// <param name="template">Template chosen by default (link of the ready-to-use assistant): its node if it is local, then it.</param>
    public async Task ShowAsync(string? node = null, bool docker = false, int? template = null)
    {
        _Busy = false;
        if (_AuthenticationState is not null)
            _SeesSettings = _Access.Ui((await _AuthenticationState).User).InAny(UserRoles.OpenSettings);
        _WantDocker = docker;
        _Options = null;
        _Error = null;
        _VnetOptions = [];
        _IsoGroups = [];
        _Vnet = null;
        ResetBridge();
        _VnetOrigin = null;
        _Check = null;
        _Octet = _DiskGb = _Cores = _MemoryGb = _DiskBase = null;
        _DiskTyped = false;
        (_Count, _Series) = (1, []);
        _RowChecks.Clear();
        _RowCheckFailed.Clear();
        (_CpuType, _CpuOpen) = (null, false);
        _ExtraDisks = [];
        _ActiveDisk = 0;
        ResetDiskOptions();
        (_Kind, _LxcTemplate, _LxcMemoryMb, _LxcPassword, _AccessAsked) = (CreateKind.Vm, null, 2048, "", false);
        (_FromScript, _Catalog, _Script, _ScriptQuery, _ScriptName) = (false, null, null, "", "");
        _MountPaths.Clear();
        _Name = "";
        _Node = _Storage = _Iso = null;
        _Start = true;
        (_Pool, _Tags) = ("", []);
        _System = NewVmSystem.Iso;
        _WantedNode = node;
        (_Template, _TemplateOptions, _CiKeys, _Pasting, _Pasted, _CiOpen) = (null, [], [], false, "", false);
        (_DockerReady, _DockerError) = (false, null);
        (_Dhcp, _OsFamily, _DownloadDrivers, _ActionError, _KeysRead) = (false, null, false, null, false);
        (_ShownFor, _DcMenuOpen) = (Datacenter.Id, false);
        StateHasChanged();
        if (_Dialog is not null)
            await _Dialog.ShowAsync();
        if (_TargetCard is not null)
            await _TargetCard.ResetAsync();
        await LoadAsync();
        if (template is { } wanted && _Options?.Templates.FirstOrDefault(t => t.VmId == wanted) is { } chosen)
        {
            if (TemplateReadinessRules.PreselectNode(chosen, _Node) is { } templateNode && !AutoNode && _Options.Nodes.Any(n => n.Name == templateNode))
                SelectNode(templateNode, keepSource: false);
            PickTemplate(wanted, NewVmSourceRules.Images(_Options.Templates).Any(t => t.VmId == wanted) ? NewVmSystem.Image : NewVmSystem.Template);
        }

        StateHasChanged();
        await FocusNameAsync();
    }

    private async Task LoadAsync()
    {
        var datacenterId = Datacenter.Id;
        var response = await _Api.GetNewVmOptionsAsync(datacenterId);
        // Datacenter changed during the reading (pill): only the last reading counts.
        if (datacenterId != Datacenter.Id)
            return;
        if (!response.Success || response.Data is null)
        {
            _Error = response.Error;
            return;
        }

        var options = _Options = response.Data;
        _Error = null;
        // Limited to their groups: the pool is mandatory (the VM is born in it), hence no "None" and the first one by default.
        var pools = options.Pools.Select(p => new SelectOption<string>(p.Id, p.Id) { Hint = p.Client }).ToList();
        _PoolOptions = options.NodesRestricted ? pools : [new SelectOption<string>("", T("Aucun")), .. pools];
        if (options.NodesRestricted && _Pool.Length == 0 && options.Pools.Count > 0)
            _Pool = options.Pools[0].Id;
        // "Advanced" boxes of the disks: write back according to Settings, discard and IO thread ticked by default.
        _DefaultWriteBack = SettingRules.AsBoolean(await _Settings.GetTextAsync(NouvelleVmSettings.DiskWriteBack));
        ResetDiskOptions();
        // First configuration: values proposed from Settings, team keys ticked by default.
        if (options.Templates.Count > 0)
        {
            await LoadKeysAsync();
            _CiUser = _CiUserProposed = _LinuxUser = await _Settings.GetTextAsync(NouvelleVmSettings.CloudInitUser);
            _CiDns = await _Settings.GetTextAsync(NouvelleVmSettings.CloudInitDns);
            _CiDomain = await _Settings.GetTextAsync(NouvelleVmSettings.CloudInitDomain);
            _CiUpgrade = SettingRules.AsBoolean(await _Settings.GetTextAsync(NouvelleVmSettings.CloudInitUpgrade));
        }

        // Last choices of this datacenter taken up when they still fit (bounds, node, room, VNet not full), otherwise the proposed values.
        var defaults = options.Defaults;
        var last = await ReadChoicesAsync();
        // VMs in series: the name following the last one created here (web-01 → web-02), if nothing is typed yet.
        if (string.IsNullOrWhiteSpace(_Name) && last?.Name is { Length: > 0 } lastName)
            _Name = GuestNameRules.Next(lastName, options.UsedNames);
        _DiskGb = _DiskBase = NewVmSizeRules.Within(last?.DiskGb, defaults.DiskGbMin, defaults.DiskGbMax) ?? defaults.DiskGb;
        _Cores = NewVmSizeRules.Within(last?.Cores, defaults.CoresMin, defaults.CoresMax) ?? defaults.Cores;
        _MemoryGb = NewVmSizeRules.Within(last?.MemoryGb, defaults.MemoryGbMin, defaults.MemoryGbMax) ?? defaults.MemoryGb;
        // Storage chosen by hand, kept between two openings; failing that, that of the last creation.
        _KeptStorage = await ReadPrefAsync(NewVmFormRules.StorageKey(Datacenter.Id)) ?? last?.Storage;
        if (AutoNode)
            SelectNode(ResourceScopeRules.AutomaticStartNode(options), keepSource: false);
        else
            SelectNode(AllowedNode(_WantedNode) ?? AllowedNode(last?.Node) ?? NewVmRules.RecommendNode(options.Nodes, AddedMemoryBytes, options.Defaults.RamCeilingPercent, _Kind == CreateKind.Lxc) ?? (options.Nodes.Count > 0 ? options.Nodes[0].Name : null), keepSource: false);
        var kept = await ReadPrefAsync(NewVmFormRules.VnetKey(Datacenter.Id)) ?? last?.Vnet;
        var (proposed, mine) = NewVmRules.ProposedVnet(options.Vnets, kept);
        if (NodeBridges.Any(b => b.Name == kept))
            (proposed, mine) = (null, true);
        if ((mine ? kept : proposed?.Name) is { } network)
        {
            SelectVnet(network);
            _VnetOrigin = mine ? T("votre dernier réseau") : T("le plus utilisé");
        }
        if ((last is { DockerReady: true } || _WantDocker) && options.Templates.Count > 0)
        {
            _DockerReady = true;
            await EnsureDockerKeyAsync();
        }
    }

    /// <summary>Kept storage (chosen by hand, otherwise that of the last creation): taken up when it fits on the chosen node.</summary>
    private string? _KeptStorage;

    private void ApplyKeptStorage()
    {
        if (_KeptStorage is not null && NodeStorages.FirstOrDefault(s => s.Storage == _KeptStorage) is { } storage && _DiskGb is { } disk
            && NewVmRules.StorageRefusal(storage, disk) is null)
            _Storage = storage.Storage;
    }

    private async Task<NewVmChoices?> ReadChoicesAsync()
    {
        try
        {
            return NewVmFormRules.ReadChoices(await _Js.InvokeAsync<string?>("uiPrefs.get", NewVmFormRules.ChoicesKey(Datacenter.Id)));
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            return null;
        }
    }

    private async Task WriteChoicesAsync()
    {
        var choices = new NewVmChoices
        {
            Vnet = _Vnet?.Name ?? _Bridge?.Name, Node = AutoNode ? null : _Node, Storage = _Storage,
            DiskGb = _DiskGb, Cores = _Cores, MemoryGb = _MemoryGb, DockerReady = _DockerReady, Name = _Name.Trim()
        };
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", NewVmFormRules.ChoicesKey(Datacenter.Id), NewVmFormRules.WriteChoices(choices));
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Choices not kept: the proposed values will come back.
        }
    }

    /// <summary>"Ready for Docker" ticked: wilco's Docker key is read (created the first time) to be set by cloud-init.</summary>
    private async Task ToggleDockerAsync(ChangeEventArgs e)
    {
        _DockerReady = e.Value is true;
        _DockerError = null;
        if (_DockerReady)
            await EnsureDockerKeyAsync();
    }

    private async Task EnsureDockerKeyAsync()
    {
        if (_DockerKey is not null)
            return;
        var response = await _Api.EnsureDockerKeyAsync();
        if (response is { Success: true, Data.PublicKey: { Length: > 0 } key })
            _DockerKey = key;
        else
            (_DockerReady, _DockerError) = (false, response.Error?.Message ?? "");
    }

    /// <summary>Armed (or nothing to arm): the form appears, the name gets the focus.</summary>
    private async Task OnReadyChangedAsync(bool ready)
    {
        var opened = ready && !_Ready;
        _Ready = ready;
        if (opened)
        {
            StateHasChanged();
            await FocusNameAsync();
        }
    }

    private async Task FocusNameAsync()
    {
        try
        {
            if (HasNetworks)
                await _NameInput.FocusAsync();
        }
        catch (InvalidOperationException)
        {
            // Field not rendered yet: the person will click into it.
        }
        catch (JSException)
        {
            // Circuit being closed.
        }
    }

    /// <summary>
    ///     Creation through object groups without a node to choose: the window sends no node, the API takes "the freest one";
    ///     <see cref="_Node" /> is only that node, shown by its lists (storages, ISOs, templates).
    /// </summary>
    private bool AutoNode => _Options is { NodesRestricted: true, NodesPickable: false };

    /// <summary>Node said on screen: "the chosen node" without a node to choose (the API receives <see cref="ResourceScopeRules.AutoNodeAlias" />).</summary>
    private string? NodeShown => AutoNode ? T("le nœud retenu") : _Node;

    /// <summary>Creation limited to its object groups (mandatory pool, no LXC nor stack).</summary>
    private bool LimitedToGroups => _Options?.NodesRestricted == true;

    /// <summary>The node if it exists and can receive the VM, otherwise null.</summary>
    private string? AllowedNode(string? name) =>
        name is not null && _Options?.Nodes.FirstOrDefault(n => n.Name == name) is { } node && NewVmRules.NodeRefusal(node, _Kind == CreateKind.Lxc) is null ? node.Name : null;

    /// <summary>Where the proposed network comes from ("your last network", "the most used", bridge replaced); null as soon as the person chooses one.</summary>
    private string? _VnetOrigin;

    /// <summary>VNet or bridge chosen in the list: kept right away for the next opening, without waiting for a successful creation.</summary>
    private async Task ChooseVnetAsync(string name)
    {
        SelectVnet(name);
        _VnetOrigin = null;
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", NewVmFormRules.VnetKey(Datacenter.Id), name);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Choice not kept: the default proposal will come back.
        }
    }

    /// <summary>Storage chosen in the squares: kept right away for the next opening of this datacenter.</summary>
    private async Task KeepStorageAsync(string storage)
    {
        try
        {
            await _Js.TryVoidAsync("uiPrefs.set", NewVmFormRules.StorageKey(Datacenter.Id), storage);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            // Choice not kept: the storage proposed by default will come back.
        }
    }

    private async Task<string?> ReadPrefAsync(string key)
    {
        try
        {
            return await _Js.InvokeAsync<string?>("uiPrefs.get", key);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException)
        {
            return null;
        }
    }

    private void SelectVnet(string name)
    {
        var vnet = _Options?.Vnets.FirstOrDefault(v => v.Name == name);
        var bridge = vnet is null ? NodeBridges.FirstOrDefault(b => b.Name == name) : null;
        if (vnet is null && bridge is null)
            return;
        _CheckPending.Cancel();
        (_Vnet, _Bridge) = (vnet, bridge);
        // The IP is typed by hand: never prefilled; in series, the lines keep their numbers, checked again on this VNet.
        (_Octet, _Check) = (Series && _Series[0].Octet > 0 ? _Series[0].Octet : null, null);
        RecheckRows();
    }

    /// <summary>
    ///     Choice of a node: proposed storage; the chosen source is kept if the node offers it (the ISO itself if it sees it, otherwise the most
    ///     recent), otherwise the default one. <paramref name="keepSource" /> false (opening, other datacenter): the default source.
    /// </summary>
    private void SelectNode(string? node, bool keepSource = true)
    {
        if (_Options is null)
            return;
        _Node = node;
        RecheckRows();
        FollowNode(_Options);
        _Storage = NewVmRules.DefaultStorage(_Kind == CreateKind.Lxc ? _Options.ContainerStorages : _Options.Storages, node,
            _Kind == CreateKind.Lxc ? Math.Min(8, _DiskGb ?? 8) : _DiskGb ?? _Options.Defaults.DiskGb);
        ApplyKeptStorage();
        EnsureCloneStorage();
        // LXC templates: those of the node first, then those of the repository that it lacks (downloaded at the start of creation).
        var present = _Options.ContainerTemplates.Where(t => t.Node == node).ToList();
        _LxcTemplateOptions =
        [
            .. present.Select(t => new SelectOption<string>(t.VolId, t.Name) { Hint = DisplayFormat.Bytes(t.Size) }),
            .. _Options.Appliances.Where(a => present.All(t => !t.VolId.EndsWith("/" + a.Template, StringComparison.Ordinal)))
                .Select(a => new SelectOption<string>(NewLxcRules.ApplianceMark + a.Template, a.Headline) { Hint = T("à télécharger") })
        ];
        if (_LxcTemplateOptions.All(t => t.Value != _LxcTemplate))
            _LxcTemplate = _LxcTemplateOptions.Count > 0 ? _LxcTemplateOptions[0].Value : null;
        // Extra disks: a storage absent from the new node switches to that of the first disk.
        for (var i = 0; i < _ExtraDisks.Count; i++)
        {
            if (NodeStorages.All(s => s.Storage != _ExtraDisks[i].Storage) && _Storage is { } first)
                _ExtraDisks[i] = _ExtraDisks[i] with { Storage = first };
        }
        _IsoGroups = NewVmSourceRules.IsoGroups(_Options.Isos, node);
        _TemplateOptions =
        [
            // Ready-to-use ones first, marked; those to be finished by hand next, the reason on hover. Refused: only a disk of another node.
            .. TemplateReadinessRules.Ordered(_Options.Templates).Select(t => new SelectOption<int>(t.VmId, t.Name)
            {
                Hint = TemplateReadinessRules.CloneRefusal(t, node)
                       ?? T("{0} · {1} Go", TemplateReadinessRules.IsReady(t) ? T("prête à l'emploi") : T("à finir à la main"), NewVmRules.TemplateDiskGb(t)),
                Icon = TemplateReadinessRules.IsReady(t) ? "bi-rocket-takeoff" : "bi-wrench",
                Title = TemplateReadinessRules.ManualReason(t), Disabled = TemplateReadinessRules.CloneRefusal(t, node) is not null
            })
        ];
        // Source kept if the node offers it (the chosen ISO does not silently switch back to the ready image); otherwise ready
        // image by default when the node has one, otherwise the ISO.
        SelectSystem(keepSource ? NewVmSourceRules.SystemOnNode(_System, _Options.Templates, _Options.Isos, node) : NewVmSourceRules.DefaultSystem(_Options.Templates, node));
    }

    /// <summary>
    ///     Choice of the source: ready image (the one already chosen if the node can clone it, otherwise the most recent), ISO (the one already
    ///     chosen if the node sees it, otherwise the most recent), or home-made template (the one already chosen if it suits the node,
    ///     otherwise none: "Choose a template").
    /// </summary>
    private void SelectSystem(NewVmSystem system)
    {
        if (_Options is null)
            return;
        switch (system)
        {
            case NewVmSystem.Image:
                var images = NewVmSourceRules.Images(_Options.Templates);
                PickTemplate(images.FirstOrDefault(t => t.VmId == _Template && NewVmRules.TemplateRefusal(t, _Node) is null)?.VmId
                               ?? NewVmSourceRules.DefaultImage(_Options.Templates, _Node), system);
                break;
            case NewVmSystem.Template:
                PickTemplate(_TemplateOptions.FirstOrDefault(t => t.Value == _Template && !t.Disabled)?.Value
                             ?? TemplateReadinessRules.DefaultTemplate(_Options.Templates, _Node), system);
                break;
            default:
                _System = NewVmSystem.Iso;
                var all = _IsoGroups.SelectMany(g => g.Isos).ToList();
                if (all.All(i => i.VolId != _Iso))
                    _Iso = NewVmSourceRules.DefaultIso(_IsoGroups);
                // ISO without a typed disk: the size proposed without a template (last choice or setting), not that of the previous template.
                if (!_DiskTyped && _Kind != CreateKind.Lxc && _DiskBase is not null && _DiskGb != _DiskBase)
                {
                    _DiskGb = _DiskBase;
                    OnDiskChanged();
                }

                break;
        }
    }

    private void SelectImageSource() => SelectSystem(NewVmSystem.Image);

    private void SelectHomeTemplate() => SelectSystem(NewVmSystem.Template);

    private void SelectTemplate(int vmId) => PickTemplate(vmId, _System);

    /// <summary>Cloned template (ready image or home-made template): disk at least of its size, template account proposed as long as it has not been changed.</summary>
    private void PickTemplate(int? vmId, NewVmSystem system)
    {
        _System = system;
        _Template = vmId;
        EnsureCloneStorage();
        if (SelectedTemplate is not { } template)
        {
            // Back to an ISO without having touched the disk: the size proposed without a template.
            if (!_DiskTyped && _Kind != CreateKind.Lxc && _DiskBase is not null)
            {
                _DiskGb = _DiskBase;
                OnDiskChanged();
            }

            return;
        }

        if (_Options is { Defaults: var d } && !_DiskTyped)
        {
            // Template disk at its own size as long as nothing is typed: no more silent enlargement.
            _DiskGb = NewVmRules.DiskForTemplate(template, d.DiskGbMin, d.DiskGbMax);
            OnDiskChanged();
        }
        else if (_DiskGb < NewVmRules.TemplateDiskGb(template))
            _DiskGb = NewVmRules.TemplateDiskGb(template);
        var proposed = CloudImages.TemplateUser(template, _LinuxUser);
        if (_CiUser == _CiUserProposed || _CiUser.Length == 0)
            _CiUser = proposed;
        _CiUserProposed = proposed;
    }

    /// <summary>First configuration in one line: account, SSH keys, fixed IP of the VNet.</summary>
    private string CloudInitSummary =>
        SelectedTemplate is { Windows: true }
            ? T("Compte {0}, {1}.", _CiUser.Trim(), IpSummary)
            : T("Compte {0}, {1}, {2}.", _CiUser.Trim(), CiKeys.Count == 0 ? T("sans clé SSH") : Words.N(CiKeys.Count, T("clé SSH"), T("clés SSH")), IpSummary);

    private string IpSummary => _Bridge is not null && FixedAddress ? T("IP fixe") : _Bridge is not null || _Dhcp ? T("IP par DHCP") : T("IP fixe du VNet");

    /// <summary>
    ///     Team keys (Settings) and mine (My account › My SSH keys), ticked by default: the team ones marked by
    ///     default, and all of mine; one click unticks them for this VM.
    /// </summary>
    private async Task LoadKeysAsync()
    {
        _Team = (await _Api.GetCloudInitKeysAsync()).Data ?? [];
        _Mine = (await _Api.GetMySshKeysAsync()).Data ?? [];
        _KeysRead = true;
        _CiKeys = [.. _Team.Where(t => t.Default).Select(t => t.Line), .. _Mine.Select(m => m.Line).Where(l => _Team.All(t => t.Line != l))];
    }

    private void ToggleKey(string line)
    {
        _AccessAsked = true;
        if (!_CiKeys.Remove(line))
            _CiKeys.Add(line);
    }

    private void AddPasted()
    {
        if (CloudInitRules.ParseKey(_Pasted) is not { } key)
            return;
        if (!_CiKeys.Contains(key.Line))
            _CiKeys.Add(key.Line);
        (_Pasted, _Pasting) = ("", false);
    }

    /// <summary>Disk size typed or set with the arrows: it becomes the user's choice.</summary>
    private void OnDiskTyped()
    {
        _DiskTyped = true;
        OnDiskChanged();
    }

    /// <summary>Disk size changed: the chosen storage that no longer has room gives way to the proposed storage.</summary>
    private void OnDiskChanged()
    {
        if (_Options is null || _DiskGb is not { } size)
            return;
        if (NodeStorages.FirstOrDefault(s => s.Storage == _Storage) is not { } current || NewVmRules.StorageRefusal(current, size) is not null)
            _Storage = NewVmRules.DefaultStorage(_Kind == CreateKind.Lxc ? _Options.ContainerStorages : _Options.Storages, _Node, size);
        EnsureCloneStorage();
    }

    /// <summary>Range of the VM IPs (Settings): bounds of the field and the "From 2 to 254" refusal.</summary>
    private VmIpRange IpRange => _Options is { Defaults: var d } ? new VmIpRange(d.IpFrom, d.IpTo) : VmIpRange.Default;

    /// <summary>"Take .N" next to an empty or refused IP: the first free no. of the VNet, checked like a keystroke.</summary>
    private async Task TakeOctetAsync(int octet)
    {
        _Octet = octet;
        await OnOctetChangedAsync();
    }

    private async Task OnOctetChangedAsync()
    {
        var token = _CheckPending.Renew();
        if (_Vnet is not { } vnet || _Octet is not { } octet)
        {
            _Check = null;
            return;
        }

        try
        {
            await Task.Delay(_CheckPause, token);
            var response = await _Api.CheckNewVmIpAsync(Datacenter.Id, vnet.Name, octet, AutoNode ? null : _Node, token);
            if (!token.IsCancellationRequested)
                _Check = response.Success ? response.Data : new NewVmCheckDto(vnet.Name, octet, null, response.Error?.Message ?? "");
        }
        catch (OperationCanceledException)
        {
            // Next keystroke: this check is replaced.
        }
    }

    /// <summary>
    ///     Extra disk: of the proposed size, on the storage of the first one if it still has room, otherwise the first one that has it; it becomes
    ///     the disk to place (blue line).
    /// </summary>
    private void AddExtraDisk()
    {
        if (_Options is null || NodeStorages.Count == 0)
            return;
        var size = Math.Clamp(_Options.Defaults.DiskGb, DiskAddRules.MinGb, DiskAddRules.MaxGb);
        var index = _ExtraDisks.Count + 1;
        List<(string?, int)> disks = [.. Disks, (null, size)];
        var storage = new[] { _Storage }.Concat(NodeStorages.Select(s => s.Storage)).OfType<string>()
            .FirstOrDefault(id => NodeStorages.FirstOrDefault(s => s.Storage == id) is { } s && NewVmRules.DiskPlacementRefusal(s, disks, Copies) is null)
            ?? _Storage ?? NodeStorages[0].Storage;
        _ExtraDisks.Add(new NewVmDiskRequest(storage, size, DiskOptions.Default(_DefaultWriteBack)));
        _ActiveDisk = index;
    }

    /// <summary>Removes an extra disk; the paths of the following mount points move up one line.</summary>
    private void RemoveExtraDisk(int index)
    {
        if (index >= _ExtraDisks.Count)
            return;
        _ExtraDisks.RemoveAt(index);
        // Expanded lines: that of the removed disk closes, the following ones move up (line = index + 1).
        var open = _OpenDiskOptions.Where(r => r != index + 1).Select(r => r > index + 1 ? r - 1 : r).ToList();
        _OpenDiskOptions.Clear();
        _OpenDiskOptions.UnionWith(open);
        var paths = _MountPaths.Where(p => p.Key != index).ToDictionary(p => p.Key > index ? p.Key - 1 : p.Key, p => p.Value);
        _MountPaths.Clear();
        foreach (var (key, value) in paths)
            _MountPaths[key] = value;
        _ActiveDisk = Math.Min(_ActiveDisk, _ExtraDisks.Count);
    }

    /// <summary>Disk to place (0: the first): the blue line, the one whose squares choose the storage.</summary>
    private int _ActiveDisk;

    // "Advanced" boxes of the disks: write back by default according to Settings, expanded lines, boxes of disk 1.
    private bool _DefaultWriteBack = true;
    private readonly HashSet<int> _OpenDiskOptions = [];
    private DiskOptions _Disk1Options = DiskOptions.Default(true);

    /// <summary>Disk 1 of a VM from a template: its own, with its options (no "Advanced" link).</summary>
    private bool TemplateDisk(int row) => row == 0 && Clone;

    /// <summary>Boxes of disk <paramref name="row" /> (0: the first).</summary>
    private DiskOptions DiskOptionsOf(int row) =>
        row == 0 ? _Disk1Options : _ExtraDisks[row - 1].Options ?? DiskOptions.Default(_DefaultWriteBack);

    private void SetDiskOptions(int row, DiskOptions options)
    {
        if (row == 0)
            _Disk1Options = options;
        else if (row - 1 < _ExtraDisks.Count)
            _ExtraDisks[row - 1] = _ExtraDisks[row - 1] with { Options = options };
    }

    private void ToggleDiskOptions(int row)
    {
        if (!_OpenDiskOptions.Remove(row))
            _OpenDiskOptions.Add(row);
    }

    private void ResetDiskOptions()
    {
        _Disk1Options = DiskOptions.Default(_DefaultWriteBack);
        _OpenDiskOptions.Clear();
    }

    /// <summary>
    ///     Bus of the disks (that of disk 1, which the extra disks take up): SATA for a Windows without virtio drivers, otherwise SCSI on
    ///     the virtio-scsi-single controller. From a template, its bus is not known here: the box stays enabled, the API ignores it if it refuses it.
    /// </summary>
    private bool IoThreadAccepted =>
        Clone || _Iso is not { } iso || _Options is not { } options
        || DiskAddRules.AcceptsIoThread(
            NewVmRules.Hardware(NewVmRules.IsoName(iso), NewVmRules.DriversIso(options.Isos, _Node) ?? (_DownloadDrivers ? "" : null), EffectiveFamily).DiskKey,
            DiskAddRules.SingleScsiController);

    /// <summary>Storage of disk <paramref name="index" /> (0: the first), null if it is not chosen yet.</summary>
    private string? DiskStorage(int index) => index == 0 ? _Storage : index - 1 < _ExtraDisks.Count ? _ExtraDisks[index - 1].Storage : null;

    /// <summary>All disks in order (storage, size): the space of the squares is counted with the disks combined.</summary>
    private IReadOnlyList<(string? Storage, int SizeGb)> Disks => [(_Storage, _DiskGb ?? 0), .. _ExtraDisks.Select(d => ((string?)d.Storage, d.SizeGb))];

    /// <summary>Click on a square: the storage of the disk to place.</summary>
    private void PlaceActiveDisk(string storage)
    {
        if (_ActiveDisk == 0)
        {
            _Storage = _KeptStorage = storage;
            _ = KeepStorageAsync(storage);
        }
        else if (_ActiveDisk - 1 < _ExtraDisks.Count)
            _ExtraDisks[_ActiveDisk - 1] = _ExtraDisks[_ActiveDisk - 1] with { Storage = storage };
    }

    private void SetExtraSize(int index, int? size)
    {
        if (index < _ExtraDisks.Count && size is { } gb)
            _ExtraDisks[index] = _ExtraDisks[index] with { SizeGb = gb };
    }

    /// <summary>Room for the extra disks: each storage must hold all the disks put on it (the first included).</summary>
    private string? ExtraDisksRefusal => NewVmSizeRules.ExtraDisksRefusal(NodeStorages, _Storage, _DiskGb, _ExtraDisks, Copies);

    /// <summary>VMs created at once (the series): each has its disks, the space is counted for all.</summary>
    private int Copies => Math.Max(1, _Series.Count);

    private async Task CreateAsync()
    {
        if (_Busy)
            return;

        if (AccessPending && !_Busy && !_Access.IsViewingAs)
        {
            _AccessAsked = true;
            return;
        }
        if (!CanCreate || (!Series && _Bridge is null && CheckedVmId is null))
            return;
        // On a bridge: neither VNet nor last number, the API takes the next free VM number.
        var (vnet, octet) = (_Vnet?.Name ?? "", _Bridge is null ? _Octet!.Value : 0);
        var name = _Name.Trim();
        _ActionError = null;
        _RevealedError = null;
        if (_Kind == CreateKind.Lxc && _FromScript && _Script is { } script)
        {
            var launch = new HelperScriptRequest
            {
                Slug = script.Slug, Name = name, Vnet = vnet, Octet = octet, Bridge = _Bridge?.Name, Ip = BridgeIp, Gateway = BridgeGateway,
                Node = _Node!, Storage = _Storage!, DiskGb = _DiskGb!.Value,
                Cores = _Cores!.Value, MemoryMb = _LxcMemoryMb
            };
            _Busy = true;
            var launched = await _Runner.RunClientInFormAsync(() => _Api.LaunchHelperScriptAsync(Datacenter.Id, launch), T("Créer — {0}", name), null, error => _ActionError = error);
            _Busy = false;
            if (launched is not null && _Dialog is not null)
                await _Dialog.CloseAsync();
            return;
        }

        if (_Kind == CreateKind.Lxc)
        {
            var download = LxcDownload;
            var container = new NewLxcRequest
            {
                Name = name, Template = download is null ? _LxcTemplate : null, Appliance = download?.File, DownloadStorage = download?.Storage,
                Vnet = vnet, Octet = octet, Bridge = _Bridge?.Name, VlanTag = BridgeVlan, Ip = BridgeIp, Gateway = BridgeGateway,
                Node = _Node!, Storage = _Storage!, DiskGb = _DiskGb!.Value, Mounts = Mounts, Cores = _Cores!.Value,
                MemoryMb = _LxcMemoryMb, Password = string.IsNullOrEmpty(_LxcPassword) ? null : _LxcPassword, SshKeys = [.. _CiKeys], Start = _Start,
                Pool = _Pool.Length == 0 ? null : _Pool, Tags = _Tags
            };
            _Busy = true;
            var created = await _Runner.RunClientInFormAsync(() => _Api.CreateContainerAsync(Datacenter.Id, container), T("Créer — {0}", name), null, error => _ActionError = error);
            _Busy = false;
            if (created is not null && _Dialog is not null)
                await _Dialog.CloseAsync();
            else if (created is null)
                await RecheckAfterRefusalAsync();
            return;
        }

        var request = new NewVmRequest
        {
            Name = name, Vnet = vnet, Octet = octet, Bridge = _Bridge?.Name, VlanTag = BridgeVlan, Ip = BridgeIp, Gateway = BridgeGateway,
            Node = AutoNode ? "" : _Node!, Storage = _Storage!, DiskGb = _DiskGb!.Value,
            Iso = Clone ? "" : _Iso!, OsFamily = Clone ? null : EffectiveFamily, Cores = _Cores!.Value, CpuType = _CpuType, MemoryGb = _MemoryGb!.Value, Start = _Start, Pool = _Pool.Length == 0 ? null : _Pool, Tags = _Tags,
            DownloadDrivers = !Clone && _DownloadDrivers && WindowsHardware is { DriversIso: null },
            Template = Clone ? _Template : null, CloudInitUser = _CiUser.Trim(), CloudInitKeys = CiKeys, CloudInitDns = _CiDns,
            CloudInitSearchDomain = _CiDomain.Trim(), CloudInitUpgrade = _CiUpgrade, ExtraDisks = [.. _ExtraDisks], Dhcp = ReadyTemplate && _Dhcp,
            DiskOptions = Clone ? null : _Disk1Options,
            // In series: one VM per line, the first being the one at the top.
            Series = Series ? [.. _Series.Select(s => s with { Name = s.Name.Trim() })] : []
        };
        _Busy = true;
        // Label "Créer — eval-x": the toast names the VM ("Creation of eval-x launched"); in series, the first and the last.
        var label = Series ? T("Créer — {0} à {1}", _Series[0].Name.Trim(), _Series[^1].Name.Trim()) : T("Créer — {0}", name);
        var job = await _Runner.RunClientInFormAsync(() => _Api.CreateVmAsync(Datacenter.Id, request), label, null, error => _ActionError = error);
        _Busy = false;
        if (job is null)
        {
            await RecheckAfterRefusalAsync();
            return;
        }
        await WriteChoicesAsync();
        if (_Dialog is not null)
            await _Dialog.CloseAsync();
    }

    private ElementReference _ActionErrorBox;
    private string? _RevealedError;

    /// <summary>Creation refused: the no. is read again (another tab may have taken it, the "free" mark becomes "taken"), the refusal is brought on screen.</summary>
    private async Task RecheckAfterRefusalAsync()
    {
        if (_ActionError is not null && !Series && _Vnet is not null && _Octet is not null)
            await OnOctetChangedAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_ActionError?.Message is not { } shown || shown == _RevealedError)
            return;
        _RevealedError = shown;
        // The window body scrolls: a refusal right at the bottom would stay out of sight.
        await _Js.TryVoidAsync("formHelper.revealError", _ActionErrorBox);
    }

    public void Dispose()
    {
        _CheckPending.Dispose();
        _RowCheckPending.Dispose();
    }
}
