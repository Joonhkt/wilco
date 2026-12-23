using Wilco.Services;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Wilco.Shared.Components.SortableTable;
using static Entities.Services.InventoryFilterRules;

namespace Wilco.Pages.Vms;

/// <summary>VM inventory: actions on filters, views, types and selection.</summary>
public sealed partial class VmInventory
{
    /// <summary>"VM" tile: all the VMs, without the filters the tiles set (status, HA).</summary>
    private void ShowAll()
    {
        _Statuses = new HashSet<string>();
        _HaStates = new HashSet<string>();
        ForgetAddressFilter(StatusParameter);
    }

    /// <summary>Status tile: keep only this status, or remove the filter if the tile was pressed.</summary>
    private void ToggleStatus(string status)
    {
        _Statuses = InventoryFigures.ToggleOnly(_Statuses, status);
        ForgetAddressFilter(StatusParameter);
    }

    private void ToggleHa() => _HaStates = InventoryFigures.ToggleOnly(_HaStates, HaManaged);

    private void ClearIdFilter()
    {
        _IdFilter = null;
        _PresetBanner = null;
        _Selected.Clear();
        _RefreshKey++;
        _Navigation.NavigateTo(_Navigation.GetUriWithQueryParameter("ids", (string?)null), replace: true);
    }

    /// <summary>
    ///     A filter coming from the address (dashboard link, Health link…) that is modified leaves it: reloading the page does not restore it.
    /// </summary>
    private void ForgetAddressFilter(string parameter)
    {
        var fromAddress = parameter == StatusParameter ? InitialStatus : InitialNode;
        if (string.IsNullOrEmpty(fromAddress))
            return;
        // Written address noted: otherwise the old one (from before the clearing) would block writing it again if the same filter is put back.
        var target = _Navigation.GetUriWithQueryParameter(parameter, (string?)null);
        _WrittenAddress = target;
        _Navigation.NavigateTo(target, replace: true);
    }

    /// <summary>Nodes of the displayed groups (VMs kept by the filters).</summary>
    private List<string> GroupNodes => [.. Filtered.Select(GroupKeyOf).Distinct(StringComparer.Ordinal)];

    /// <summary>"Collapse all" / "Expand all": all the node groups of the list at once.</summary>
    private void CollapseAll(bool collapse)
    {
        if (collapse)
            _CollapsedNodes.UnionWith(GroupNodes);
        else
            _CollapsedNodes.Clear();
        _RefreshKey++;
    }

    /// <summary>Grouping (List or By node): combines with the layout.</summary>
    private Task SetGroupingAsync(bool byHost) => SetViewAsync(InventoryViewRules.WithGrouping(_View, byHost));

    /// <summary>Layout (full page, Side by side or Panel): combines with the grouping.</summary>
    private Task SetLayoutAsync(InventoryView layout) => SetViewAsync(InventoryViewRules.WithLayout(_View, layout));

    /// <summary>View (grouping + layout), kept by the browser; the open page stays (same VM) if the view shows it in the page.</summary>
    private async Task SetViewAsync(InventoryView view)
    {
        _View = view;
        _Opened = InventoryViewRules.OpenedAfterViewChange(_Opened, view);
        _RefreshKey++;
        await _Js.TryVoidAsync("uiPrefs.set", ViewPreference, InventoryViewRules.PreferenceOf(view));
    }

    private void CloseSheet() => _Opened = null;

    /// <summary>"Expand": the page of the VM, like opening a row in the other views.</summary>
    private void ExpandSheet()
    {
        if (_Opened is { } opened)
            _Navigation.NavigateTo(AppLinks.Guest(opened.DatacenterId, opened.VmId));
    }

    /// <summary>"Panel": a click in the list outside a row closes the page (a row opens the other VM).</summary>
    private void OnListClick()
    {
        if (_RowOpened)
            _RowOpened = false;
        else if (_View.HasFlag(InventoryView.Panel))
            _Opened = null;
    }

