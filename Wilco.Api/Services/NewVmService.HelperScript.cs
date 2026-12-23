using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "New LXC" through a Helper-Scripts script: script of the kept catalog, modified values (name, IP of the VNet
///     from which the number comes, node, storage, size), launched as a job on the node through the maintenance SSH key ("helper-lxc" command:
///     arming veto, audit with the script version), output followed live, then the container verified.
/// </summary>
internal sealed partial class NewVmService
{
    public async Task<HelperScriptCatalogDto> GetHelperScriptsAsync(string datacenterId, CancellationToken ct)
    {
        // Known datacenter (and in scope): the catalog is the same for all.
        await inventory.GetDatacenterAsync(datacenterId, ct);
        return await helperScripts.GetAsync(ct);
    }

    public async Task<JobDto> LaunchHelperScriptAsync(string datacenterId, HelperScriptRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((ProxmoxValidator.GuestName(request.Name) ?? ProxmoxValidator.NodeName(request.Node) ?? ProxmoxValidator.StorageId(request.Storage)) is { } invalid)
            throw ApiException.Validation(invalid);
        var defaults = Defaults();
        if (request.Cores < defaults.CoresMin || request.Cores > defaults.CoresMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Cores, defaults.CoresMin, defaults.CoresMax));
        if (request.MemoryMb < NewLxcRules.MemoryStepMb || request.MemoryMb > defaults.MemoryGbMax * 1024 || request.MemoryMb % NewLxcRules.MemoryStepMb != 0)
            throw ApiException.Validation(F(Messages.HelperScript_Memory, defaults.MemoryGbMax));
        if (request.DiskGb < NewLxcRules.MinRootGb || request.DiskGb > defaults.DiskGbMax)
            throw ApiException.Validation(F(Messages.NewVm_Refusal_Disk, NewLxcRules.MinRootGb, defaults.DiskGbMax));
        var script = (await helperScripts.GetAsync(ct)).Scripts.FirstOrDefault(s => s.Slug == request.Slug)
                     ?? throw ApiException.Validation(Messages.HelperScript_NotFound);

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Root bash on the host: node maintenance (checked by the controller), and VM creation on this whole datacenter.
        if (!access.Scope(Capabilities.VmCreate).CoversDatacenter(datacenter.Id))
            throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(Capabilities.VmCreate)?.Label ?? Capabilities.VmCreate,
                F(Messages.Roles_Scope_Datacenter, datacenter.Name)));
        // Refusal without arming right at the request: no reservation or ping before.
        await clients.EnsureArmedAsync(datacenter, user, ct);
        var node = (await NodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == request.Node)
                   ?? throw ApiException.Validation(Messages.NewVm_Error_NodeNotFound);
        if (NewVmRules.NodeRefusal(node, container: true) is { } nodeRefusal)
            throw ApiException.InvalidState(nodeRefusal);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var target = Storages(storages, "rootdir").FirstOrDefault(s => s.Node == node.Name && s.Storage == request.Storage)
                     ?? throw ApiException.Validation(Messages.NewVm_Error_StorageUnavailable);
        if (NewVmRules.StorageRefusal(target, request.DiskGb) is { } storageRefusal)
            throw ApiException.InvalidState(storageRefusal);
        var templateStorage = Storages(storages, "vztmpl").FirstOrDefault(s => s.Node == node.Name)
                              ?? throw ApiException.InvalidState(F(Messages.HelperScript_NoTemplateStorage, node.Name));
        if (!await ssh.IsReadyAsync(ct))
            throw ApiException.InvalidState(Messages.NodeSsh_NoKey);
        // Never the first contact with a node: the key must have been tried there (fingerprint knowingly retained).
        await ssh.EnsureJoinedAsync(datacenter, node.Name, ct);

        var name = request.Name.Trim();
        var (vnet, vmId) = await ReserveIpAsync(datacenter, request.Vnet, request.Octet, node.Name, defaults, user, ct);
        var started = false;
        try
        {
            var (address, gateway) = NewVmRules.StaticAddress(vnet, request.Octet);
            var minutes = (int)Math.Clamp(settings.GetInteger(HelperScriptsSettings.MaxMinutes), 1, HelperScriptRules.MaxMinutesLimit);
            var argument = HelperScriptRules.Argument(new HelperScriptLaunch(script.Script, vmId, name, request.Cores, request.MemoryMb, request.DiskGb,
                               target.Storage, templateStorage.Storage, vnet.Name, address, gateway, minutes))
                           ?? throw ApiException.Validation(Messages.HelperScript_Refused);
            var steps = new List<JobStep>
            {
                new(F(Messages.HelperScript_Step_Run, script.Name, node.Name), async (context, token) =>
                {
                    NodeSshRun run;
                    try
                    {
                        run = await ssh.RunAsync(datacenter, node.Name, NodeSshCommand.HelperScript, user, context.AppendOutputAsync, token, argument);
                    }
                    finally
                    {
                        _Reserved.TryRemove((datacenter.Id, vmId), out _);
                    }

                    if (!run.Success)
                        throw ApiException.InvalidState(run.Error ?? "");
                    var version = HelperScriptRules.Version(run.Output) ?? "?";
                    logger.LogInformation("Script Helper-Scripts {Script} (version {Version}) lancé sur {Node} : conteneur {VmId}", script.Script, version, node.Name, vmId);
                    await context.ReportAsync(F(Messages.HelperScript_Done, version, script.Updated ?? "?"));
                    return null;
                }) { Guard = true, MaxDuration = TimeSpan.FromMinutes(minutes + 5) },
                new(F(Messages.HelperScript_Step_Check, vmId), token => CheckContainerAsync(datacenter, node.Name, vmId, token))
            };
            var job = await jobs.StartAsync(ToolIds.HelperScript, F(Messages.HelperScript_Job_Title, name, vmId, script.Name), datacenter, user, steps, 1,
                $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}");
            started = true;
            return job;
        }
        finally
        {
            if (!started)
                _Reserved.TryRemove((datacenter.Id, vmId), out _);
        }
    }

    /// <summary>
    ///     The container created by the script exists on the node (reading of its state); otherwise the step fails with Proxmox's reason.
    /// </summary>
    private async Task<string?> CheckContainerAsync(DatacenterRecord datacenter, string node, int vmId, CancellationToken ct)
    {
        try
        {
            await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                $"nodes/{Uri.EscapeDataString(node)}/lxc/{vmId.ToString(CultureInfo.InvariantCulture)}/status/current", ct: ct);
            return null;
        }
        catch (ApiException ex)
        {
            throw ApiException.InvalidState(F(Messages.HelperScript_NotCreated, vmId, ex.Message));
        }
    }
}
