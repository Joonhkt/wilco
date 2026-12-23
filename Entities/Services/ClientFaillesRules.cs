using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Vulnerabilities" square of a client's Summary, pure core: among the client's VMs, those at critical risk, under attack (KEV
///     list) and at end of support. The end of support is that of the inventory (<see cref="ClientVmDto.OsSupport" />), the same as in the
///     "System at end of support" alert: a single computation.
/// </summary>
public static class ClientFaillesRules
{
    /// <summary>Square of the client; null without a VM. Only the affected VMs are listed, most serious first.</summary>
    /// <param name="vms">VMs of the client that the person can see (already limited by their rights).</param>
    /// <param name="risks">Risk read by VMID (absent: VM not read yet).</param>
    /// <param name="canOpenReport">The person has Infrastructure: the Vulnerabilities report is open to them.</param>
    public static ClientFaillesDto? Build(IReadOnlyCollection<ClientVmDto> vms, IReadOnlyDictionary<int, GuestRiskDto> risks, bool canOpenReport)
    {
        ArgumentNullException.ThrowIfNull(vms);
        ArgumentNullException.ThrowIfNull(risks);
        if (vms.Count == 0)
            return null;
        var rows = vms.Select(vm =>
        {
            var risk = risks.GetValueOrDefault(vm.VmId);
            return new ClientFaillesVmDto
            {
                VmId = vm.VmId, Name = vm.Name, Os = vm.OsLabel, Risk = risk?.Risk ?? SoftwareRisk.None, Exploited = risk?.Exploited ?? false,
                OsSupport = vm.OsSupport is { State: OsSupportState.Ended } ? vm.OsSupport : null
            };
        }).ToList();
        var concerned = rows.Where(r => r.Risk == SoftwareRisk.Critical || r.Exploited || r.OsSupport is not null)
            .OrderByDescending(r => r.Exploited).ThenByDescending(r => r.Risk).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new ClientFaillesDto
        {
            Critical = rows.Count(r => r.Risk == SoftwareRisk.Critical), Exploited = rows.Count(r => r.Exploited),
            EndOfSupport = rows.Count(r => r.OsSupport is not null), Read = vms.Count(vm => risks.GetValueOrDefault(vm.VmId)?.Read == true),
            Vms = concerned, CanOpenReport = canOpenReport
        };
    }

    /// <summary>Level of the square: red if a VM is under attack, orange if one is critical or at end of support, green otherwise, gray if nothing was read.</summary>
    public static ClientCheckLevel Level(ClientFaillesDto failles)
    {
        ArgumentNullException.ThrowIfNull(failles);
        if (failles.Exploited > 0)
            return ClientCheckLevel.Critical;
        if (failles.Critical > 0 || failles.EndOfSupport > 0)
            return ClientCheckLevel.Warning;
        return failles.Read == 0 ? ClientCheckLevel.Unknown : ClientCheckLevel.Ok;
    }
}
