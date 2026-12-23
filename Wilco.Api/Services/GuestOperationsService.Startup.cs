using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Constants;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>Startup order of the VM and that of the other VMs of its node (dialog of the "Autostart" card).</summary>
    Task<GuestStartupDto> GetStartupAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Writes the startup order (startup : order, up, down); all empty: the key is removed; audited.</summary>
    Task<OperationResult> SetStartupAsync(string datacenterId, int vmId, GuestStartupRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Bulk start: "all the VMs of the node" (node delay waited first) or only the chosen VMs.</summary>
internal enum StartupScope
{
    Guests,
    WholeNode
}

/// <summary>Startup order of a VM: the "startup" key of its Proxmox configuration (PUT …/config), like "Startup order" of Proxmox.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestStartupDto> GetStartupAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        // Key or role restricted to a group of objects (security): the VMs of the node outside its rights are counted, never named nor numbered.
        var read = services.GetRequiredService<IResourceScope>().Of(Capabilities.Infrastructure);
        var onNode = (await inventory.GetGuestsAsync(context.Datacenter, ct))
            .Where(g => g.Node == context.Guest.Node && !g.IsTemplate && g.VmId != vmId)
            .ToList();
        var neighbours = onNode.Where(g => read.CoversGuest(context.Datacenter.Id, g.VmId, g.Pool)).ToList();
        var current = await ReadStartupAsync(reader, context.Guest, ct);
        var items = new List<StartupSequenceItem> { new(vmId, context.Guest.Name, current.Order, current.Up) };
        var startups = await ReadStartupsAsync(reader, neighbours, ct);
        items.AddRange(neighbours.Select((g, i) => new StartupSequenceItem(g.VmId, g.Name, startups[i].Order, startups[i].Up)));

        return new GuestStartupDto
        {
            Node = context.Guest.Node, Startup = current, Ha = context.Guest.HaState is not null, Sequence = StartupRules.Sequence(items),
            HiddenGuests = onNode.Count - neighbours.Count
        };
    }

    public async Task<OperationResult> SetStartupAsync(string datacenterId, int vmId, GuestStartupRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (StartupRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var startup = new GuestStartup(request.Order, request.Up, request.Down);
        var value = StartupRules.Format(startup);
        var form = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (value.Length == 0)
            form["delete"] = "startup";
        else
            form["startup"] = value;
        return await ExecuteAsync(context, user, AuditActions.SetStartup, string.Format(CultureInfo.CurrentCulture, Messages.Task_Startup, context.Guest.Name),
            value.Length == 0 ? "startup retiré" : $"startup={value}",
            client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
    }

    /// <summary>
    ///     Plan of a bulk start: "startup" of each targeted VM (one configuration read per VM, in bounded parallel); node startup delay
    ///     for "all the VMs of the node", when they are all on this node.
    /// </summary>
    private async Task<StartupPlan<GuestTarget>> StartupPlanAsync(Data.DatacenterRecord datacenter, IReadOnlyDictionary<int, GuestSummary> guests,
        IReadOnlyList<GuestTarget> targets, bool wholeNode, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var known = targets.Select(t => guests.GetValueOrDefault(t.VmId)).OfType<GuestSummary>().ToList();
        var read = await ReadStartupsAsync(reader, known, ct);
        var startups = known.Select((g, i) => (g.VmId, read[i])).ToDictionary(x => x.VmId, x => x.Item2);
        var nodes = known.Select(g => g.Node).Distinct(StringComparer.Ordinal).ToList();
        var delay = wholeNode && nodes.Count == 1 ? await NodeDelayAsync(reader, nodes[0], ct) : 0;
        return StartupOrderRules.Start(targets, t => t.VmId, t => startups.GetValueOrDefault(t.VmId, GuestStartup.None), delay);
    }

    /// <summary>"startup" of each VM, in list order (in bounded parallel, like bulk actions).</summary>
    private Task<GuestStartup[]> ReadStartupsAsync(ProxmoxClient reader, IReadOnlyList<GuestSummary> list, CancellationToken ct) =>
        StartupOrderSteps.ReadAsync(reader, list, (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), logger, ct);

    /// <summary>"startup" of the VM; no order if its configuration is unreadable (the node list is still shown).</summary>
    private Task<GuestStartup> ReadStartupAsync(ProxmoxClient reader, GuestSummary guest, CancellationToken ct) =>
        StartupOrderSteps.ReadOneAsync(reader, guest, logger, ct);

    private Task<int> NodeDelayAsync(ProxmoxClient reader, string node, CancellationToken ct) => StartupOrderSteps.NodeDelayAsync(reader, node, logger, ct);
}
