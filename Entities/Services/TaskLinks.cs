using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Address of a task's log, to paste into a ticket: "/tasks?dc=…&amp;upid=…" opens the Tasks page on this log, even
///     if the task is no longer among the recent ones. Pure core, tested.
/// </summary>
public static class TaskLinks
{
    /// <summary>Path of the task log.</summary>
    public static string Href(string datacenterId, string upid) =>
        $"/tasks?dc={AppLinks.Dc(datacenterId)}&upid={Uri.EscapeDataString(upid)}";

    /// <summary>
    ///     Task taken from its UPID (PVE "UPID:node:pid:pstart:start:type:id:user:", PBS with one more field): node, type, target,
    ///     account, start; null if the UPID is unreadable.
    /// </summary>
    public static TaskDto? FromUpid(string datacenterId, string datacenterName, string? upid)
    {
        if (string.IsNullOrWhiteSpace(upid) || !upid.StartsWith("UPID:", StringComparison.Ordinal))
            return null;
        var parts = upid.Split(':');
        if (parts.Length < 8 || parts[1].Length == 0)
            return null;
        var offset = parts.Length >= 10 ? 1 : 0;
        // Time outside what DateTimeOffset holds: unreadable UPID, not an exception.
        if (!long.TryParse(parts[4 + offset], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var start) || start is < 0 or > 253402300799)
            return null;
        return new TaskDto
        {
            Upid = upid, DatacenterId = datacenterId, DatacenterName = datacenterName, Node = parts[1], Type = parts[5 + offset],
            EndpointKind = offset == 1 ? EndpointKind.Pbs : EndpointKind.Pve,
            TargetId = parts[6 + offset].Length > 0 ? parts[6 + offset] : null, ProxmoxUser = parts[7 + offset],
            StartedAt = DateTimeOffset.FromUnixTimeSeconds(start)
        };
    }
}
