using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     "Reduce RAM" of a node (read only): its running VMs and containers, their RAM used over 30 days (rrddata "month",
    ///     maximum per point) and the proposed RAM (peak + configured margin), with no proposal for lack of days of measurements.
    /// </summary>
    Task<RamReductionDto> GetRamReductionAsync(string datacenterId, string node, IReadOnlyCollection<int>? only, CancellationToken ct);

    /// <summary>
    ///     RAM reduced on several VMs: each by <see cref="UpdateConfigAsync" /> (veto, audit no. 51), refused if it is not a
    ///     reduction or if it goes below the used RAM; a refused VM does not stop the others. A VM on which the RAM only counts
    ///     at restart is restarted if <see cref="BulkMemoryRequest.RestartNow" />.
    /// </summary>
    Task<BulkPowerResult> BulkReduceMemoryAsync(BulkMemoryRequest request, AppUser user, CancellationToken ct);

    /// <summary>VMs that read and write the most on a node, over the last hour (read only).</summary>
    Task<NodeIoLoadDto> GetNodeIoLoadAsync(string datacenterId, string node, IReadOnlyCollection<int>? only, CancellationToken ct);

    /// <summary>Running machines of a node (never a template), so that the caller removes those it has no right to configure before the reading.</summary>
    Task<IReadOnlyList<GuestTarget>> RunningTargetsAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>I/O caps of each disk of a VM, with the proposal at a share of the average rate of the hour (read only).</summary>
    Task<GuestIoLimitsDto> GetIoLimitsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Sets or removes the I/O caps of disks of a VM, live, in a single configuration write (veto, audit no. 84).
    ///     A container is refused (Proxmox does not cap its I/O).
    /// </summary>
    Task<OperationResult> SetIoLimitsAsync(string datacenterId, int vmId, GuestIoLimitsRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Health actions on a VM: RAM reduced from the month's measurement and I/O caps of a disk.</summary>
internal sealed partial class GuestOperationsService
{
    private const int RamWindowDays = 30;
    private const int IoWindowPoints = 60;

    public async Task<RamReductionDto> GetRamReductionAsync(string datacenterId, string node, IReadOnlyCollection<int>? only, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var nodeSummary = (await inventory.GetNodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == node)
                          ?? throw ApiException.NotFound(Messages.NewVm_Error_NodeNotFound);
        var running = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node && g.IsRunning && !g.IsTemplate && g.MemTotal > 0).ToList();
        var margin = (int)settings.GetInteger(HealthSettings.RamReduceMarginPercent);
        var minDays = (int)settings.GetInteger(HealthSettings.RamReduceMinDays);
        var now = time.GetUtcNow();
        var shown = running.Where(g => only is null || only.Contains(g.VmId)).OrderByDescending(g => g.MemTotal).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
        // Proxmox history kept by number: bounded at the creation of the current VM (wilco log, cluster tasks), like its backups.
        var created = await GuestCreationReader.ReadAllAsync(clients.CreateReader(datacenter), datacenter.Id, auditLog, settings, ct);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var rows = await Task.WhenAll(shown.Select(async guest =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var points = await ReadRrdMaxAsync(datacenter, guest, ct);
                var reading = RamReductionRules.Read(points.Select(p => (DateTimeOffset.FromUnixTimeSeconds(p.Time), RamReductionRules.Used(p.Mem, p.MaxMem))), now,
                    RamWindowDays, created.TryGetValue(guest.VmId, out var since) ? since : null);
                return RamReductionRules.Row(guest, reading, margin, minDays);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("RAM réduite : historique de la machine {VmId} non lu : {Message}", guest.VmId, ex.Message);
                return RamReductionRules.Row(guest, new RamReductionRules.Reading(null, null, 0, []), margin, minDays);
            }
            finally
            {
                gate.Release();
            }
        }));
        return new RamReductionDto
        {
            Node = node, AssignedBytes = (only is null ? running : shown).Sum(g => g.MemTotal), PhysicalBytes = nodeSummary.MemTotal, MarginPercent = margin, MinDays = minDays, Rows = rows
        };
    }

    /// <summary>"month" history of a machine, at the maximum of each point (the real peak, not the average).</summary>
    private async Task<List<PveRrdPoint>> ReadRrdMaxAsync(Data.DatacenterRecord datacenter, GuestSummary guest, CancellationToken ct) =>
        await clients.CreateReader(datacenter).GetAsync<List<PveRrdPoint>>($"{new GuestContext(datacenter, guest).Path}/rrddata",
            new Dictionary<string, string?> { ["timeframe"] = "month", ["cf"] = "MAX" }, ct);

    public Task<BulkPowerResult> BulkReduceMemoryAsync(BulkMemoryRequest request, AppUser user, CancellationToken ct)
    {
        var wanted = request.Items.GroupBy(i => (i.DatacenterId, i.VmId)).ToDictionary(g => g.Key, g => g.First().MemoryMb);
        var targets = request.Items.Select(i => new GuestTarget { DatacenterId = i.DatacenterId, VmId = i.VmId, Name = i.Name }).DistinctBy(t => (t.DatacenterId, t.VmId)).ToList();
        if (request.RestartNow)
            RequireShown(targets);
        return RunBulkAsync(targets, async (target, token) =>
        {
            var memoryMb = wanted[(target.DatacenterId, target.VmId)];
            var context = await inventory.FindFreshGuestAsync(target.DatacenterId, target.VmId, token);
            var guest = context.Guest;
            if (!RamReductionRules.IsReduction(memoryMb, guest.MemTotal, guest.IsRunning ? guest.MemUsed : 0))
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.RamReduce_NotReduction, guest.Name,
                    DisplayFormat.Bytes(guest.MemTotal), DisplayFormat.Bytes(guest.MemUsed)));
            var result = await UpdateConfigAsync(target.DatacenterId, target.VmId, new GuestConfigUpdateRequest { MemoryMb = memoryMb }, user, token);
            // The RAM of a VM only changes at restart (a container takes it live): "Restart now" does it, under the veto and audit of the restart.
            return request.RestartNow && guest is { IsRunning: true, Type: GuestType.Qemu }
                ? await PowerAsync(target.DatacenterId, target.VmId, PowerAction.Reboot, user, token)
                : result;
        }, ct, launch: (user, count => string.Format(CultureInfo.CurrentCulture, Messages.Job_BulkRam_Title, count)));
    }

    public async Task<IReadOnlyList<GuestTarget>> RunningTargetsAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return [.. (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node && g.IsRunning && !g.IsTemplate)
            .Select(g => new GuestTarget { DatacenterId = datacenterId, VmId = g.VmId })];
    }

    public async Task<NodeIoLoadDto> GetNodeIoLoadAsync(string datacenterId, string node, IReadOnlyCollection<int>? only, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var running = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Node == node && g.IsRunning && !g.IsTemplate && (only is null || only.Contains(g.VmId))).ToList();
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var loads = await Task.WhenAll(running.Select(async guest =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var (read, write) = await AverageDiskRatesAsync(datacenterId, guest.VmId, ct);
                return (Guest: guest, Read: read, Write: write);
            }
            catch (ApiException)
            {
                return (Guest: guest, Read: 0L, Write: 0L);
            }
            finally
            {
                gate.Release();
            }
        }));
        var total = loads.Sum(l => l.Read + l.Write);
        return new NodeIoLoadDto
        {
            Node = node,
            Items =
            [
                .. loads.Where(l => l.Read + l.Write > 0).OrderByDescending(l => l.Read + l.Write).ThenBy(l => l.Guest.VmId).Take(5).Select(l => new IoLoadItemDto
                {
                    VmId = l.Guest.VmId, Name = l.Guest.Name, IsContainer = l.Guest.Type == GuestType.Lxc, ReadBps = l.Read, WriteBps = l.Write,
                    SharePercent = (int)Math.Round((l.Read + l.Write) * 100.0 / total, MidpointRounding.AwayFromZero)
                })
            ]
        };
    }

    /// <summary>Average read and write rate (bytes per second) over the last hour, from the "hour" history.</summary>
    private async Task<(long Read, long Write)> AverageDiskRatesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var points = (await GetRrdAsync(datacenterId, vmId, "hour", ct)).TakeLast(IoWindowPoints).ToList();
        var reads = points.Where(p => p.DiskRead is not null).Select(p => p.DiskRead!.Value).ToList();
        var writes = points.Where(p => p.DiskWrite is not null).Select(p => p.DiskWrite!.Value).ToList();
        return (reads.Count == 0 ? 0 : (long)reads.Average(), writes.Count == 0 ? 0 : (long)writes.Average());
    }

    public async Task<GuestIoLimitsDto> GetIoLimitsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        if (guest.Type == GuestType.Lxc)
            return new GuestIoLimitsDto { VmId = vmId, Name = guest.Name, IsContainer = true };
        var raw = await clients.RawConfigAsync(context, ct);
        var (read, write) = guest.IsRunning ? await AverageDiskRatesAsync(datacenterId, vmId, ct) : (0L, 0L);
        var percent = (int)settings.GetInteger(HealthSettings.IoCapPercent);
        var proposed = DiskIoLimitRules.Propose(read, write, percent);
        return new GuestIoLimitsDto
        {
            VmId = vmId, Name = guest.Name, AverageReadBps = read, AverageWriteBps = write, ProposedPercent = percent,
            Disks =
            [
                .. GuestConfigParser.Parse(guest.Type, raw).Disks.Where(DiskIoLimitRules.IsEligible).Select(d => new GuestIoDiskDto
                {
                    Key = d.Key, Storage = d.Storage, Size = d.Size, Current = DiskIoLimitRules.Parse(raw.GetValueOrDefault(d.Key)), Proposed = proposed
                })
            ]
        };
    }

    public async Task<OperationResult> SetIoLimitsAsync(string datacenterId, int vmId, GuestIoLimitsRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Disks.Count == 0)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        foreach (var limit in request.Disks)
        {
            if (DiskIoLimitRules.Invalid(limit.Limits) is { } invalid)
                throw ApiException.Validation(invalid == "mbps"
                    ? string.Format(CultureInfo.CurrentCulture, Messages.IoLimit_Mbps, DiskIoLimitRules.MaxMbps)
                    : string.Format(CultureInfo.CurrentCulture, Messages.IoLimit_Iops, DiskIoLimitRules.MinIops, DiskIoLimitRules.MaxIops));
        }

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.Validation(Messages.IoLimit_Container);
        var raw = await clients.RawConfigAsync(context, ct);
        var disks = GuestConfigParser.Parse(context.Guest.Type, raw).Disks.Where(DiskIoLimitRules.IsEligible).ToDictionary(d => d.Key, StringComparer.Ordinal);
        var form = new Dictionary<string, string?>(StringComparer.Ordinal);
        var changes = new List<string>();
        foreach (var limit in request.Disks.DistinctBy(l => l.Disk, StringComparer.Ordinal))
        {
            if (!disks.ContainsKey(limit.Disk) || raw.GetValueOrDefault(limit.Disk) is not { } line)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.IoLimit_UnknownDisk, limit.Disk));
            if (DiskIoLimitRules.Parse(line) == limit.Limits)
                continue;
            form[limit.Disk] = DiskIoLimitRules.WithLimits(line, limit.Limits);
            changes.Add(limit.Limits.HasAny
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{limit.Disk}: mbps {limit.Limits.MbpsRead?.ToString(CultureInfo.InvariantCulture) ?? "-"}/{limit.Limits.MbpsWrite?.ToString(CultureInfo.InvariantCulture) ?? "-"}, iops {limit.Limits.IopsRead?.ToString(CultureInfo.InvariantCulture) ?? "-"}/{limit.Limits.IopsWrite?.ToString(CultureInfo.InvariantCulture) ?? "-"}")
                : $"{limit.Disk}: no cap");
        }

        if (form.Count == 0)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        return await ExecuteAsync(context, user, AuditActions.GuestIoLimit,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_IoLimit, context.Guest.Name, string.Join(", ", form.Keys.Order(StringComparer.Ordinal))),
            string.Join("; ", changes), client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
    }
}
