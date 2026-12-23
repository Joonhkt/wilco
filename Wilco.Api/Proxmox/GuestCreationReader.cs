using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Creation date of the VM that holds a number (<see cref="GuestCreationRules" />): the most recent of "meta: ctime" (QEMU VMs), of the
///     wilco log and of the Proxmox tasks of the number, as two traces (<see cref="GuestCreation" />); no trace (old VM created outside wilco,
///     history rotated).
/// </summary>
internal static class GuestCreationReader
{
    public static async Task<GuestCreation> ReadAsync(ProxmoxClient reader, GuestContext context, IAuditRepository audit, ISettingsService settings,
        CancellationToken ct)
    {
        var guest = context.Guest;
        var id = guest.VmId.ToString(CultureInfo.InvariantCulture);
        var meta = MetaAsync();
        var node = TasksAsync($"nodes/{Uri.EscapeDataString(guest.Node)}/tasks", new Dictionary<string, string?>
        {
            ["vmid"] = id, ["typefilter"] = guest.Type == GuestType.Lxc ? "vzcreate" : "qmcreate"
        });
        // Recent cluster tasks: the deletion of the former VM of the number, done on another node.
        var cluster = TasksAsync("cluster/tasks", null);
        var journal = await audit.GetGuestBirthsAsync(context.Datacenter.Id, guest.VmId, Limit(settings), ct);
        // Certain births (log, tasks) apart from "meta: ctime": only the latter gets the margin.
        return new GuestCreation(GuestCreationRules.LifeStart(journal, guest.VmId, [.. Births(await node, id), .. Births(await cluster, id)]), await meta);

        async Task<DateTimeOffset?> MetaAsync()
        {
            if (guest.Type != GuestType.Qemu)
                return null;
            try
            {
                return GuestConfigParser.CreatedAt(PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct)));
            }
            catch (ApiException)
            {
                return null;
            }
        }

        async Task<IReadOnlyList<PveTaskListItem>> TasksAsync(string path, Dictionary<string, string?>? query)
        {
            try
            {
                return await reader.GetAsync<List<PveTaskListItem>>(path, query, ct);
            }
            catch (ApiException)
            {
                return [];
            }
        }
    }

    /// <summary>
    ///     Known creation dates of the numbers of a datacenter, for the lists of all VMs (Health, clients, Reports): wilco log and
    ///     recent cluster tasks (the configuration of each VM is not read again there); a number without a trace is not in it. A number missing
    ///     from <paramref name="living" /> (deleted VM; empty or null list: inventory not read, all alive) is dated at the birth of its last
    ///     VM (<see cref="GuestCreationRules.EndedLifeStart" />), not at its deletion: its backups remain its own.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, DateTimeOffset>> ReadAllAsync(ProxmoxClient reader, string datacenterId, IAuditRepository audit,
        ISettingsService settings, CancellationToken ct, IReadOnlyCollection<int>? living = null)
    {
        IReadOnlyList<PveTaskListItem> tasks;
        try
        {
            tasks = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        }
        catch (ApiException)
        {
            tasks = [];
        }

        var journal = await audit.GetGuestBirthsAsync(datacenterId, null, Limit(settings), ct);
        var ids = journal.Select(GuestCreatorRules.CreatedVmId).OfType<int>()
            .Concat(journal.Select(r => int.TryParse(r.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0))
            .Concat(tasks.Select(t => int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0))
            .Where(v => v > 0).Distinct();
        // Lines and tasks filed once per number: the rules only read the lines that create this number (CreatedVmId) or delete it
        // (EntityId), the rest of the log is no longer walked through for each number.
        var rowsOf = RowsByVmId(journal);
        var tasksOf = tasks.ToLookup(t => t.Id, StringComparer.Ordinal);
        var result = new Dictionary<int, DateTimeOffset>();
        foreach (var vmId in ids)
        {
            var key = vmId.ToString(CultureInfo.InvariantCulture);
            var gone = living is { Count: > 0 } && !living.Contains(vmId);
            var rows = rowsOf[vmId];
            var births = Births(tasksOf[key], key);
            if ((gone ? GuestCreationRules.EndedLifeStart(rows, vmId, births) : GuestCreationRules.LifeStart(rows, vmId, births)) is { } created)
                result[vmId] = created;
        }

        return result;
    }

    /// <summary>Log lines per VM number: those that create it (<see cref="GuestCreatorRules.CreatedVmId" />) and those it is the object of.</summary>
    internal static ILookup<int, GuestCreationRow> RowsByVmId(IEnumerable<GuestCreationRow> journal) =>
        journal.SelectMany(r => new[] { GuestCreatorRules.CreatedVmId(r) ?? 0, int.TryParse(r.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0 }
                .Where(id => id > 0).Distinct().Select(id => (Id: id, Row: r)))
            .ToLookup(x => x.Id, x => x.Row);

    /// <summary>Dated Proxmox tasks of number <paramref name="id" />, sorted by <see cref="GuestCreationRules.LifeStart" />.</summary>
    private static IEnumerable<(string? Type, string? Status, DateTimeOffset Start)> Births(IEnumerable<PveTaskListItem> tasks, string id) =>
        tasks.Where(t => t.Id == id && t.StartTime is not null).Select(t => (t.Type, t.Status, DateTimeOffset.FromUnixTimeSeconds(t.StartTime!.Value)));

    /// <summary>Births and deletions of numbers from the wilco log for a whole datacenter (database only, no Proxmox reading).</summary>
    public static Task<IReadOnlyList<GuestCreationRow>> JournalAsync(IAuditRepository audit, string datacenterId, ISettingsService settings,
        CancellationToken ct) =>
        audit.GetGuestBirthsAsync(datacenterId, null, Limit(settings), ct);

    /// <summary>Log entries read: the same limit as for finding the creator of a VM (Reports › Vulnerabilities).</summary>
    private static int Limit(ISettingsService settings) => (int)Math.Max(1, settings.GetInteger(FaillesSettings.CreatorsEntries));
}