    private void OnViewKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape" && _Opened is not null)
            _Opened = null;
    }

    /// <summary>Name link: in views with an embedded page, opens the page inside the page (the link itself is not followed).</summary>
    private void OnNameClick(GuestSummary guest)
    {
        // The link stops the click (stopPropagation): OnListClick never receives it, so no "row opened" flag to set here.
        if (OpensInPage)
            Open(guest, fromRow: false);
    }

    private void ClearSelection()
    {
        _Selected.Clear();
        _SelectedDocker.Clear();
        _Panel = BulkPanel.None;
        _RefreshKey++;
    }

    /// <summary>Type pill (only one at a time).</summary>
    private Task ToggleTypeAsync(InventoryType type) => SetTypesAsync(_Types.Toggle(type));

    private Task OnlyTypeAsync(InventoryType type) => SetTypesAsync(InventoryTypes.Only(type));

    /// <summary>The "templates" tile is pressed: the list only shows templates.</summary>
    private bool TemplatesOnly => _Types == InventoryTypes.Only(InventoryType.Templates);

    /// <summary>"templates" tile: shows only them; a second click puts all the type boxes back.</summary>
    private Task ToggleTemplatesAsync() => TemplatesOnly ? SetTypesAsync(InventoryTypes.All) : OnlyTypeAsync(InventoryType.Templates);

    private async Task SetTypesAsync(InventoryTypes types)
    {
        _Types = types;
        _RefreshKey++;
        await _Js.TryVoidAsync("uiPrefs.set", TypesPreference, types.Key ?? "");
    }

    /// <summary>"N filtered objects": status, HA, node, pool, tags and VNet reset; the type buttons stay as they are.</summary>
    private void ResetFilters()
    {
        (_Statuses, _HaStates, _Nodes, _Pools, _Oses, _Tags, _Vnets) =
            (new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
        _RefreshKey++;
    }

    private void ClearSearch()
    {
        _Search = "";
        RevealFoundDocker();
    }

    /// <summary>Key of a Docker host VM (collapsed state of its containers): that of the Docker page.</summary>
    private static string DockerHostKey(GuestSummary g) => InventoryRowRules.DockerHostKey(g.DatacenterId, g.VmId);

    private void ToggleDockerHost(GuestSummary g)
    {
        if (!_CollapsedDocker.Remove(DockerHostKey(g)))
            _CollapsedDocker.Add(DockerHostKey(g));
        _RefreshKey++;
    }

    /// <summary>Search that finds a container: its VM shows expanded (collapsible afterwards in one click).</summary>
    private void RevealFoundDocker()
    {
        var found = Filtered.Where(g => InventoryDockerRules.FoundBySearch(DockerShown(g), _Search)).Select(DockerHostKey).ToList();
        // Count and not Any: each host found is expanded, not only the first one.
        var unfolded = found.Count(_CollapsedDocker.Remove);
        if (unfolded > 0)
            _RefreshKey++;
    }

    /// <summary>Ticking a container: the panels (Back up, HA), reserved to VMs, close.</summary>
    private void ToggleDocker(DockerRow row)
    {
        var key = DockerViewRules.RowKey(row);
        GuestPickRules.Toggle(_SelectedDocker, key);
        _Panel = BulkPanel.None;
        _RefreshKey++;
    }

    /// <summary>Page of a container: its stack, otherwise its Docker host.</summary>
    private static string DockerUrl(DockerRow row) => row.Container.Stack is { } stack
        ? DockerRules.StackUrl(row.Host.DatacenterId, row.Host.VmId, stack)
        : DockerRules.HostUrl(row.Host.DatacenterId, row.Host.VmId);

    private void Toggle(GuestSummary guest)
    {
        GuestPickRules.Toggle(_Selected, Key(guest));
        _RefreshKey++;
    }

    private void ToggleAll()
    {
        if (AllSelected)
        {
            _Selected.Clear();
            _SelectedDocker.Clear();
        }
        else
        {
            _Selected.UnionWith(ApplyOwn().Select(Key));
            _SelectedDocker.UnionWith(ShownDocker.Select(DockerViewRules.RowKey));
        }

        _RefreshKey++;
    }

    private bool NodeAllSelected(TableGroup<GuestSummary> group) => group.Items.Count > 0 && group.Items.All(g => _Selected.Contains(Key(g)));

    private void ToggleNode(TableGroup<GuestSummary> group)
    {
        if (NodeAllSelected(group))
            _Selected.ExceptWith(group.Items.Select(Key));
        else
            _Selected.UnionWith(group.Items.Select(Key));
        _RefreshKey++;
    }
}
