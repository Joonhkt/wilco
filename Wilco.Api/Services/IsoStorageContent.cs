using Entities.Models;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Content (ISOs, container templates) of the storages of a datacenter: a shared storage is read once, from the first node that
///     sees it; a local storage, on each node. An unreadable storage is skipped (noted in the log).
/// </summary>
internal static class IsoStorageContent
{
    /// <param name="reader">Datacenter reader.</param>
    /// <param name="storages">Storages to read, already filtered (active, node online, content accepted) and sorted.</param>
    /// <param name="content">Proxmox content type ("iso", "vztmpl").</param>
    /// <param name="what">What is read, for the log ("ISO", "New LXC: templates").</param>
    /// <param name="logger">Log of the calling service.</param>
    /// <param name="map">Rows returned for a storage (its nodes, the first one was read) and its volumes.</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<List<T>> ReadAsync<T>(ProxmoxClient reader, IEnumerable<StorageSummary> storages, string content, string what, ILogger logger,
        Func<IReadOnlyList<StorageSummary>, List<PveStorageContent>, IEnumerable<T>> map, CancellationToken ct)
    {
        var groups = storages.GroupBy(s => s.Shared ? s.Storage : $"{s.Node}/{s.Storage}", StringComparer.Ordinal);
        var lists = await Task.WhenAll(groups.Select(async group =>
        {
            var first = group.First();
            try
            {
                var volumes = await reader.GetAsync<List<PveStorageContent>>($"nodes/{first.Node}/storage/{Uri.EscapeDataString(first.Storage)}/content",
                    new Dictionary<string, string?> { ["content"] = content }, ct);
                return map([.. group], volumes).ToList();
            }
            catch (ApiException ex)
            {
                logger.LogInformation("{What} de {Storage} ({Node}) illisibles : {Message}", what, first.Storage, first.Node, ex.Message);
                return [];
            }
        }));
        return [.. lists.SelectMany(l => l)];
    }

    /// <summary>The volume is an ISO image (format, or stored under "iso/").</summary>
    public static bool IsIso(PveStorageContent volume) => volume.Format == "iso" || volume.VolId.Contains(":iso/", StringComparison.Ordinal);
}
