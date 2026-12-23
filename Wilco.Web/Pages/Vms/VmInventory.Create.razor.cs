using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Wilco.Shared.Components;

namespace Wilco.Pages.Vms;

/// <summary>VM inventory: "New VM" (button, ?new=1 link, choice of the datacenter on "All").</summary>
public sealed partial class VmInventory
{
    // "New VM…": button of the header ("VM creation" function in this datacenter, a group is enough as for the API, never in "view as"),
    // and ?new=1 link.
    private NewVmDialog? _NewVmDialog;
    private bool _NewVmPending;
    private bool _NewVmLinkUsed;

    /// <summary>"1": open "New VM…" on arrival (link of a node, with ?node=).</summary>
    [SupplyParameterFromQuery(Name = "new")]
    public string? NewVmQuery { get; set; }

    /// <summary>"1" with "new": "Ready for Docker" ticked by default (Docker page of a datacenter without Docker).</summary>
    [SupplyParameterFromQuery(Name = "docker")]
    public string? DockerQuery { get; set; }

    /// <summary>With "new": template chosen by default ("Open New VM" of the ready-to-use assistant).</summary>
    [SupplyParameterFromQuery(Name = "template")]
    public int? TemplateQuery { get; set; }

    private bool CanCreateVm => CurrentHealth is not null && _Access.CanInDatacenter(Capabilities.VmCreate, _DatacenterId);

    // The link opens the window only once: "new" is removed from the address (neither going back nor a filter reopen it); once
    // removed, the next link reopens it.
    private void TakeNewVmLink()
    {
        if (NewVmQuery != "1")
            _NewVmLinkUsed = false;
        _NewVmPending = NewVmQuery == "1" && !_NewVmLinkUsed;
    }

    /// <summary>
    ///     "New VM…" link: the window of the link's datacenter, once displayed; unknown datacenter or missing function: the request
    ///     is dropped and leaves the address.
    /// </summary>
    private async Task FollowNewVmLinkAsync()
    {
        var step = InventoryLinkRules.NewVm(InitialDatacenter, _DatacenterId, _Datacenters.Select(d => d.Datacenter.Id), CanCreateVm,
            _NewVmDialog?.Datacenter.Id);
        if (step == NewVmLinkStep.Wait)
            return;
        (_NewVmPending, _NewVmLinkUsed) = (false, true);
        var docker = DockerQuery == "1";
        var template = TemplateQuery;
        _Navigation.NavigateTo(_Navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { ["new"] = null, ["docker"] = null, ["template"] = null }),
            replace: true);
        if (step == NewVmLinkStep.Open && _NewVmDialog is not null)
            await _NewVmDialog.ShowAsync(InitialNode, docker, template);
    }

    // "Create" on "All": menu open, and chosen datacenter whose window is waiting to be rendered.
    private DropdownMenu? _CreateMenu;
    private string? _CreateOn;

    private IReadOnlyList<CreateTarget> CreateTargets => InventoryCreateRules.Targets(_Datacenters,
        id => _Access.CanInDatacenter(Capabilities.VmCreate, id), id => OverviewOf(id)?.Datacenter.Arming);

    private CreateMode CreateButtonMode => InventoryCreateRules.Mode(IsAll, CanCreateVm, IsAll ? CreateTargets : []);

    /// <summary>Datacenter of the "Create" window opened from "All" (the inventory stays on "All").</summary>
    private string? _CreateDatacenterId;

    /// <summary>Datacenter of the "Create" window: the one chosen from "All", otherwise the displayed one (with the creation right).</summary>
    private DatacenterHealth? NewVmHealth => IsAll
        ? _Datacenters.FirstOrDefault(d => d.Datacenter.Id == _CreateDatacenterId)
        : CanCreateVm ? CurrentHealth : null;

    private async Task CreateDirectAsync()
    {
        if (!IsAll)
        {
            if (_NewVmDialog is not null)
                await _NewVmDialog.ShowAsync();
        }
        else if (InventoryCreateRules.Single(CreateTargets) is { } single)
            await CreateOnAsync(single);
    }

    /// <summary>
    ///     Datacenter chosen from "All": the inventory stays on "All", the window opens on this
    ///     datacenter (recalled as a pill, editable) at the next render.
    /// </summary>
    private async Task CreateOnAsync(string datacenterId)
    {
        _CreateMenu?.Close();
        if (_NewVmDialog is not null && _NewVmDialog.Datacenter.Id == datacenterId)
        {
            await _NewVmDialog.ShowAsync();
            return;
        }

        _CreateDatacenterId = _CreateOn = datacenterId;
    }

    /// <summary>Another datacenter chosen in the pill of the open window: it reads its choices again for it.</summary>
    private void ChangeCreateDatacenter(string datacenterId) => _CreateDatacenterId = datacenterId;
}
