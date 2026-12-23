using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Browser of host folders, for the fleecing of a scheduled backup.</summary>
public interface IFleecingService
{
    /// <summary>
    ///     A folder of a host, read read-only through the node SSH key ("dirs", neither arming nor audit): exists or not, free space,
    ///     disk, subfolders; read impossible: the reason in <see cref="HostFoldersDto.Error" />.
    /// </summary>
    Task<HostFoldersDto> FoldersAsync(string datacenterId, string node, string? path, AppUser user, CancellationToken ct);
}

/// <summary>
///     Read of a host's folders through the node SSH key: never the first contact with a node (the key must have been tried there),
///     never a write; the chosen folder is created by Proxmox with the storage (ClusterConfigService).
/// </summary>
internal sealed class FleecingService(IInventoryService inventory, NodeSshService ssh, ISettingsService settings) : IFleecingService
{
    public async Task<HostFoldersDto> FoldersAsync(string datacenterId, string node, string? path, AppUser user, CancellationToken ct)
    {
        if (NodeSshRules.DirsArgument(string.IsNullOrWhiteSpace(path) ? FleecingRules.DefaultPath : path) is not { } argument)
            throw ApiException.Validation(Messages.Validation_FleecingPath);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (!(await inventory.GetNodesAsync(datacenter, ct)).Any(n => string.Equals(n.Name, node, StringComparison.Ordinal)))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        try
        {
            await ssh.EnsureJoinedAsync(datacenter, node, ct);
        }
        catch (ApiException ex)
        {
            return new HostFoldersDto { Node = node, Path = argument, Error = ex.Message };
        }

        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.Dirs, user, _ => Task.CompletedTask, ct, argument);
        if (!run.Success)
            return new HostFoldersDto { Node = node, Path = argument, Error = run.Error ?? run.Tail };
        var minFree = Math.Max(0, settings.GetInteger(PlanificateurSettings.FleecingMinFreeGb)) << 30;
        return FleecingRules.Parse(node, argument, run.Output, minFree);
    }
}
