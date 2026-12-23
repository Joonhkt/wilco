using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Auth;

/// <summary>
///     Resources a person can use (object groups): storages, networks, ISOs, templates and destination pool, checked again when
///     sending a creation, a clone, a restore, a disk, a network card or a mounted ISO (rules:
///     <see cref="ResourceScopeRules" />). The whole datacenter (or "all") restricts nothing; outside a request (job, background process): nothing
///     either. A refusal answers 403 with the resource named and leaves an "access denied" trace.
/// </summary>
public interface IResourceScope
{
    /// <summary>Scope of the function for the caller (to filter a list of choices).</summary>
    AccessScope Of(string function);

    /// <summary>Allowed storage; null: that of the source, allowed only to whoever covers all the storages of the datacenter.</summary>
    Task EnsureStorageAsync(string function, string datacenterId, string? storage, CancellationToken ct);

    /// <summary>Bridge or VNet of a network card (and its VLAN) allowed.</summary>
    Task EnsureNetworkAsync(string function, string datacenterId, string bridge, int? vlan, CancellationToken ct);

    /// <summary>ISO (volid) permise.</summary>
    Task EnsureIsoAsync(string function, string datacenterId, string volumeId, CancellationToken ct);

    /// <summary>Allowed template (itself a member, or its pool).</summary>
    Task EnsureTemplateAsync(string function, string datacenterId, int vmId, string name, string? pool, CancellationToken ct);

    /// <summary>Allowed destination node (creation, clone): with no member node in their groups, any node; otherwise their member nodes.</summary>
    Task EnsureNodeAsync(string function, string datacenterId, string node, CancellationToken ct);

    /// <summary>Networks (VNets, bridges) of the list that their groups allow: the choices of a network card reduced to what sending would accept.</summary>
    Task<IReadOnlyList<NetworkChoiceDto>> NetworksAsync(string function, string datacenterId, IEnumerable<NetworkChoiceDto> choices, CancellationToken ct);

    /// <summary>Destination pool of a created VM: mandatory and theirs without the whole datacenter.</summary>
    Task EnsurePoolAsync(string function, string datacenterId, string? pool, CancellationToken ct);

    /// <summary>
    ///     PCI or USB mapping passed to a VM: without the whole datacenter, the mapping right ("Node maintenance") on the VM's node
    ///     (<see cref="ResourceScopeRules.CoversMapping" />).
    /// </summary>
    Task EnsureMappingAsync(string function, string datacenterId, int vmId, string mapping, CancellationToken ct);
}

internal sealed class ResourceScope(
    IAccessContext access,
    IInventoryService inventory,
    INetworkService network,
    IAuditService audit,
    ICurrentUserAccessor users,
    IHttpContextAccessor http) : IResourceScope
{
    public AccessScope Of(string function) => access.Scope(function);

    public Task EnsureStorageAsync(string function, string datacenterId, string? storage, CancellationToken ct)
    {
        var scope = Of(function);
        if (ResourceScopeRules.CoversStorage(scope, datacenterId, storage))
            return Task.CompletedTask;
        return RefuseAsync(function, string.IsNullOrWhiteSpace(storage)
            ? Messages.ResourceScope_StorageRequired
            : F(Messages.ResourceScope_StorageRefused, storage.Trim()));
    }

    public async Task EnsureNetworkAsync(string function, string datacenterId, string bridge, int? vlan, CancellationToken ct)
    {
        var scope = Of(function);
        if (!ResourceScopeRules.Restricted(scope, datacenterId))
            return;
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        if (!ResourceScopeRules.CoversBridge(scope, datacenterId, bridge, vlan, facts.Vnets))
            await RefuseAsync(function, F(Messages.ResourceScope_NetworkRefused, vlan is { } tag ? $"{bridge.Trim()}.{tag}" : bridge.Trim()));
    }

    public Task EnsureIsoAsync(string function, string datacenterId, string volumeId, CancellationToken ct) =>
        Of(function).CoversIso(datacenterId, volumeId.Trim())
            ? Task.CompletedTask
            : RefuseAsync(function, F(Messages.ResourceScope_IsoRefused, IsoName(volumeId)));

    public Task EnsureTemplateAsync(string function, string datacenterId, int vmId, string name, string? pool, CancellationToken ct) =>
        Of(function).CoversTemplate(datacenterId, vmId, pool)
            ? Task.CompletedTask
            : RefuseAsync(function, F(Messages.ResourceScope_TemplateRefused, name));

    public Task EnsureNodeAsync(string function, string datacenterId, string node, CancellationToken ct) =>
        ResourceScopeRules.NodeAllowed(Of(function), Of(Capabilities.Infrastructure), datacenterId, node.Trim())
            ? Task.CompletedTask
            // A node they do not see is never named (foreign = non-existent); the audit trace names it.
            : RefuseAsync(function, F(Messages.ResourceScope_NodeRefused, Of(Capabilities.Infrastructure).CoversNode(datacenterId, node.Trim())
                ? node.Trim()
                : Messages.Maintenance_Hidden_Node), F(Messages.ResourceScope_NodeRefused, node.Trim()));

    public async Task<IReadOnlyList<NetworkChoiceDto>> NetworksAsync(string function, string datacenterId, IEnumerable<NetworkChoiceDto> choices,
        CancellationToken ct)
    {
        var scope = Of(function);
        if (!ResourceScopeRules.Restricted(scope, datacenterId))
            return [.. choices];
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var facts = await network.GetSureFactsAsync(datacenter, ct);
        return ResourceScopeRules.Networks(choices, scope, datacenterId, facts.Vnets);
    }

    public Task EnsurePoolAsync(string function, string datacenterId, string? pool, CancellationToken ct) =>
        ResourceScopeRules.PoolRefusal(Of(function), datacenterId, pool) is { } refusal ? RefuseAsync(function, refusal) : Task.CompletedTask;

    public async Task EnsureMappingAsync(string function, string datacenterId, int vmId, string mapping, CancellationToken ct)
    {
        var scope = Of(function);
        if (!ResourceScopeRules.Restricted(scope, datacenterId))
            return;
        var guest = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (!ResourceScopeRules.CoversMapping(scope, Of(Capabilities.NodesMaintenance), datacenterId, guest.Guest.Node))
            await RefuseAsync(function, F(Messages.ResourceScope_MappingRefused, mapping.Trim()));
    }

    /// <summary>"cephfs:iso/debian-13.iso" → "debian-13.iso".</summary>
    private static string IsoName(string volumeId) => volumeId.Trim().Split('/', ':').Last();

    /// <summary>Refusal recorded as an access denied (same line as <see cref="FunctionGuard" />), then 403 with the resource named.</summary>
    private async Task RefuseAsync(string function, string reason, string? audited = null)
    {
        var label = FunctionCatalog.Find(function)?.Label ?? function;
        var target = http.HttpContext?.Request is { } request ? $"{request.Method} {request.Path}" : label;
        await audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Security, target,
            new AuditContext { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_ResourceRefused), label, audited ?? reason) });
        throw ApiException.Forbidden(reason);
    }
}
