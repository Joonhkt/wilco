using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components.Web;

namespace Wilco.Services;

/// <summary>Object targeted by a right-click.</summary>
public abstract record ContextMenuTarget;

/// <summary>
///     A VM or a container (its datacenter: confirmation and arming of actions). <c>Migrate</c>: opens the migration window in
///     place (inventory); null: "Migrate" leads to the VM page.
/// </summary>
public sealed record GuestMenuTarget(DatacenterRef Datacenter, GuestSummary Guest, Func<GuestSummary, Task>? Migrate = null) : ContextMenuTarget;

public sealed record NodeMenuTarget(string DatacenterId, string Node) : ContextMenuTarget;

public sealed record StorageMenuTarget(string DatacenterId, string Node, string Storage) : ContextMenuTarget;

public sealed record DatacenterMenuTarget(string DatacenterId, string Name) : ContextMenuTarget;

/// <summary>
///     Right-click on a checked VM among several: the menu, computed by the page (ContextMenuRules.Selection), acts on all
///     the checked VMs; the page runs the chosen action (<paramref name="Run" />).
/// </summary>
public sealed record SelectionMenuTarget(ContextMenu Menu, Func<ContextMenuItem, Task> Run) : ContextMenuTarget;

/// <summary>Current right-click: pointer position (in the window) and targeted object.</summary>
public sealed record ContextMenuRequest(double X, double Y, ContextMenuTarget Target);

/// <summary>
///     Right-click menu, one for the whole application (Shared/Components/Layout/ContextMenuHost, placed once in the layout): a
///     page only says what is targeted; the host computes the rights, shows the menu and runs the action.
/// </summary>
public sealed class ContextMenuService
{
    public ContextMenuRequest? Current { get; private set; }

    public event Action? Changed;

    public void ShowGuest(MouseEventArgs e, DatacenterRef datacenter, GuestSummary guest, Func<GuestSummary, Task>? migrate = null) =>
        Show(e, new GuestMenuTarget(datacenter, guest, migrate));

    public void ShowNode(MouseEventArgs e, string datacenterId, string node) => Show(e, new NodeMenuTarget(datacenterId, node));

    public void ShowStorage(MouseEventArgs e, string datacenterId, string node, string storage) =>
        Show(e, new StorageMenuTarget(datacenterId, node, storage));

    public void ShowDatacenter(MouseEventArgs e, string datacenterId, string name) => Show(e, new DatacenterMenuTarget(datacenterId, name));

    public void ShowSelection(MouseEventArgs e, ContextMenu menu, Func<ContextMenuItem, Task> run) => Show(e, new SelectionMenuTarget(menu, run));

    public void Close()
    {
        if (Current is null)
            return;
        Current = null;
        Changed?.Invoke();
    }

    private void Show(MouseEventArgs e, ContextMenuTarget target)
    {
        ArgumentNullException.ThrowIfNull(e);
        Current = new ContextMenuRequest(e.ClientX, e.ClientY, target);
        Changed?.Invoke();
    }
}
