namespace Wilco.Api.Tests.Services;

/// <summary>
///     Real time: what is pushed during a hub outage is lost; each page that follows the hub or rereads at intervals
///     rereads when the connection is back (<c>HubService.Reconnected</c>) and unsubscribes from it when disappearing.
/// </summary>
[TestFixture]
public sealed class RealtimeReconnectMarkupTests
{
    private static readonly string[] _Components =
    [
        "Pages/Dashboard.razor", "Shared/Components/Walls/WallBoard.razor", "Pages/Tasks/TaskList.razor", "Pages/Datacenters/DatacentersPage.razor",
        "Pages/Datacenters/DatacenterDetail.razor", "Pages/Datacenters/NodeDetail.razor", "Shared/Components/Layout/ConnectionPills.razor",
        "Shared/Components/Proxmox/TaskTray.razor"
    ];

    [Test]
    public void Component_WhenTheHubReconnects_ShouldReloadAndUnsubscribeOnDispose()
    {
        var faults = new List<string>();
        foreach (var component in _Components)
        {
            var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", component));
            foreach (var (part, why) in new[]
                     {
                         ("_Hub.Reconnected += OnReconnected;", "abonné à la reconnexion"),
                         ("_Hub.Reconnected -= OnReconnected;", "désabonné dans Dispose"),
                         ("private void OnReconnected() => _ = InvokeAsync(", "relecture sur le circuit")
                     })
            {
                if (!markup.Contains(part, StringComparison.Ordinal))
                    faults.Add($"{component} : {why}");
            }
        }

        Assert.That(faults, Is.Empty, string.Join("\n", faults));
    }
}
