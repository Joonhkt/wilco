using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IClusterPowerService
{
    /// <summary>What the full shutdown would do (nodes, running VMs), or what the application stopped (kept VMs); nothing is modified.</summary>
    Task<ClusterPowerDto> GetAsync(string datacenterId, CancellationToken ct);

    /// <summary>Orderly full shutdown: VMs stopped (reverse boot order), Ceph paused, nodes powered off (the entry one last).</summary>
    Task<JobDto> ShutdownAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Restart after shutdown, once the nodes have been powered on by hand: quorum awaited, Ceph resumed, VMs started again (boot
    /// order).</summary>
    Task<JobDto> StartAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Forgets a kept shutdown (interrupted, or cluster restarted by hand): nothing left to start again; audited.</summary>
    Task<ClusterPowerDto> ForgetAsync(string datacenterId, AppUser user, CancellationToken ct);
}

/// <summary>
///     Orderly full shutdown of the cluster (power cut), then restart. Two jobs: the shutdown keeps in the database the VMs that were running and
///     the Ceph flags it sets (<see cref="ClusterPowerOffRow" />), stops the VMs group by group (Proxmox boot order
///     reversed; clean shutdown within the configured delay, then forced), pauses Ceph, powers off the nodes then the one the application goes
///     through;
///     the restart waits for the nodes powered on by hand to be online with the quorum and their OSDs, removes the set flags and starts
///     the kept VMs again in boot order. Writes by the armed client (veto), VMs through <see cref="IGuestOperationsService" /> (audit,
///     tracking), job audited by the <see cref="IJobRunner" />.
/// </summary>
internal sealed partial class ClusterPowerService(
    IDbContextFactory<WilcoDbContext> contexts,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    ITaskTracker tracker,
    IJobRunner jobs,
    MaintenanceRegistry maintenances,
    IAuditService audit,
    ISettingsService settings,
    JobWaiter waiter,
    IWilcoAddress wilcoAddress,
    INetworkService network,
    TimeProvider time,
    ILogger<ClusterPowerService> logger) : IClusterPowerService
{
    /// <summary>One launch at a time: two clicks never launch two shutdowns.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    /// <summary>Time left to the HA manager to start the VMs it was asked to, before saying that they are not running.</summary>
    private static readonly TimeSpan _HaStartLimit = TimeSpan.FromMinutes(2);

    public async Task<ClusterPowerDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var row = await RowAsync(datacenter.Id, ct);
        var (interrupted, remaining) = After(datacenter, row);
        var again = interrupted || remaining;
        var read = await ReadAsync(datacenter, row is null || again, ct);
        var running = Running(datacenter.Id);
        var saved = row is null ? [] : Saved(row);
        var inside = row is null || again ? await WilcoGuestAsync(datacenter, read.Guests, sure: false, ct) : null;
        return new ClusterPowerDto
        {
            Datacenter = datacenter.ToRef(),
            Reachable = read.Reachable,
            Nodes = read.Nodes,
            EntryKnown = read.EntryKnown,
            Guests = row is null ? ClusterPowerRules.ShutdownOrder(read.Guests) : [.. ClusterPowerRules.StartOrder(saved).Select(g => g with { Identity = null })],
            CephPresent = read.CephPresent,
            StoppedAt = row?.StoppedAt,
            StoppedBy = row?.StoppedBy,
            CephFlags = row is null ? [] : Flags(row),
            HaDisarm = row is null && read.Reachable && await HaOfferedAsync(datacenter, ct),
            HaDisarmed = row?.HaDisarmed == true,
            Interrupted = interrupted,
            Remaining = remaining,
            ShutdownBlocked = ClusterPowerRules.ShutdownBlocked(row is not null, again, read.Reachable, running?.Title, inside)
                              ?? (row is null || again ? await PendingNetworkAsync(datacenter, read.Nodes, ct) : null),
            StartBlocked = ClusterPowerRules.StartBlocked(row is not null, running?.Title),
            ActiveJobId = jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.ClusterPower && !j.IsFinished)?.Id
        };
    }

    public async Task<JobDto> ShutdownAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var title = F(Messages.ClusterPower_ShutdownTitle, datacenter.Name);
        await _Launch.WaitAsync(ct);
        try
        {
            using var reserved = maintenances.Reserve(datacenter);
            var row = await RowAsync(datacenter.Id, ct);
            var (interrupted, remaining) = After(datacenter, row);
            var read = await ReadAsync(datacenter, true, ct);
            var inside = read.Reachable ? await WilcoGuestAsync(datacenter, read.Guests, sure: true, ct) : null;
            if (ClusterPowerRules.ShutdownBlocked(row is not null, interrupted || remaining, read.Reachable, Running(datacenter.Id)?.Title, inside) is { } blocked)
                throw ApiException.InvalidState(blocked);
            if (await PendingNetworkAsync(datacenter, read.Nodes, ct) is { } pendingNetwork)
                throw ApiException.InvalidState(pendingNetwork);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.ClusterPower), ct);
            read = read with { Guests = await IdentifiedAsync(datacenter, read.Guests, ct) };

            // VMs kept before any write: an interruption of the application during the shutdown loses none of them. Resumed shutdown: those already
            // stopped by the first one stay kept, those running now are added.
            if (row is null)
            {
                await SaveAsync(new ClusterPowerOffRow
                {
                    DatacenterId = datacenter.Id, StoppedAt = time.GetUtcNow(), StoppedBy = user.Email, Guests = JsonSerializer.Serialize(read.Guests)
                }, ct);
            }
            else
                await MergeGuestsAsync(datacenter.Id, read.Guests, ct);
            // Shutdown resumed after disarming HA: the idle wait accepts the "disarmed" state noted by the first one.
            var run = new PowerRun(datacenter, user, Gate(read.Guests)) { HaDisarmed = row?.HaDisarmed == true };
            var phases = new List<JobPhase>();
            foreach (var group in ClusterPowerRules.ShutdownGroups(read.Guests))
            {
                var label = F(Messages.ClusterPower_Phase_StopGuests, ClusterPowerRules.GroupLabel(group[0].Order));
                phases.Add(JobPhase.Of(label, [.. group.Select(g => StopGuestStep(run, g))], Parallelism, blocking: false,
                    description: Messages.ClusterPower_Plan_StopGuests));
            }

            // A failed stop does not hold back the next groups; it is weighed here, before anything touches HA, Ceph or a node.
            if (read.Guests.Count > 0)
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_CheckGuests,
                    [new JobStep(Messages.ClusterPower_Phase_CheckGuests, (c, t) => CheckStoppedAsync(run, c, t))], description: Messages.ClusterPower_Plan_CheckGuests));

            // PVE 9.1: HA disarmed (resources frozen, watchdogs released) if the quorum is not at risk; otherwise the usual wait.
            if (await HaOfferedAsync(datacenter, ct))
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_HaDisarm, [new JobStep(Messages.ClusterPower_Phase_HaDisarm, (c, t) => DisarmHaAsync(run, c, t))
                {
                    MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.SshHaMinutes) + 2)
                }], description: Messages.ClusterPower_Plan_HaDisarm));

            // HA agents idle before powering off: a still active agent keeps its watchdog armed (fencing).
            phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_HaIdle, [new JobStep(Messages.ClusterPower_Phase_HaIdle, (c, t) => WaitHaIdleAsync(run, c, t))
            {
                MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.SshHaMinutes) * 2 + 5)
            }], description: Messages.ClusterPower_Plan_HaIdle));
            if (read.CephPresent)
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_CephPause, [new JobStep(Messages.ClusterPower_Phase_CephPause, (c, t) => PauseCephAsync(run, c, t))],
                    description: Messages.ClusterPower_Plan_CephPause));
            // One node after the other, each awaited offline: the node the application goes through, even unknown, stays last.
            var others = read.Nodes.Where(n => !n.Entry && n.Online).ToList();
            if (others.Count > 0)
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_Nodes, [.. others.Select(n => NodeOffStep(run, n.Name, wait: true))], 1,
                    description: Messages.ClusterPower_Plan_Nodes));
            if (read.Nodes.FirstOrDefault(n => n.Entry && n.Online) is { } entry)
                phases.Add(JobPhase.Of(F(Messages.ClusterPower_Phase_Entry, entry.Name), [NodeOffStep(run, entry.Name, wait: false)],
                    description: Messages.ClusterPower_Plan_Entry));
            phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_Done, [Info(Messages.ClusterPower_Phase_Done,
                () => F(Messages.ClusterPower_ShutdownDone, time.GetUtcNow().ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)))]));

            var job = await jobs.StartPhasesAsync(ToolIds.ClusterPower, title, datacenter, user, phases, AppLinks.Datacenter(datacenter.Id));
            logger.LogInformation("Arrêt complet du cluster {Datacenter} lancé par {User} : {Guests} VM, {Nodes} nœuds", datacenter.Name, user.Email,
                read.Guests.Count, read.Nodes.Count);
            return job;
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict)
        {
            await RefusedAsync(datacenter, user, title, ex);
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    public async Task<JobDto> StartAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var title = F(Messages.ClusterPower_StartTitle, datacenter.Name);
        await _Launch.WaitAsync(ct);
        try
        {
            using var reserved = maintenances.Reserve(datacenter);
            var row = await RowAsync(datacenter.Id, ct);
            if (ClusterPowerRules.StartBlocked(row is not null, Running(datacenter.Id)?.Title) is { } blocked)
                throw ApiException.InvalidState(blocked);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.ClusterPower), ct);

            var saved = Saved(row!);
            var run = new PowerRun(datacenter, user, Gate(saved));
            var flags = Flags(row!);
            var waitLimit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeReturnMinutes));
            // Resume as soon as quorate: a node that does not come back is reported absent, without blocking Ceph or the VMs.
            var phases = new List<JobPhase>
            {
                JobPhase.Of(Messages.ClusterPower_Phase_WaitNodes,
                [
                    new JobStep(Messages.ClusterPower_Step_Quorum, (c, t) => WaitQuorumAsync(run, c, t)) { MaxDuration = waitLimit * 2 }
                ], description: Messages.ClusterPower_Plan_WaitNodes)
            };
            if (row!.HaDisarmed)
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_HaArm, [new JobStep(Messages.ClusterPower_Phase_HaArm, (c, t) => ArmHaAsync(run, c, t))
                {
                    MaxDuration = waitLimit * 2
                }], description: Messages.ClusterPower_Plan_HaArm));
            if (flags.Count > 0)
            {
                phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_CephResume,
                [
                    new JobStep(Messages.ClusterPower_Step_Osds, (c, t) => WaitOsdsAsync(run, c, t)) { MaxDuration = waitLimit * 2 },
                    new JobStep(Messages.ClusterPower_Phase_CephResume, (c, t) => ResumeCephAsync(run, flags, c, t))
                ], description: Messages.ClusterPower_Plan_CephResume));
            }

            // Groups of the boot order; the "up" pause of a group opens the next one (precondition: alone, before its VMs).
            var plan = StartupOrderRules.Start(saved, g => g.VmId, g => new GuestStartup(g.Order, g.Up, null));
            for (var i = 0; i < plan.Groups.Count; i++)
            {
                var group = plan.Groups[i];
                var pause = i > 0 ? plan.Groups[i - 1].PauseAfter : 0;
                List<JobStep> steps = [.. group.Guests.Select(g => StartGuestStep(run, g))];
                if (pause > 0)
                    steps.Insert(0, StartupOrderSteps.Before(group, pause, null, time));
                phases.Add(JobPhase.Of(F(Messages.ClusterPower_Phase_StartGuests, ClusterPowerRules.GroupLabel(group.Order)), steps, Parallelism, blocking: false,
                    description: Messages.ClusterPower_Plan_StartGuests));
            }

            phases.Add(JobPhase.Of(Messages.ClusterPower_Phase_Done, [new JobStep(Messages.ClusterPower_Phase_Done, (c, t) => FinishStartAsync(run, saved, c, t))]));

            var job = await jobs.StartPhasesAsync(ToolIds.ClusterPower, title, datacenter, user, phases, AppLinks.Datacenter(datacenter.Id));
            logger.LogInformation("Redémarrage du cluster {Datacenter} lancé par {User} : {Guests} VM à relancer", datacenter.Name, user.Email, saved.Count);
            return job;
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict)
        {
            await RefusedAsync(datacenter, user, title, ex);
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    public async Task<ClusterPowerDto> ForgetAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var title = F(Messages.ClusterPower_ForgetTitle, datacenter.Name);
        await _Launch.WaitAsync(ct);
        try
        {
            if (await RowAsync(datacenter.Id, ct) is not { } row)
                throw ApiException.InvalidState(Messages.ClusterPower_NothingToForget);
            if (Running(datacenter.Id) is { } running)
                throw ApiException.InvalidState(F(Messages.ClusterPower_Busy, running.Title));
            var saved = Saved(row);
            // Flags set by the shutdown and still there: removed first (arming checked by the veto); a failure keeps the shutdown in memory.
            var cleared = await ClearPauseAsync(new PowerRun(datacenter, user, Gate(saved)), Flags(row), ct);
            // HA disarmed by the shutdown: re-armed before forgetting (a failure keeps the shutdown in memory, HA is never silently left disarmed).
            if (row.HaDisarmed)
                await ArmNowAsync(new PowerRun(datacenter, user, Gate(saved)), ct);
            await ForgetAsync(datacenter.Id, ct);
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Power_Forgotten), ToolIds.ClusterPower, title, row.StoppedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    row.StoppedBy, string.Join(", ", saved.Select(g => g.VmId)),
                    cleared.Count > 0 ? string.Join(", ", cleared) : AuditDetail.Of(nameof(Messages.AuditText_None)))
            });
            logger.LogInformation("Arrêt complet du cluster {Datacenter} oublié par {User}", datacenter.Name, user.Email);
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict)
        {
            await RefusedAsync(datacenter, user, title, ex);
            throw;
        }
        finally
        {
            _Launch.Release();
        }

        return await GetAsync(datacenterId, ct);
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>
    ///     Kept shutdown, according to its last job (shutdown or restart, launched since): a shutdown that ended before its last step, interrupted
    ///     or failed, is resumed or forgotten; a restart that went to the end leaves only the VMs that did not start.
    /// </summary>
    private (bool Interrupted, bool Remaining) After(DatacenterRecord datacenter, ClusterPowerOffRow? row)
    {
        if (row is null)
            return (false, false);
        var last = jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.ClusterPower && j.StartedAt >= row.StoppedAt.AddMinutes(-1));
        var shutdown = ClusterPowerRules.IsShutdownTitle(last?.Title, datacenter.Name);
        var finished = last?.IsFinished ?? false;
        var lastStep = last is { Steps.Count: > 0 } ? last.Steps[^1].State : JobState.Pending;
        return (ClusterPowerRules.Interrupted(true, shutdown, finished, lastStep), ClusterPowerRules.Remaining(true, shutdown, finished, lastStep));
    }

    /// <summary>
    ///     Running VM that carries wilco's address (forced, or read through the SSH key): addresses from the last reading of the Network report
    ///     (QEMU agent, containers, configuration), read again once at launch (<paramref name="sure" />) if missing.
    /// </summary>
    private async Task<string?> WilcoGuestAsync(DatacenterRecord datacenter, IReadOnlyList<ClusterPowerGuestDto> running, bool sure, CancellationToken ct)
    {
        if ((wilcoAddress.For(datacenter.Id) ?? wilcoAddress.Current) is not { } address || running.Count == 0)
            return null;
        var ips = network.LatestGuestIps(datacenter.Id);
        if (ips.Count == 0 && sure)
        {
            try
            {
                ips = [.. (await network.GetSureFactsAsync(datacenter, ct)).Guests.Where(g => g.Ips.Count > 0).Select(g => new GuestIpsDto(g.VmId, g.Ips))];
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Arrêt complet de {Datacenter} : adresses des VM illisibles ({Message})", datacenter.Name, ex.Message);
            }
        }

        var byId = ips.GroupBy(i => i.VmId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.SelectMany(i => i.Ips)]);
        return ClusterPowerRules.WilcoGuest(address, running.Select(g => (g.VmId, g.Name, byId.GetValueOrDefault(g.VmId) ?? [])));
    }

    /// <summary>Addresses given by the DNS resolution of the API's name (virtual address, alias); empty for an IP address or a name that does not
    /// resolve.</summary>
    private async Task<IReadOnlyList<string>> ResolveAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || IPAddress.TryParse(uri.Host, out _))
            return [];
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(uri.Host, ct);
            return [.. addresses.Select(NetworkAddress.Plain).Select(a => a.ToString())];
        }
        catch (SocketException ex)
        {
            logger.LogDebug("Arrêt complet : {Host} ne se résout pas ({Message})", uri.Host, ex.Message);
            return [];
        }
    }

    private int Parallelism => (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism));

    /// <summary>
    ///     Nodes (shutdown order), running VMs with their boot order (configuration read again, only for the shutdown) and presence of Ceph;
    ///     an unreachable cluster gives an empty reading (everything may be off).
    /// </summary>
    private async Task<ClusterRead> ReadAsync(DatacenterRecord datacenter, bool withGuests, CancellationToken ct)
    {
        try
        {
            inventory.Invalidate(datacenter.Id);
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            var reader = clients.CreateReader(datacenter);
            var entry = ClusterPowerRules.EntryNode(reader.ActiveUrl, nodes.Select(n => (n.Name, n.Ip)))
                        ?? ClusterPowerRules.EntryNode(reader.ActiveUrl, nodes.Select(n => (n.Name, n.Ip)), await ResolveAsync(reader.ActiveUrl, ct));
            var order = ClusterPowerRules.NodeOrder(nodes.Select(n => (n.Name, n.Online)), entry);
            // Unreadable Ceph is not "no Ceph": its pause stays planned, and reads it again.
            var snapshot = await CephReader.ReadAsync(reader, nodes, CephParts.Status, ct);
            var ceph = CephPresenceRules.Of(snapshot.Installed, snapshot.Error, seenPresent: false) != CephPresence.Absent;
            if (!withGuests)
                return new ClusterRead(true, order, [], ceph, entry is not null);
            var running = await MayRunAsync(datacenter, nodes, ct);
            var list = new List<ClusterPowerGuestDto>();
            foreach (var guest in running)
            {
                var startup = await StartupOrderSteps.ReadOneAsync(reader, guest, logger, ct);
                list.Add(new ClusterPowerGuestDto
                {
                    VmId = guest.VmId, Name = guest.Name, Type = guest.Type, Node = guest.Node, Order = startup.Order, Up = startup.Up
                });
            }

            return new ClusterRead(true, order, list, ceph, entry is not null);
        }
        catch (ApiException ex) when (ex.StatusCode != StatusCodes.Status404NotFound)
        {
            logger.LogDebug("Arrêt complet de {Datacenter} : cluster illisible ({Message})", datacenter.Name, ex.Message);
            return new ClusterRead(false, [], [], false, true);
        }
    }

    /// <summary>
    ///     VMs that the end of the nodes would cut. "Unknown" on a node that is on hides a VM that runs, unless the node itself says it stopped; all
    ///     those of a node that is off are "unknown", and already cut.
    /// </summary>
    private async Task<List<GuestSummary>> MayRunAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var on = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var reader = clients.CreateReader(datacenter);
        var kept = new List<GuestSummary>();
        foreach (var guest in (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g is { IsStopped: false, IsTemplate: false } && on.Contains(g.Node)))
        {
            if (guest.IsRunning || guest.IsPaused || !await IsSaidStoppedAsync(reader, guest, ct))
                kept.Add(guest);
        }

        return kept;
    }

    private static async Task<bool> IsSaidStoppedAsync(ProxmoxClient reader, GuestSummary guest, CancellationToken ct)
    {
        var kind = guest.Type == GuestType.Lxc ? "lxc" : "qemu";
        try
        {
            var read = await reader.GetAsync<PveGuestStatus>(
                $"nodes/{Uri.EscapeDataString(guest.Node)}/{kind}/{guest.VmId.ToString(CultureInfo.InvariantCulture)}/status/current", ct: ct);
            return read.Status == GuestStatuses.Stopped;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>Operation in progress on the datacenter that prevents acting: maintenance, shutdown or restart, adding or removing a node, All
    /// nodes, Ceph, migrations.</summary>
    private JobDto? Running(string datacenterId) =>
        maintenances.ActiveCluster(datacenterId)
        ?? maintenances.ActiveIn(datacenterId).Values.FirstOrDefault()
        ?? jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenterId && !j.IsFinished
                                                && ClusterPowerRules.BlocksPower(j.Tool));

    private async Task<ClusterPowerOffRow?> RowAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ClusterPowerOffs.AsNoTracking().FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct);
    }

    private async Task SaveAsync(ClusterPowerOffRow row, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.ClusterPowerOffs.Add(row);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Machines about to be stopped, each with its stable markers; one that cannot be read, even twice, has none and is not stopped.</summary>
    private async Task<IReadOnlyList<ClusterPowerGuestDto>> IdentifiedAsync(DatacenterRecord datacenter, IReadOnlyList<ClusterPowerGuestDto> running, CancellationToken ct)
    {
        if (running.Count == 0)
            return running;
        var read = await MarkedAsync(running);
        if (read.Where(g => g.Identity is null).ToList() is not { Count: > 0 } unread)
            return read;
        var again = (await MarkedAsync(unread)).ToDictionary(g => g.VmId);
        return [.. read.Select(g => again.GetValueOrDefault(g.VmId) ?? g)];

        async Task<IReadOnlyList<ClusterPowerGuestDto>> MarkedAsync(IReadOnlyList<ClusterPowerGuestDto> list)
        {
            var gate = await guests.ConfirmShownAsync([.. list.Select(g => Target(datacenter, g))], ct, harmless: true);
            return [.. list.Select(g => g with { Identity = gate.Confirmed(Target(datacenter, g)) })];
        }
    }

    private IGuestGate Gate(IReadOnlyList<ClusterPowerGuestDto> list) => guests.KeptGate([.. list.Select(g => g.Identity).OfType<GuestIdentity>()]);

    private static GuestTarget Target(DatacenterRecord datacenter, ClusterPowerGuestDto guest) => new() { DatacenterId = datacenter.Id, VmId = guest.VmId, Name = guest.Name };

    /// <summary>
    ///     Just before each stop and start: another machine under the number is neither stopped nor started, the step says so; still running, the
    ///     question before the nodes names it.
    /// </summary>
    private static async Task<bool> StillSameAsync(PowerRun run, ClusterPowerGuestDto guest, JobStepContext context, CancellationToken ct)
    {
        try
        {
            await run.Gate.PassAsync(Target(run.Datacenter, guest), ct);
            return true;
        }
        catch (ApiException ex) when (ex is GuestIdentityUnprovenException || ex.Code == ApiErrorCodes.InvalidState)
        {
            var message = F(Messages.ClusterPower_GuestNotOurs, guest.Name, guest.VmId, ex.Message);
            await context.ReportAsync(message);
            context.Warn(message);
            return false;
        }
    }

    /// <summary>
    ///     Resumed shutdown: VMs running now added to the VMs kept by the first one (those it already stopped remain); running again, it is the
    ///     machine read now that counts.
    /// </summary>
    private async Task MergeGuestsAsync(string datacenterId, IReadOnlyList<ClusterPowerGuestDto> running, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ClusterPowerOffs.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct) is not { } row)
            return;
        var saved = Saved(row);
        row.Guests = JsonSerializer.Serialize(saved.Where(s => running.All(g => g.VmId != s.VmId)).Concat(running).ToList());
        await db.SaveChangesAsync(ct);
    }

    private async Task SaveFlagsAsync(string datacenterId, IReadOnlyList<string> flags, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ClusterPowerOffs.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct) is not { } row)
            return;
        row.CephFlags = string.Join(',', Flags(row).Union(flags, StringComparer.Ordinal));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Restart: the flags it removed, or the VMs it started, are no longer kept (null: unchanged).</summary>
    private async Task KeepAsync(string datacenterId, IReadOnlyList<ClusterPowerGuestDto>? guestsLeft, string? flagsLeft, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ClusterPowerOffs.FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct) is not { } row)
            return;
        if (guestsLeft is not null)
            row.Guests = JsonSerializer.Serialize(guestsLeft);
        row.CephFlags = flagsLeft ?? row.CephFlags;
        await db.SaveChangesAsync(ct);
    }

    private async Task ForgetAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.ClusterPowerOffs.Where(r => r.DatacenterId == datacenterId).ExecuteDeleteAsync(ct);
    }

    private static IReadOnlyList<ClusterPowerGuestDto> Saved(ClusterPowerOffRow row) =>
        JsonSerializer.Deserialize<List<ClusterPowerGuestDto>>(row.Guests) ?? [];

    private static IReadOnlyList<string> Flags(ClusterPowerOffRow row) =>
        row.CephFlags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task RefusedAsync(DatacenterRecord datacenter, AppUser user, string title, ApiException ex) =>
        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_RefusedM), ToolIds.ClusterPower, title, ex.Message)
        });

    // ------------------------------------------------------------------ shutdown steps

    /// <summary>
    ///     Clean shutdown ("Clean shutdown of a VM" delay), then forced stop if it is still running; an already stopped VM is skipped. A VM under
    ///     HA is only considered stopped once seen stopped: Proxmox only passes the request on to the HA manager (short "hastop" task).
    ///     Audited and tracked by the VM service.
    /// </summary>
    private JobStep StopGuestStep(PowerRun run, ClusterPowerGuestDto guest) =>
        new(F(Messages.ClusterPower_Step_StopGuest, guest.Name, guest.VmId), async (context, token) =>
        {
            var current = await inventory.FindFreshGuestAsync(run.Datacenter.Id, guest.VmId, token);
            if (current.Guest.IsStopped)
            {
                await context.ReportAsync(F(Messages.ClusterPower_GuestAlreadyStopped, guest.Name));
                return null;
            }

            // Nothing to compare: another machine may have taken the number since. Still running, the question before the nodes names it.
            if (guest.Identity is null)
            {
                var unread = F(Messages.ClusterPower_GuestUnread, guest.Name, guest.VmId);
                await context.ReportAsync(unread);
                context.Warn(unread);
                return null;
            }

            if (!await StillSameAsync(run, guest, context, token))
                return null;
            try
            {
                var shutdown = await guests.PowerAsync(run.Datacenter.Id, guest.VmId, PowerAction.Shutdown, run.User, token);
                if ((shutdown.Upid is not { } upid || TaskExitRules.ShutdownMayFollow(await tracker.WaitAsync(upid, token)))
                    && await WaitStoppedAsync(run, guest, context, token))
                {
                    await context.ReportAsync(F(Messages.ClusterPower_GuestStopped, guest.Name));
                    return null;
                }
            }
            catch (UnknownOutcomeException ex)
            {
                // Answer lost: the clean shutdown may be under way, it keeps its whole delay before the stop is forced.
                logger.LogWarning("Arrêt complet : réponse perdue pour {VmId} ({Message}), attente de son arrêt", guest.VmId, ex.Message);
                await WaitStoppedAsync(run, guest, context, token);
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status409Conflict)
            {
                logger.LogDebug("Arrêt complet : arrêt propre de {VmId} impossible ({Message}), arrêt forcé", guest.VmId, ex.Message);
            }

            // Stopped in the meantime (shutdown task in error but VM off): no forced stop sent, so nothing to report in yellow.
            if ((await inventory.FindFreshGuestAsync(run.Datacenter.Id, guest.VmId, token)).Guest.IsStopped)
            {
                await context.ReportAsync(F(Messages.ClusterPower_GuestStopped, guest.Name));
                return null;
            }

            if (!await StillSameAsync(run, guest, context, token))
                return null;
            var stop = await guests.PowerAsync(run.Datacenter.Id, guest.VmId, PowerAction.Stop, run.User, token);
            if ((stop.Upid is { } stopUpid && (await tracker.WaitAsync(stopUpid, token)).State is not (TaskState.Ok or TaskState.Warning))
                || !await WaitStoppedAsync(run, guest, context, token))
                throw ApiException.InvalidState(F(Messages.ClusterPower_GuestStopFailed, guest.Name));

            context.Warn(F(Messages.ClusterPower_GuestForced, guest.Name));
            return null;
        });

    /// <summary>Waits for the VM to be seen stopped (status read again), at most for the "Clean shutdown of a VM" delay; false: it is still
    /// running.</summary>
    private async Task<bool> WaitStoppedAsync(PowerRun run, ClusterPowerGuestDto guest, JobStepContext context, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        var reported = false;
        while (true)
        {
            if ((await inventory.FindFreshGuestAsync(run.Datacenter.Id, guest.VmId, ct)).Guest.IsStopped)
                return true;
            if (time.GetUtcNow() >= deadline)
                return false;
            if (!reported)
            {
                await context.ReportAsync(F(Messages.ClusterPower_GuestWaiting, guest.Name));
                reported = true;
            }

            await Task.Delay(settings.PollInterval(), time, ct);
        }
    }

    /// <summary>Local HA agents (LRM) idle on all nodes ("wait for HA maintenance" delay): otherwise the nodes stay powered on.</summary>
    private async Task<string?> WaitHaIdleAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.SshHaMinutes));
        // HA disarmed (PVE 9.1): the watchdogs are released, the "disarmed" state is enough.
        await waiter.WaitAsync(context, limit, F(Messages.ClusterPower_HaTimeout, (int)limit.TotalMinutes),
            async t =>
            {
                var idle = ClusterPowerRules.HaIdle(await ClusterFacts.ReadLrmStatesAsync(clients.CreateReader(run.Datacenter), t));
                return idle.Done || !run.HaDisarmed || await ArmedStateAsync(run.Datacenter, t) != HaFencingRules.Disarmed ? idle : (true, Messages.ClusterPower_HaDisarmed);
            }, ct);
        return null;
    }

    /// <summary>Pause of Ceph (noout, norebalance, nobackfill, norecover): only the absent flags are set, and noted for the restart.</summary>
    private async Task<string?> PauseCephAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        var nodes = await inventory.GetNodesAsync(run.Datacenter, ct);
        var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), nodes, CephParts.Flags, ct);
        // Proven absent (no node has Ceph): nothing to set; unreadable: refusal, the shutdown does not proceed without the pause.
        if (CephPresenceRules.Of(ceph.Installed, ceph.Error, seenPresent: false) == CephPresence.Absent)
        {
            await context.ReportAsync(Messages.Maintenance_Plan_NooutNoCeph);
            return null;
        }

        if (ceph.Flags is not { } json)
            throw ApiException.InvalidState(CephPresenceRules.Line(ceph.Error ?? (ceph.Unread.Count > 0 ? ceph.Unread[0] : Messages.Ceph_NoOnlineNode)));
        var set = CephFlagsParser.FromApi(json).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var missing = ClusterPowerRules.MissingFlags(set);
        if (missing.Count == 0)
        {
            await context.ReportAsync(Messages.ClusterPower_CephAlreadyPaused);
            return null;
        }

        var changes = missing.Select(f => new KeyValuePair<string, bool>(f, true)).ToList();
        // Noted BEFORE the write (like HA): a job cut between the two would leave flags set that the restart would not remove.
        await SaveFlagsAsync(run.Datacenter.Id, missing, ct);
        await CephWriteAsync(run, changes, ct);
        await context.ReportAsync(F(Messages.ClusterPower_CephPaused, ObjectList.Block(missing)));
        return null;
    }

    /// <summary>
    ///     "Forget the shutdown": the flags the shutdown set (<paramref name="flags" />) and still set are removed; those that were there
    ///     before it remain. Ceph unreadable: refusal, nothing is forgotten.
    /// </summary>
    private async Task<IReadOnlyList<string>> ClearPauseAsync(PowerRun run, IReadOnlyList<string> flags, CancellationToken ct)
    {
        if (flags.Count == 0)
            return [];
        var nodes = await inventory.GetNodesAsync(run.Datacenter, ct);
        var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), nodes, CephParts.Flags, ct);
        if (ceph.Flags is not { } json)
            throw ApiException.InvalidState(CephPresenceRules.Line(ceph.Error ?? (ceph.Unread.Count > 0 ? ceph.Unread[0] : Messages.Ceph_NoOnlineNode)));
        var set = CephFlagsParser.FromApi(json).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var still = flags.Where(set.Contains).ToList();
        if (still.Count > 0)
            await CephWriteAsync(run, [.. still.Select(f => new KeyValuePair<string, bool>(f, false))], ct);
        return still;
    }

    private async Task CephWriteAsync(PowerRun run, IReadOnlyList<KeyValuePair<string, bool>> changes, CancellationToken ct)
    {
        var details = CephPauseRules.Describe(changes);
        var context = new AuditContext { EntityName = F(Messages.ClusterPower_AuditEntity, run.Datacenter.Name), Datacenter = run.Datacenter, Details = details };
        try
        {
            var upid = await clients.CreateWriter(run.Datacenter, run.User).PutAsync("cluster/ceph/flags", CephPauseRules.Form(changes), ct);
            await audit.LogAsync(run.User, AuditActions.CephFlag, AuditEntityTypes.Datacenter, run.Datacenter.Id, context with { Upid = upid });
            if (upid is not null)
            {
                await tracker.TrackAsync(run.Datacenter, upid, F(changes[0].Value ? Messages.Task_CephPause : Messages.Task_CephResume, details), run.User);
                // Flags task failed: never "Ceph paused / resumed" (the nodes would power off without the flags, or they would stay set).
                if (await tracker.WaitAsync(upid, ct) is { State: not (TaskState.Ok or TaskState.Warning) } task)
                    throw ApiException.InvalidState(F(Messages.ClusterPower_CephFlagsFailed, task.ExitStatus ?? task.State.ToString()));
            }
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(run.User, AuditActions.CephFlag, AuditEntityTypes.Datacenter, run.Datacenter.Id,
                context.Failed(ex.Message));
            throw;
        }
    }

    /// <summary>
    ///     Clean shutdown of a node (POST nodes/{nœud}/status command=shutdown, armed, audited), then wait for it to be seen offline; the entry
    ///     node is not awaited: the application sees nothing after it.
    /// </summary>
    private const string ContinueShutdown = "continue";

    private const string StopShutdown = "stop";

    /// <summary>
    ///     VMs read again once all the stops are sent: some still running are named and the choice is left to a person. Nobody answers (power
    ///     cut in the middle of the night): the shutdown goes on after the usual wait of a question, said in the job.
    /// </summary>
    private async Task<string?> CheckStoppedAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var running = (await MayRunAsync(run.Datacenter, await inventory.GetNodesAsync(run.Datacenter, ct), ct))
            .OrderBy(g => g.VmId).Select(g => $"{g.Name} ({g.VmId})").ToList();
        if (running.Count == 0)
        {
            await context.ReportAsync(Messages.ClusterPower_GuestsAllStopped);
            return null;
        }

        var minutes = Math.Max(1, settings.GetInteger(MaintenanceSettings.QuestionWaitMinutes));
        var answer = await context.AskAsync(new JobManualAction(F(Messages.ClusterPower_GuestsStillRunning, minutes, ObjectList.Block(running)))
        {
            Choices =
            [
                new JobManualChoiceDto(ContinueShutdown, Messages.ClusterPower_GuestsStill_Continue, "bi-power", Danger: true),
                new JobManualChoiceDto(StopShutdown, Messages.ClusterPower_GuestsStill_Stop, "bi-stop-circle")
            ],
            DefaultChoice = ContinueShutdown, DefaultAfter = TimeSpan.FromMinutes(minutes)
        });
        if (answer == StopShutdown)
        {
            await jobs.CancelAsync(context.JobId, run.User);
            throw ApiException.InvalidState(F(Messages.ClusterPower_StoppedOnAnswer, ObjectList.Block(running)));
        }

        context.Warn(F(Messages.ClusterPower_GuestsStill_Continued, ObjectList.Block(running)));
        return null;
    }

    /// <summary>Network change waiting on a node that is on: applied when it comes back, all the nodes at once here. Null: nothing waits.</summary>
    private Task<string?> PendingNetworkAsync(DatacenterRecord datacenter, IEnumerable<ClusterPowerNodeDto> nodes, CancellationToken ct) =>
        PendingNetwork.RefusalAsync(clients.CreateReader(datacenter), nodes.Where(n => n.Online).Select(n => n.Name), ct);

    private JobStep NodeOffStep(PowerRun run, string node, bool wait) =>
        new(F(Messages.ClusterPower_Step_NodeOff, node), async (context, token) =>
        {
            // Read again: the VMs may have taken long to stop. Unreadable here: said, without stopping, because nothing waited at the launch and a
            // cluster with its VMs off, HA idle and Ceph paused must not stay halfway for a reading.
            var (pending, unreadable) = await PendingNetwork.ReadAsync(clients.CreateReader(run.Datacenter), node, token);
            if (pending == true)
                throw ApiException.InvalidState(PendingNetworkRules.Refusal(node, pending)!);
            if (pending is null)
                context.Warn(F(Messages.NodePendingNetwork_NotReadAgain, node, unreadable));
            var before = wait ? (await NodesAsync(run, token))?.FirstOrDefault(n => n.Name == node) : null;
            var watch = before is null ? null : await waiter.WatchAsync(before.Ip is { Length: > 0 } ip ? ip : node, token);
            var details = F(Messages.ClusterPower_AuditNodeOff, run.Datacenter.Name);
            var audited = new AuditContext { EntityName = node, Datacenter = run.Datacenter, Details = details };
            try
            {
                await clients.CreateWriter(run.Datacenter, run.User).PostAsync($"nodes/{node}/status", new Dictionary<string, string?> { ["command"] = "shutdown" }, token);
                await audit.LogAsync(run.User, AuditActions.NodeShutdown, AuditEntityTypes.Node, node, audited);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(run.User, AuditActions.NodeShutdown, AuditEntityTypes.Node, node, audited.Failed(ex.Message));
                throw;
            }

            if (!wait)
            {
                await context.ReportAsync(F(Messages.ClusterPower_EntryOff, node));
                return null;
            }

            // Shutdown proven by the probe or the uptime, not by the cluster's "offline" alone (see NodeRebootRules).
            watch ??= await waiter.WatchAsync(node, token);
            await waiter.WaitStoppedAsync(context, node, Math.Max(1, before?.UptimeSeconds ?? 0), watch,
                async t => (await NodesAsync(run, t))?.FirstOrDefault(n => n.Name == node), token);
            return null;
        }) { MaxDuration = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeDownMinutes) * 2 + 5) };

    // ------------------------------------------------------------------ restart steps

    /// <summary>Quorum regained, absent nodes reported (warning) without blocking what follows.</summary>
    private async Task<string?> WaitQuorumAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeReturnMinutes));
        IReadOnlyList<string> absent = [];
        await waiter.WaitAsync(context, limit, F(Messages.ClusterPower_QuorumTimeout, (int)limit.TotalMinutes), async t =>
        {
            var nodes = await NodesAsync(run, t);
            if (nodes is null)
                return (false, Messages.ClusterPower_Unreachable);
            var status = await clients.CreateReader(run.Datacenter).GetAsync<JsonElement>("cluster/status", ct: t);
            var quorate = status.ValueKind == JsonValueKind.Array && status.EnumerateArray()
                .Any(e => PveJson.Text(e.TryGetProperty("type", out var type) ? type : default) == "cluster"
                          && e.TryGetProperty("quorate", out var q) && PveJson.Text(q) == "1");
            var back = ClusterPowerRules.QuorumBack(quorate, [.. nodes.Select(n => (n.Name, n.Online))]);
            absent = back.Absent;
            return (back.Done, back.Message);
        }, ct);
        if (absent.Count > 0)
            context.Warn(F(Messages.ClusterPower_AbsentNodes, ObjectList.Block(absent)));
        return null;
    }

    /// <summary>OSDs of the returned nodes running before removing the flags (those of an absent node are not awaited).</summary>
    private async Task<string?> WaitOsdsAsync(PowerRun run, JobStepContext context, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.CephHealthyMinutes));
        await waiter.WaitAsync(context, limit, F(Messages.ClusterPower_OsdsTimeout, (int)limit.TotalMinutes), async t =>
        {
            var nodes = await NodesAsync(run, t) ?? [];
            var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), nodes, CephParts.OsdTree, t);
            if (!ceph.Installed || ceph.OsdTree is not { } tree)
                return (false, CephPresenceRules.Line(ceph.Error));
            var osds = CephOsdTreeParser.Parse(tree, "").Hosts.SelectMany(h => h.Osds.Select(o => (h.Name, o.Up, o.In))).ToList();
            var (done, up, expected) = ClusterPowerRules.OsdsBack(osds, [.. nodes.Where(n => !n.Online).Select(n => n.Name)]);
            return (done, F(Messages.ClusterPower_OsdsUp, up, expected));
        }, ct);
        return null;
    }

    private async Task<string?> ResumeCephAsync(PowerRun run, IReadOnlyList<string> flags, JobStepContext context, CancellationToken ct)
    {
        await CephWriteAsync(run, [.. flags.Select(f => new KeyValuePair<string, bool>(f, false))], ct);
        // The shutdown may stay kept for VMs that do not start: its flags are no longer to be removed.
        await KeepAsync(run.Datacenter.Id, null, "", ct);
        await context.ReportAsync(F(Messages.ClusterPower_CephResumed, string.Join(", ", flags)));
        return null;
    }

    /// <summary>
    ///     End of the restart: VMs read again. All running: the shutdown is forgotten. Otherwise (missing node, start refused), those that are not stay kept
    ///     for another restart, named. A VM under HA is awaited: Proxmox only passes the request on to the HA manager.
    /// </summary>
    private async Task<string?> FinishStartAsync(PowerRun run, IReadOnlyList<ClusterPowerGuestDto> saved, JobStepContext context, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + _HaStartLimit;
        IReadOnlyList<ClusterPowerGuestDto> left;
        int running;
        while (true)
        {
            inventory.Invalidate(run.Datacenter.Id);
            var current = await inventory.GetGuestsAsync(run.Datacenter, ct);
            (left, running) = ClusterPowerRules.AfterStart(saved, current);
            var requested = left.Any(l => run.Started.ContainsKey(l.VmId) && current.Any(c => c.VmId == l.VmId && c.HaState is not null));
            if (!requested || time.GetUtcNow() >= deadline)
                break;
            await Task.Delay(settings.PollInterval(), time, ct);
        }

        if (left.Count == 0)
        {
            await ForgetAsync(run.Datacenter.Id, ct);
            await context.ReportAsync(F(Messages.ClusterPower_StartDone, running));
            return null;
        }

        await KeepAsync(run.Datacenter.Id, left, null, ct);
        context.Warn(F(Messages.ClusterPower_StartPartial, running, left.Count, ObjectList.Block(left.Select(g => $"{g.Name} ({g.VmId})"))));
        return null;
    }

    /// <summary>Restart of a kept VM (its node read again: it may have moved); already running (onboot, HA), it is skipped.</summary>
    private JobStep StartGuestStep(PowerRun run, ClusterPowerGuestDto guest) =>
        new(F(Messages.ClusterPower_Step_StartGuest, guest.Name, guest.VmId), async (context, token) =>
        {
            var current = await inventory.FindFreshGuestAsync(run.Datacenter.Id, guest.VmId, token);
            // Deleted then recreated during the outage: the number is not enough to recognize the VM that was running.
            if (ClusterPowerRules.Replaced(guest, current.Guest))
            {
                context.Warn(F(Messages.ClusterPower_GuestReplaced, guest.Name, guest.VmId, current.Guest.Name));
                return null;
            }

            if (current.Guest.IsRunning)
            {
                await context.ReportAsync(F(Messages.ClusterPower_GuestAlreadyRunning, guest.Name));
                return null;
            }

            if ((await NodesAsync(run, token))?.FirstOrDefault(n => n.Name == current.Guest.Node) is { Online: false })
            {
                context.Warn(F(Messages.ClusterPower_GuestNodeAbsent, guest.Name, current.Guest.Node));
                return null;
            }

            if (!await StillSameAsync(run, guest, context, token))
                return null;
            var upid = (await guests.PowerAsync(run.Datacenter.Id, guest.VmId, PowerAction.Start, run.User, token)).Upid;
            run.Started[guest.VmId] = true;
            return upid;
        });

    private async Task<IReadOnlyList<NodeSummary>?> NodesAsync(PowerRun run, CancellationToken ct)
    {
        try
        {
            inventory.Invalidate(run.Datacenter.Id);
            return await inventory.GetNodesAsync(run.Datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Arrêt complet de {Datacenter} : nœuds illisibles ({Message})", run.Datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Information step whose text is written when it runs (the end time, not the launch time).</summary>
    private static JobStep Info(string label, Func<string> message) => new(label, async (context, _) =>
    {
        await context.ReportAsync(message());
        return null;
    });

    private sealed record ClusterRead(bool Reachable, IReadOnlyList<ClusterPowerNodeDto> Nodes, IReadOnlyList<ClusterPowerGuestDto> Guests, bool CephPresent,
        bool EntryKnown);

    private sealed record PowerRun(DatacenterRecord Datacenter, AppUser User, IGuestGate Gate)
    {
        /// <summary>HA disarmed by this job: the wait for the HA agents then accepts the "disarmed" state.</summary>
        public bool HaDisarmed { get; set; }

        /// <summary>VMs whose start was accepted by Proxmox.</summary>
        public ConcurrentDictionary<int, bool> Started { get; } = new();
    }
}
