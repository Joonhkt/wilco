using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Hubs;

/// <summary>Methods pushed to the front ends (names shared in Entities.Constants.HubMethods).</summary>
public interface IProxmoxHubClient
{
    Task TaskUpdated(TaskDto task);
    Task InventoryChanged(string datacenterId);
    Task DatacentersChanged();
    Task ArmingChanged(string datacenterId);
    Task JobUpdated(JobDto job);
    Task HealthUpdated(HealthStatusDto status);


    /// <summary>The connection state of an infrastructure has changed: the front end re-reads its status dots (<c>GET /api/connectivity</c>).</summary>
    Task InfraStatusChanged();

    /// <summary>A public setting has changed: the front end re-reads its settings when next needed.</summary>
    Task SettingsChanged();

    /// <summary>A bell entry may have changed: the front end re-reads its bell (<c>GET /api/bell</c>).</summary>
    Task NotificationsChanged();

    /// <summary>Rights have changed: the front end re-reads its own (<c>GET /api/me/access</c>).</summary>
    Task RightsChanged();

    /// <summary>Live reading of a datacenter, reduced to what the page is looking at and is allowed to see (<see cref="ILiveFeed" />).</summary>
    Task LiveSample(LiveSampleDto sample);
}

/// <summary>
///     Real-time hub, the only connection of a browser tab: Proxmox task tracking, inventory invalidation and live readings.
///     Only callable methods: subscribing to the live feed and unsubscribing, read-only (neither Proxmox nor the database); every action goes
///     through the REST API (audited, locked). Each connection receives only its scope
///     (rights computed at connection): everything, whole datacenters, or only the reload signal of a datacenter of which it sees
///     a pool or VMs; its own tasks and jobs always reach it. Rights changed: its groups follow (HubPerimeters).
///     Live feed: a page subscribes to what it displays (datacenter, node, VM) and unsubscribes on leaving it; nothing is read from Proxmox
///     for what nobody is looking at (<see cref="ILiveFeed" />), rights rechecked on each subscription and when they change.
/// </summary>
[Authorize]
public sealed class ProxmoxHub(HubPerimeters perimeters, ILiveFeed feed, ILogger<ProxmoxHub> logger, ConnexionsActives? connexions = null) : Hub<IProxmoxHubClient>
{
    /// <summary>Connections that read the whole infrastructure: recipients of all tasks, of the inventory and of jobs.</summary>
    public const string InfrastructureGroup = "infra";

    /// <summary>Connections that read this datacenter in full: its tasks, its jobs, its inventory.</summary>
    public static string DatacenterGroup(string datacenterId) => "infra:" + datacenterId;

    /// <summary>Connections that only see a pool or VMs of this datacenter: only the "inventory to re-read" signal.</summary>
    public static string DatacenterSignalGroup(string datacenterId) => "infra-vm:" + datacenterId;

    public override async Task OnConnectedAsync()
    {
        // Copy of the items of the connection request (long polling): a missing key throws there, hence TryGetValue.
        var items = Context.GetHttpContext()?.Items;
        var access = items?.TryGetValue(WilcoClaimsTransformation.AccessItem, out var found) == true ? found as EffectiveAccessDto : null;
        var everything = access is null && UserRoles.ReadInventory.Split(',').Any(role => Context.User?.IsInRole(role) == true);
        IReadOnlyList<string> groups = access is null ? everything ? [InfrastructureGroup] : [] : GroupsOf(access);
        foreach (var group in groups)
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        // Rights computed from the database (outside "view as"): tracked, to change groups as soon as they change (HubPerimeters);
        // those of a person being viewed ("view as") are kept as is.
        var inputs = access is not null && items!.TryGetValue(WilcoClaimsTransformation.AccessInputsItem, out var read) && read is AccessInputs i
                     && !items.ContainsKey(WilcoClaimsTransformation.ViewAsItem)
            ? i
            : null;
        if (inputs is not null)
            perimeters.Track(Context.ConnectionId, inputs, groups);
        feed.Connect(Context.ConnectionId, new LiveViewer(access, everything, inputs));
        connexions?.Ajouter(Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    /// <summary>Groups of a connection according to its rights: the whole infrastructure, whole datacenters or only their signal.</summary>
    internal static IReadOnlyList<string> GroupsOf(EffectiveAccessDto access)
    {
        var read = AccessScope.Of(access.Grants, Capabilities.Infrastructure);
        if (read.IsEverything)
            return [InfrastructureGroup];
        var whole = read.WholeDatacenters;
        return [.. whole.Select(DatacenterGroup), .. read.Datacenters.Except(whole, StringComparer.Ordinal).Select(DatacenterSignalGroup)];
    }

    [HubMethodName(HubMethods.LiveSubscribe)]
    public Task<LiveSubscribeResult> SubscribeAsync(IReadOnlyList<LiveTarget> targets) =>
        feed.SubscribeAsync(Context.ConnectionId, targets ?? [], Context.ConnectionAborted);

    [HubMethodName(HubMethods.LiveUnsubscribe)]
    public Task UnsubscribeAsync(IReadOnlyList<LiveTarget> targets)
    {
        feed.Unsubscribe(Context.ConnectionId, targets ?? []);
        return Task.CompletedTask;
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        perimeters.Forget(Context.ConnectionId);
        feed.Forget(Context.ConnectionId);
        connexions?.Retirer(Context.ConnectionId);
        logger.LogDebug("Client SignalR deconnecte : {ConnectionId}, raison : {Reason}", Context.ConnectionId, exception?.Message ?? "normale");
        await base.OnDisconnectedAsync(exception);
    }
}
