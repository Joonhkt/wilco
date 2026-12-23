using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.SignalR;
using Wilco.Api.Hubs;

namespace Wilco.Api.Services;

public interface IHubNotifier
{
    Task TaskUpdatedAsync(TaskDto task);
    Task InventoryChangedAsync(string datacenterId);

    /// <summary>
    ///     "Inventory to re-read" also for these people, outside the datacenter's groups (lab: the end of the shutdown of one of their VMs, re-read
    ///     by the second reading, although they do not read the infrastructure).
    /// </summary>
    Task InventoryChangedForAsync(string datacenterId, IReadOnlyCollection<string> userIds);
    Task DatacentersChangedAsync();
    Task ArmingChangedAsync(string userId, string datacenterId);
    Task JobUpdatedAsync(JobDto job);

    /// <summary>
    ///     Health: run started, progress, end (the pages then re-read the result, filtered for each). The full state goes to the
    ///     connections that read the whole infrastructure; restricted readers of the datacenters <paramref name="datacenterIds" /> receive
    ///     a simple signal (<see cref="HealthStatusDto.Scoped" />) and re-read their filtered state.
    /// </summary>
    Task HealthUpdatedAsync(HealthStatusDto status, IReadOnlyCollection<string> datacenterIds);

    /// <summary>Connection badges to re-read: to everyone, without content (each front end re-reads what it is allowed to see).</summary>
    Task InfraStatusChangedAsync();

    /// <summary>A public setting changed: to everyone, without content (each front end re-reads the public settings).</summary>
    Task SettingsChangedAsync();

    /// <summary>
    ///     Rights changed: each connection moves to the groups of its new scope, then a signal to everyone, without content (each front end
    ///     re-reads its own, its menus and buttons follow).
    /// </summary>
    Task RightsChangedAsync();

    /// <summary>Each person's bell is to be re-read (signal without content, to everyone: each front end re-reads what it is allowed to see).</summary>
    Task NotificationsChangedAsync();
}

/// <summary>
///     SignalR emission, within the scope of each connection (see <see cref="ProxmoxHub" />); a broadcast failure must never make
///     the operation that caused it fail.
/// </summary>
internal sealed class HubNotifier(IHubContext<ProxmoxHub, IProxmoxHubClient> hub, HubPerimeters perimeters, IServiceProvider services, ILogger<HubNotifier> logger)
    : IHubNotifier
{
    public Task TaskUpdatedAsync(TaskDto task) => SafeAsync(async () =>
    {
        await hub.Clients.Groups(ProxmoxHub.InfrastructureGroup, ProxmoxHub.DatacenterGroup(task.DatacenterId)).TaskUpdated(task);
        // The person who started it follows their task, even if they only see a pool or a VM.
        if (task.RequestedById is { } owner)
            await hub.Clients.User(owner).TaskUpdated(task);
        // A finished standalone task (failure, warning) may add a line to its person's bell: re-read right away. A job step
        // raises none (the job does so at its end, JobUpdated): PopRules.
        if (task.State != TaskState.Running && PopRules.RaisesPop(task))
            await hub.Clients.All.NotificationsChanged();
    }, "TaskUpdated");

    public Task InventoryChangedAsync(string datacenterId) =>
        SafeAsync(() => hub.Clients.Groups(ProxmoxHub.InfrastructureGroup, ProxmoxHub.DatacenterGroup(datacenterId), ProxmoxHub.DatacenterSignalGroup(datacenterId))
            .InventoryChanged(datacenterId), "InventoryChanged");

    public Task InventoryChangedForAsync(string datacenterId, IReadOnlyCollection<string> userIds) =>
        userIds.Count == 0 ? Task.CompletedTask : SafeAsync(() => hub.Clients.Users(userIds).InventoryChanged(datacenterId), "InventoryChanged");

    /// <summary>Simple signal to re-read the list (without data): to all connections, each re-reads its own scope.</summary>
    public Task DatacentersChangedAsync() => SafeAsync(() => hub.Clients.All.DatacentersChanged(), "DatacentersChanged");

    public Task ArmingChangedAsync(string userId, string datacenterId) =>
        SafeAsync(() => hub.Clients.User(userId).ArmingChanged(datacenterId), "ArmingChanged");

    public Task JobUpdatedAsync(JobDto job) => SafeAsync(async () =>
    {
        await hub.Clients.Groups(ProxmoxHub.InfrastructureGroup, ProxmoxHub.DatacenterGroup(job.DatacenterId)).JobUpdated(job);
        // The person who started it (lab) follows their job, whether or not they read the infrastructure. Member node: its maintenance without
        // the VMs they do not see (their rights kept at start time); unreadable names: nothing pushed, their page re-reads the job.
        if (job.RequestedById is { } owner)
        {
            var mask = services.GetService<IMaintenanceViews>() is { } views ? await views.OwnerMaskAsync(job, CancellationToken.None) : GuestMask.None;
            if (mask is not null)
                await hub.Clients.User(owner).JobUpdated(MaintenanceProjection.Job(job, mask));
        }
        // Job finished, failed or waiting for an action: a line in its person's bell.
        if (job.State != JobState.Running)
            await hub.Clients.All.NotificationsChanged();
    }, "JobUpdated");

    public Task HealthUpdatedAsync(HealthStatusDto status, IReadOnlyCollection<string> datacenterIds) => SafeAsync(async () =>
    {
        var signal = HealthScope.Signal(status);
        // A PBS server named in the current run: it may escape a reader of the whole infrastructure, who then re-reads their state.
        var full = status.Current?.Targets?.Any(t => t.Kind == HealthSectionKind.Pbs) == true ? signal : status;
        await hub.Clients.Group(ProxmoxHub.InfrastructureGroup).HealthUpdated(full);
        if (datacenterIds.Count > 0)
            await hub.Clients.Groups(datacenterIds.Select(ProxmoxHub.DatacenterGroup).ToList()).HealthUpdated(signal);
    }, "HealthUpdated");

    public Task InfraStatusChangedAsync() => SafeAsync(async () =>
    {
        await hub.Clients.All.InfraStatusChanged();
        // Node or infrastructure unreachable or back: "Nodes" family of the bell.
        await hub.Clients.All.NotificationsChanged();
    }, "InfraStatusChanged");

    public Task NotificationsChangedAsync() => SafeAsync(() => hub.Clients.All.NotificationsChanged(), "NotificationsChanged");

    public Task SettingsChangedAsync() => SafeAsync(() => hub.Clients.All.SettingsChanged(), "SettingsChanged");

    /// <summary>Groups of each connection recomputed first: the front end that re-reads its rights already gets those of its new scope.</summary>
    public async Task RightsChangedAsync()
    {
        await perimeters.RefreshAsync();
        // Live: each subscription outside the new rights drops right away (resolved here: live itself depends on the hub).
        await services.GetRequiredService<ILiveFeed>().RevalidateAsync();
        await SafeAsync(async () =>
        {
            await hub.Clients.All.RightsChanged();
            // Bell families opened or closed by the new rights, revocation requests.
            await hub.Clients.All.NotificationsChanged();
        }, "RightsChanged");
    }

    private async Task SafeAsync(Func<Task> send, string method)
    {
        try
        {
            await send();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Diffusion SignalR {Method} impossible", method);
        }
    }
}
