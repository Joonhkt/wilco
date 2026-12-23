using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>CPU type of the VM and the best one common to the datacenter hosts if it is better (hint on the page).</summary>
    Task<GuestCpuTypeDto> GetCpuTypeAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Changes the CPU type ("Change" on the page): one of those that work on all hosts, or "host"; its other options
    ///     (flags…) kept; applied at the next cold start; audited.
    /// </summary>
    Task<OperationResult> SetCpuTypeAsync(string datacenterId, int vmId, string cpuType, AppUser user, CancellationToken ct);

    /// <summary>
    ///     CPU of a VM written by "Change the CPU" of several VMs: only cpu, sockets, cores, active vCPUs, limit and weight (or the
    ///     removal of "vcpus"); Proxmox hot-plugs what can be, the rest waits for the next reboot; audited.
    /// </summary>
    Task<OperationResult> SetCpuAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string> form, AppUser user, CancellationToken ct);
}

/// <summary>CPU type of a VM: the "cpu" key of its Proxmox configuration (PUT …/config).</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestCpuTypeDto> GetCpuTypeAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.CpuType_ContainerHasNone);
        var choiceTask = cpus.GetAsync(context.Datacenter, ct);
        var raw = await clients.RawConfigAsync(context, ct);
        var current = CpuTypeRules.TypeOf(raw.GetValueOrDefault("cpu"));
        var choice = await choiceTask;
        // For someone who does not read the whole datacenter, neither the host count nor any node other than theirs and that of their VM.
        var read = services.GetRequiredService<IAccessContext>().Scope(Capabilities.Infrastructure);
        if (!read.CoversDatacenter(datacenterId))
            choice = ResourceScopeRules.CpuChoice(choice, n => n == context.Guest.Node || read.CoversNode(datacenterId, n));
        return new GuestCpuTypeDto(current, CpuTypeRules.Better(current, choice.Best), choice.Hosts, choice);
    }

    public async Task<OperationResult> SetCpuTypeAsync(string datacenterId, int vmId, string cpuType, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.CpuType_ContainerHasNone);
        var type = NewVmRules.CpuTypeFor(cpuType, await cpus.GetAsync(context.Datacenter, ct), out var refusal);
        if (refusal is not null || string.IsNullOrWhiteSpace(cpuType))
            throw ApiException.Validation(refusal ?? Messages.Validation_NothingToChange);
        var raw = await clients.RawConfigAsync(context, ct);
        var current = raw.GetValueOrDefault("cpu");
        var before = CpuTypeRules.TypeOf(current);
        if (before == type)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        var value = CpuTypeRules.WithType(current, type);
        return await ExecuteAsync(context, user, AuditActions.SetCpuType,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_CpuType, context.Guest.Name, before, type), $"cpu={value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["cpu"] = value }, ct), ct: ct);
    }

    private static readonly HashSet<string> _CpuKeys = new(["cpu", "sockets", "cores", "vcpus", "cpulimit", "cpuunits"], StringComparer.Ordinal);

    public async Task<OperationResult> SetCpuAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string> form, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(form);
        // Allowed keys only: this entry never writes anything but the CPU.
        if (form.Count == 0 || form.Any(p => !(_CpuKeys.Contains(p.Key) || p is { Key: "delete", Value: "vcpus" })))
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.CpuType_ContainerHasNone);
        var detail = CpuBulkRules.Detail(form);
        return await ExecuteAsync(context, user, AuditActions.SetCpu, string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_Task, context.Guest.Name, detail), detail,
            client => client.PutAsync($"{context.Path}/config", form.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal), ct), ct: ct);
    }
}
