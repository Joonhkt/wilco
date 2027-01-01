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
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"Change the CPU" of several VMs (Tools › Bulk VMs): choice of VMs, preview VM by VM, then a job with one step per VM.</summary>
public interface ICpuBulkService
{
    /// <summary>QEMU VMs of the datacenter and CPU types accepted by all its nodes.</summary>
    Task<CpuBulkContextDto> ContextAsync(string datacenterId, CancellationToken ct);

    /// <summary>What would happen for each chosen VM (nothing is written).</summary>
    Task<CpuBulkPreviewDto> PreviewAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct);

    /// <summary>Starts the job: each VM re-read and decided again at its step, written by the audited operation, rebooted if requested.</summary>
    Task<JobDto> ApplyAsync(string datacenterId, CpuBulkRequest request, AppUser user, CancellationToken ct);
}

internal sealed class CpuBulkService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IProxmoxClientFactory clients,
    ICpuTypeService cpus,
    IJobRunner jobs,
    ISettingsService settings) : ICpuBulkService
{
    private const int ReadParallelism = 8;

    public async Task<CpuBulkContextDto> ContextAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var choice = cpus.GetAsync(datacenter, ct);
        var list = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => g.Type == GuestType.Qemu)
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CpuBulkGuestDto(g.VmId, g.Name, g.Node, g.Pool, g.Tags, g.OsType, g.Status, !string.IsNullOrEmpty(g.HaState), g.IsTemplate))
            .ToList();
        return new CpuBulkContextDto(list, await choice);
    }

    public async Task<CpuBulkPreviewDto> PreviewAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await ValidateAsync(datacenter, request, ct);
        var facts = await ReadFactsAsync(datacenter, request.VmIds, ct);
        return new CpuBulkPreviewDto(facts.Select(f => CpuBulkRules.Decide(f, request).Item).ToList());
    }

    public async Task<JobDto> ApplyAsync(string datacenterId, CpuBulkRequest request, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await ValidateAsync(datacenter, request, ct);
        var facts = await ReadFactsAsync(datacenter, request.VmIds, ct);
        // VMs read on request, confirmed here: each step (CPU write, reboot) goes through the common identity gate before its action.
        var gate = await guests.ConfirmShownAsync([.. facts.Select(f => new GuestTarget { DatacenterId = datacenter.Id, VmId = f.VmId, Name = f.Name })], ct);
        List<JobStep> steps;
        string title;
        if (request.RebootOnly)
        {
            var running = facts.Where(f => f.Status == GuestStatuses.Running && !f.IsTemplate).ToList();
            title = string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_RebootTitle, running.Count);
            steps = running.Select(f => new JobStep(CpuBulkRules.StepLabel(f.Name, f.VmId), (context, token) => RebootAsync(datacenter, f, user, gate, context, token))
                { Guest = new GuestTarget { DatacenterId = datacenter.Id, VmId = f.VmId } }).ToList();
        }
        else
        {
            var launched = facts.Where(f => CpuBulkRules.Decide(f, request).Launched).ToList();
            title = string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_Title, launched.Count);
            steps = launched.Select(f => new JobStep(CpuBulkRules.StepLabel(f.Name, f.VmId), (context, token) => ChangeAsync(datacenter, f, request, user, gate, context, token))
                { Guest = new GuestTarget { DatacenterId = datacenter.Id, VmId = f.VmId } }).ToList();
        }

        if (steps.Count == 0)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        var origin = $"/tools?dc={Uri.EscapeDataString(datacenter.Id)}&tool={Uri.EscapeDataString(ToolIds.CpuBulk)}";
        return await jobs.StartAsync(ToolIds.CpuBulk, title, datacenter, user, steps, (int)settings.GetInteger(CpuBulkSettings.Parallelism), origin);
    }

    /// <summary>One VM: re-read (state, lock, config), decided again, written, then rebooted if "Restart now" asks for it.</summary>
    private async Task<string?> ChangeAsync(DatacenterRecord datacenter, CpuBulkFacts planned, CpuBulkRequest request, AppUser user, IGuestGate gate,
        JobStepContext context, CancellationToken ct)
    {
        var vmId = planned.VmId;
        var target = new GuestTarget { DatacenterId = datacenter.Id, VmId = vmId, Name = planned.Name };
        await gate.PassAsync(target, ct);
        var facts = (await ReadFactsAsync(datacenter, [vmId], ct)).SingleOrDefault()
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId));
        var decision = CpuBulkRules.Decide(facts, request);
        if (decision.Item.Outcome == CpuBulkOutcome.Refused)
            throw ApiException.Conflict(decision.Item.Reason);
        if (!decision.Launched)
        {
            await context.ReportAsync(decision.Item.Reason);
            return null;
        }

        await guests.SetCpuAsync(datacenter.Id, vmId, decision.Form, user, ct);
        // wilco write without a task: the identity baseline is taken again on the VM afterwards (digest changed), like the OS type.
        gate.Own(target, null);
        if (!decision.Reboots)
        {
            await context.ReportAsync(CpuBulkRules.DoneMessage(decision.Item));
            return null;
        }

        await gate.PassAsync(target, ct);
        return await RestartedAsync(datacenter, vmId, (await guests.PowerAsync(datacenter.Id, vmId, PowerAction.Reboot, user, ct)).Upid,
            CpuBulkRules.DoneMessage(decision.Item), context, ct);
    }

    /// <summary>"Restarted" only said once the VM is seen running again (a CPU that the node refuses only shows at its start).</summary>
    private async Task<string?> RestartedAsync(DatacenterRecord datacenter, int vmId, string? upid, string done, JobStepContext context, CancellationToken ct)
    {
        if (upid is not null)
            await context.FollowAsync(upid);
        if (await guests.EnsureRestartedAsync(datacenter.Id, vmId, upid, ct))
            await context.ReportAsync(done);
        return upid;
    }

    /// <summary>"Reboot" from the result: only a VM still running (a stopped VM is never started).</summary>
    private async Task<string?> RebootAsync(DatacenterRecord datacenter, CpuBulkFacts planned, AppUser user, IGuestGate gate, JobStepContext context,
        CancellationToken ct)
    {
        var now = (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == planned.VmId);
        if (now is not { IsRunning: true })
        {
            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_NotRunning, planned.Name));
            return null;
        }

        await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = planned.VmId, Name = planned.Name }, ct);
        return await RestartedAsync(datacenter, planned.VmId, (await guests.PowerAsync(datacenter.Id, planned.VmId, PowerAction.Reboot, user, ct)).Upid,
            planned.Ha ? Messages.CpuBulk_Done_ViaHa : Messages.CpuBulk_Done_Restarted, context, ct);
    }

    /// <summary>Request revalidated by the API: bounds, and a type accepted by all nodes (or host).</summary>
    private async Task ValidateAsync(DatacenterRecord datacenter, CpuBulkRequest request, CancellationToken ct)
    {
        if (ProxmoxValidator.CpuBulk(request) is { } error)
            throw ApiException.Validation(error);
        if (string.IsNullOrEmpty(request.CpuType) || request.RebootOnly)
            return;
        NewVmRules.CpuTypeFor(request.CpuType, await cpus.GetAsync(datacenter, ct), out var refusal);
        if (refusal is not null)
            throw ApiException.Validation(refusal);
    }

    /// <summary>Facts of the requested QEMU VMs (config re-read at the source, a few at a time), in the order of the request.</summary>
    private async Task<List<CpuBulkFacts>> ReadFactsAsync(DatacenterRecord datacenter, IReadOnlyList<int> vmIds, CancellationToken ct)
    {
        var wanted = vmIds.ToHashSet();
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var cores = (await inventory.GetNodesAsync(datacenter, ct)).ToDictionary(n => n.Name, n => n.CpuCores, StringComparer.Ordinal);
        var chosen = all.Where(g => g.Type == GuestType.Qemu && wanted.Contains(g.VmId)).ToList();
        var reader = clients.CreateReader(datacenter);
        var facts = new CpuBulkFacts?[chosen.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, chosen.Count), new ParallelOptions { MaxDegreeOfParallelism = ReadParallelism, CancellationToken = ct },
            async (i, token) =>
            {
                var g = chosen[i];
                try
                {
                    var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{new GuestContext(datacenter, g).Path}/config", ct: token));
                    facts[i] = new CpuBulkFacts(g.VmId, g.Name, g.Node, g.Status, g.IsTemplate, raw.GetValueOrDefault("lock") ?? g.Lock, !string.IsNullOrEmpty(g.HaState),
                        CpuBulkRules.CpuHotplug(raw.GetValueOrDefault("hotplug")), raw.GetValueOrDefault("cpu"), CpuBulkRules.Shape(raw), cores.GetValueOrDefault(g.Node));
                }
                catch (ApiException ex) when (!token.IsCancellationRequested)
                {
                    // Node offline or VM gone: this VM alone is refused, the others keep their preview and their step.
                    facts[i] = new CpuBulkFacts(g.VmId, g.Name, g.Node, g.Status, g.IsTemplate, g.Lock, !string.IsNullOrEmpty(g.HaState), false, null,
                        new CpuShape("", 0, 0), cores.GetValueOrDefault(g.Node), Unreadable: ex.Message);
                }
            });
        var order = vmIds.Select((id, i) => (id, i)).GroupBy(p => p.id).ToDictionary(g => g.Key, g => g.First().i);
        return facts.OfType<CpuBulkFacts>().OrderBy(f => order.GetValueOrDefault(f.VmId)).ToList();
    }
}
