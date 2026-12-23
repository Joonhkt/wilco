using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Updates of a PBS server (pure core, tested): GET /nodes/localhost/apt/update (same format as Proxmox VE), the version (GET
///     /version) and the running kernel (GET /nodes/localhost/status, "kversion").
/// </summary>
internal static class PbsUpdates
{
    /// <param name="server">PBS server.</param>
    /// <param name="version">PBS version, null if unreadable.</param>
    /// <param name="packages">Pending packages, null if they could not be read (<paramref name="error" /> says why).</param>
    /// <param name="error">Reason for an unreadable list.</param>
    /// <param name="runningKernel">Running kernel, null if the server status is refused.</param>
    public static PbsUpdatesDto From(DatacenterRef server, string? version, IReadOnlyList<PveAptPackage>? packages, string? error, string? runningKernel)
    {
        var list = (packages ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Package)).OrderBy(p => p.Package, StringComparer.Ordinal).ToList();
        return new PbsUpdatesDto
        {
            Server = server,
            Version = string.IsNullOrWhiteSpace(version) ? null : version,
            RunningKernel = string.IsNullOrWhiteSpace(runningKernel) ? null : runningKernel,
            Packages = list.Select(p => new PackageUpdateDto { Package = p.Package, OldVersion = p.OldVersion, Version = p.Version, Title = p.Title,
                Security = UpdateTriage.IsSecurityOrigin(p.Origin) }).ToList(),
            KernelUpdatePending = list.Any(p => UpdatesAnalyzer.IsKernel(p.Package)),
            Error = packages is null ? error : null
        };
    }

    /// <summary>Running kernel ("6.14.8-2-pve"): current-kernel.release, otherwise the 2nd word of kversion; null if the status is unreadable.</summary>
    public static string? RunningKernel(PbsNodeStatus? status) =>
        status?.CurrentKernel?.Release is { Length: > 0 } release
            ? release
            : status?.Kversion?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
}
