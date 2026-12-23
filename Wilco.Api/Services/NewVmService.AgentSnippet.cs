using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     QEMU agent in new VMs: from a Linux cloud-init template, the agent snippet is put on the node through the SSH key,
///     then added as "cicustom: vendor=" before the first cloud-init image. A failure warns and never stops the creation.
/// </summary>
internal sealed partial class NewVmService
{
    /// <summary>"Templates: snippets storage" setting, null if it is empty or unreadable (nothing is put).</summary>
    private string? SnippetStorage() =>
        settings.GetText(ModelesSettings.SnippetsStorage).Trim() is { Length: > 0 } storage && ProxmoxValidator.StorageId(storage) is null ? storage : null;

    /// <summary>Snippet put on the VM node, then "cicustom" completed (a vendor already there is kept); warning on failure.</summary>
    private JobStep AgentSnippetStep(DatacenterRecord datacenter, string node, string name, int vmId, string storage, AppUser user) =>
        new(F(Messages.NewVm_Step_AgentSnippet, name), async (context, token) =>
        {
            try
            {
                var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.SnippetAgent, user, context.AppendOutputAsync, token, storage);
                if (!run.Success)
                {
                    context.Warn(F(Messages.NewVm_AgentSnippet_NotPlaced, run.Error ?? ""));
                    return null;
                }

                var raw = PveJson.TextMap(await clients.CreateReader(datacenter).GetAsync<JsonElement>(
                    $"nodes/{Uri.EscapeDataString(node)}/qemu/{vmId.ToString(CultureInfo.InvariantCulture)}/config", ct: token));
                if (AgentSnippetRules.Cicustom(raw.GetValueOrDefault("cicustom"), storage) is not { } cicustom)
                {
                    await context.ReportAsync(Messages.NewVm_AgentSnippet_Kept);
                    return null;
                }

                var upid = (await guests.ConfigureAsync(datacenter.Id, vmId, new Dictionary<string, string?> { ["cicustom"] = cicustom }, AuditActions.CloudInit,
                    $"cicustom={cicustom}", user, token)).Upid;
                await context.ReportAsync(F(Messages.NewVm_AgentSnippet_Done, AgentSnippetRules.Volume(storage)));
                return upid;
            }
            catch (ApiException ex)
            {
                // Datacenter not armed for the key, missing right, node unreachable: the VM is created without the agent.
                context.Warn(F(Messages.NewVm_AgentSnippet_NotPlaced, ex.Message));
                return null;
            }
        });
}
