using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Wilco.Services;

/// <summary>
///     Pages visited in the circuit (pure core <see cref="NavigationTrail" />), for the "Back" button of the VM page. Started by the
///     layout (MainLayout): the first displayed page is noted, then each navigation.
/// </summary>
internal sealed class PageHistory : IDisposable
{
    private readonly NavigationManager _Navigation;
    private readonly NavigationTrail _Trail = new();

    public PageHistory(NavigationManager navigation)
    {
        _Navigation = navigation;
        _Trail.Visit(navigation.ToBaseRelativePath(navigation.Uri));
        navigation.LocationChanged += OnLocationChanged;
    }

    /// <summary>Address of the previous page, null if the page was opened directly.</summary>
    public string? Previous => _Trail.Previous;

    /// <summary>Goes back to the previous page, or to <paramref name="fallback" /> if it is unknown.</summary>
    public void Back(string fallback)
    {
        var target = _Trail.Previous ?? fallback;
        if (_Trail.Previous is not null)
            _Trail.Back();
        _Navigation.NavigateTo(target);
    }

    public void Dispose() => _Navigation.LocationChanged -= OnLocationChanged;

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e) => _Trail.Visit(_Navigation.ToBaseRelativePath(e.Location));
}

/// <summary>
///     Inventory state kept when leaving it (datacenter, search, filters, collapsed nodes and Docker containers): the "Back" button of the VM page
///     restores it as is, scroll position included (kept by the browser on click, sessionStorage).
/// </summary>
internal sealed class InventoryReturnState
{
    private InventorySnapshot? _Saved;
    private bool _RestoreRequested;

    public void Save(InventorySnapshot snapshot) => _Saved = snapshot;

    /// <summary>The next display of the inventory takes back the kept state (return from a VM page).</summary>
    public void RequestRestore() => _RestoreRequested = _Saved is not null;

    /// <summary>State to take back, only once; null for an ordinary opening of the inventory.</summary>
    public InventorySnapshot? TakeRestore()
    {
        if (!_RestoreRequested)
            return null;
        _RestoreRequested = false;
        return _Saved;
    }
}

/// <summary>Inventory state to take back.</summary>
internal sealed record InventorySnapshot(
    string DatacenterId,
    string Search,
    Entities.Services.InventoryTypes Types,
    IReadOnlySet<string> Statuses,
    IReadOnlySet<string> HaStates,
    IReadOnlySet<string> Nodes,
    IReadOnlySet<string> Tags,
    IReadOnlySet<string> Vnets,
    IReadOnlySet<string> Pools,
    IReadOnlySet<string> CollapsedNodes,
    IReadOnlySet<string> CollapsedDocker)
{
    /// <summary>Selected system families (OS filter).</summary>
    public IReadOnlySet<string> Oses { get; init; } = new HashSet<string>();
}
