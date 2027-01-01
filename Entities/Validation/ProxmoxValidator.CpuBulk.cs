using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

public static partial class ProxmoxValidator
{
    /// <summary>CPU limit at most (cores, the Proxmox one).</summary>
    public const int MaxCpuLimit = 128;

    /// <summary>CPU weight at most (cgroup v2 of Proxmox 8).</summary>
    public const int MaxCpuUnits = 10000;

    /// <summary>"Change the CPU" of several VMs: first error message met, or null.</summary>
    public static string? CpuBulk(CpuBulkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.VmIds.Count == 0)
            return Messages.CpuBulk_NoVm;
        if (!request.RebootOnly && !request.AnyChange)
            return Messages.CpuBulk_NothingChosen;
        if (request.Sockets is < 1 or > 4)
            return Messages.Validation_Sockets;
        if (request.Cores is < 1 or > 256)
            return Messages.Validation_Cores;
        return CpuShare(request.CpuLimit, request.CpuUnits);
    }

    private static string? CpuShare(double? limit, int? units) =>
        limit is < 0 or > MaxCpuLimit or double.NaN ? string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_Invalid_Limit, MaxCpuLimit)
        : units is < 1 or > MaxCpuUnits ? string.Format(CultureInfo.CurrentCulture, Messages.CpuBulk_Invalid_Units, MaxCpuUnits)
        : null;
}
