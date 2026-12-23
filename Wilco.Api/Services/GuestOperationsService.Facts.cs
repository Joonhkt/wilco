using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     Facts of the MCP page of a VM: raw configuration, HA resource and affinity rules that reference it. Read-only; an unreadable HA
    ///     or rules are reported as such, never "none".
    /// </summary>
    Task<GuestSheetFacts> GetSheetFactsAsync(string datacenterId, int vmId, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<GuestSheetFacts> GetSheetFactsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var configTask = reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        var resourcesTask = ReadListAsync<PveHaResource>(reader, "cluster/ha/resources", ct);
        var rulesTask = ReadListAsync<PveHaRule>(reader, "cluster/ha/rules", ct);
        var raw = PveJson.TextMap(await configTask);
        var sid = HaSid(context);
        var resources = await resourcesTask;
        var rules = await rulesTask;
        var resource = resources?.FirstOrDefault(r => r.Sid == sid);
        return new GuestSheetFacts(context.Guest.Type == GuestType.Lxc, sid, raw,
            resource is null ? null : new GuestHaFact(resource.State, resource.Group, resource.MaxRestart, resource.MaxRelocate), resources is not null,
            rules?.Select(r => new GuestHaRuleFact(r.Rule, r.Type, r.Resources, r.Nodes, r.Strict, r.Disabled == 1, r.Affinity)).ToList());
    }

    /// <summary>Cluster list; null if Proxmox does not give it (rights, or rules absent before PVE 9).</summary>
    private async Task<List<T>?> ReadListAsync<T>(ProxmoxClient reader, string path, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<List<T>>(path, ct: ct);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("{Path} illisible : {Message}", path, ex.Message);
            return null;
        }
    }
}
