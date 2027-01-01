using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Launch of the job and course of one VM: direct copy or through PBS, arrival, resume after an error.</summary>
internal sealed partial class RelocationService
{
    public async Task<JobDto> StartAsync(RelocateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Node is { Length: > 0 } && ProxmoxValidator.NodeName(request.Node) is { } nodeError)
            throw ApiException.Validation(nodeError);
        if (request.Storage is { Length: > 0 } && ProxmoxValidator.StorageId(request.Storage) is { } storageError)
            throw ApiException.Validation(storageError);
        var targets = request.Targets.DistinctBy(t => (t.DatacenterId, t.VmId)).ToList();
        var built = await BuildAsync(targets, request.DestinationId, request.Node, ct);
        var plan = built.Plan;
        var route = plan.Destinations.FirstOrDefault(d => d.Id == request.DestinationId)
                    ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, request.DestinationId));
        if (built.Destination is not { } destination || built.Mode is not { } mode || plan.DestinationId != route.Id)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_Destination, route.Name, route.Reason));
        // Chosen node without KVM, or no node with KVM, refused before sending with the reason.
        if (built.Guests.Any(g => g.Context.Guest.Type == GuestType.Qemu)
            && NodeKvmRules.ChoiceRefusal(request.Node, [.. (await inventory.GetNodesAsync(destination, ct)).Where(n => n.Online).Select(n => n.Name)],
                await maintenances.NoKvmNodesAsync(destination, ct), qemu: true) is { } kvmRefusal)
            throw ApiException.InvalidState(kvmRefusal);
        if (request.Node is { Length: > 0 } && !plan.Nodes.Contains(request.Node, StringComparer.Ordinal))
            throw ApiException.Validation(F(Messages.Relocation_Error_Node, request.Node, destination.Name));
        var storage = string.IsNullOrWhiteSpace(request.Storage) ? plan.Storage : request.Storage.Trim();
        if (storage is null || !plan.Storages.Contains(storage, StringComparer.Ordinal))
            throw ApiException.Validation(F(Messages.Relocation_Error_Storage, storage, plan.Node, destination.Name));

        var moving = plan.Guests.Where(g => g.Refusal is null).ToList();
        if (moving.Count == 0)
        {
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NoGuest,
                string.Join(Words.Semicolon, plan.Guests.Select(g => Words.Labeled(g.Name, g.Refusal)))));
        }

        // Network cards whose VLAN is missing: a network of the arrival and, if the address was known, a new free address.
        var nics = new Dictionary<int, List<NicPlan>>();
        var networks = built.Networks;
        var names = moving.ToDictionary(g => g.VmId, g => g.Name);
        var choices = new List<RelocationNicChoice>();
        foreach (var guest in moving)
        {
            var list = new List<NicPlan>();
            foreach (var nic in guest.Nics)
            {
                var picked = request.Nics.FirstOrDefault(c => c.VmId == guest.VmId && c.Key == nic.Key);
                if (nic.Present && (picked is null || picked.Network == nic.TargetNetwork) && (nic.OutOfSubnet is null || picked is null))
                {
                    // Kept address outside the arrival subnet: refused until a new IP is chosen.
                    if (nic.OutOfSubnet is { } subnet)
                    {
                        throw ApiException.Validation(F(Messages.Relocation_Error_IpOutOfSubnet, guest.Name, nic.Ip,
                            subnet, nic.TargetNetwork, destination.Name));
                    }

                    list.Add(new NicPlan(nic.Key, nic.Bridge ?? "", nic.TargetNetwork!, TargetTagOf(nic, networks), null, null, null, nic.Ip));
                    continue;
                }

                var choice = picked
                             ?? throw ApiException.Validation(F(Messages.Relocation_Error_Network, guest.Name, nic.Key,
                                 nic.Vlan?.ToString(CultureInfo.InvariantCulture) ?? nic.Bridge, destination.Name));
                var net = networks.FirstOrDefault(n => n.Vnet.Name == choice.Network)
                          ?? throw ApiException.Validation(F(Messages.Relocation_Error_UnknownNetwork, choice.Network,
                              destination.Name));
                var ip = TextRules.NullIfBlank(choice.Ip);
                if (nic.Ip is not null || ip is not null)
                    choices.Add(choice with { Ip = ip, Propose = false });
                list.Add(new NicPlan(nic.Key, nic.Bridge ?? "", net.Vnet.Name, null, ip, net.Network, net.Gateway));
            }

            nics[guest.VmId] = list;
        }

        // Number of each VM on arrival (the same by default): free on arrival, never twice; otherwise refused with its reason.
        inventory.Invalidate(destination.Id);
        var owners = await VmIdOwnersAsync(destination, ct);
        var targetIds = moving.ToDictionary(g => g.VmId, g => request.VmIds.FirstOrDefault(v => v.VmId == g.VmId)?.TargetVmId ?? g.VmId);
        await EnsureNoCopyLeftAsync(built.Source, destination, moving, owners.Keys.ToHashSet(), ct);
        foreach (var guest in moving)
        {
            var id = targetIds[guest.VmId];
            var twice = moving.FirstOrDefault(o => o.VmId != guest.VmId && targetIds[o.VmId] == id);
            if (RelocationRules.VmIdRefusal(id, destination.Name, owners, twice?.Name) is { } refusal)
            {
                if (owners.ContainsKey(id) && await IsOwnCopyAsync(built.Source, guest.VmId, guest.Type, destination, id, ct))
                    throw ApiException.Conflict(await OwnCopyRefusalAsync(built.Source, guest.VmId, guest.Name, destination, id, ct));
                var message = F(Messages.Relocation_Error_Ip, guest.Name, refusal);
                throw owners.ContainsKey(id) || twice is not null ? ApiException.Conflict(message) : ApiException.Validation(message);
            }
        }

        // Addresses held on arrival read now: a VM created there a minute ago already counts.
        if (choices.Count > 0 || nics.Values.Any(n => n.Any(nic => nic.KeptIp is not null)))
            await network.RefreshDatacenterQuietlyAsync(destination);
        if (choices.Count > 0)
        {
            var facts = await network.GetSureFactsAsync(destination, ct);
            if (Verdicts(choices, facts, destination.Name, names, IpRange).FirstOrDefault(v => v.Refusal is not null) is { } refused)
                throw ApiException.Validation(F(Messages.Relocation_Error_Ip, names[refused.VmId], refused.Refusal));
        }

        // Kept addresses: like a new one, never beside a VM that already has it on arrival.
        var addresses = nics.Values.Any(n => n.Any(nic => nic.KeptIp is not null)) ? await FactsAsync(destination, ct) : null;
        foreach (var guest in moving)
        {
            if (addresses is not null && TakenAddress(nics[guest.VmId].Select(n => n.KeptIp), addresses, targetIds[guest.VmId], destination.Name) is { } taken)
                throw ApiException.Validation(F(Messages.Relocation_Error_Ip, guest.Name, taken));
        }

        // Writes on arrival (restore, network, start): the person must have armed it too (the job engine checks the departure).
        if (!arming.IsArmed(user.ArmingId, destination))
        {
            var locked = ApiException.Locked(F(Messages.Error_Datacenter_Locked, destination.Name), destination.Name);
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, destination.Id, new AuditContext
            {
                EntityName = destination.Name, Datacenter = destination, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_Arrival), ToolIds.Relocation, locked.Message)
            });
            throw locked;
        }

        await _Launch.WaitAsync(ct);
        try
        {
            return await LaunchAsync();
        }
        finally
        {
            _Launch.Release();
        }

        async Task<JobDto> LaunchAsync()
        {
            await EnsureNotMovingAsync(built.Source.Id, [.. moving.Select(g => g.VmId)], ct);
            var now = time.GetUtcNow();
            var rows = await store.AddAsync(
            [
                .. moving.Select(g => new RelocationRow
                {
                    UserId = user.Id, UserEmail = user.Email, SourceId = built.Source.Id, SourceName = built.Source.Name, VmId = g.VmId,
                    TargetVmId = targetIds[g.VmId] == g.VmId ? null : targetIds[g.VmId], Name = g.Name, Type = g.Type,
                    DestinationId = destination.Id, DestinationName = destination.Name, Mode = mode, State = RelocationState.Pending, StartedAt = now,
                    KeptBytes = g.DiskBytes, KeptStorage = MainStorage(built.Guests.First(p => p.Context.Guest.VmId == g.VmId).Raw, g.Type)
                })
            ], ct);

            var steps = rows.Select(row =>
            {
                var guest = moving.First(g => g.VmId == row.VmId);
                var attempt = new Attempt(row.Id, built.Source, destination, guest, row.ArrivalVmId, mode, request.Node is { Length: > 0 } ? request.Node : null,
                    storage, nics[guest.VmId], built.Pbs, user);
                var renumbered = row.ArrivalVmId == guest.VmId ? "" : $" ({row.ArrivalVmId.ToString(CultureInfo.InvariantCulture)})";
                return new JobStep($"{guest.Name} ({guest.VmId.ToString(CultureInfo.InvariantCulture)}) → {destination.Name}{renumbered}",
                    (context, token) => RunStepAsync(attempt, context, token), token => RetryAsync(attempt, token));
            }).ToList();
            var title = moving.Count == 1
                ? F(Messages.Job_Relocation_TitleOne, moving[0].Name, destination.Name)
                : F(Messages.Job_Relocation_Title, moving.Count, destination.Name);
            var parallelism = RelocationRules.Parallelism(request.Parallelism, ParallelMax, steps.Count);
            JobDto job;
            try
            {
                job = await jobs.StartAsync(ToolIds.Relocation, title, built.Source, user, steps, parallelism, $"/inventory?dc={Uri.EscapeDataString(built.Source.Id)}");
            }
            catch (ApiException ex)
            {
                foreach (var row in rows)
                    await store.UpdateAsync(row.Id, r => (r.State, r.Reason, r.FinishedAt) = (RelocationState.Failed, ex.Message, time.GetUtcNow()), CancellationToken.None);
                throw;
            }

            // Arming of the arrival held from the launch: it may end while a VM waits for its turn.
            arming.HoldForJob(job.Id, user.ArmingId, destination);
            foreach (var row in rows)
                await store.UpdateAsync(row.Id, r => r.JobId = job.Id, CancellationToken.None);
            return job;
        }
    }


    /// <summary>One move at a time per VM: two copies started from the same original would run with the same addresses.</summary>
    private async Task EnsureNotMovingAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct)
    {
        var moving = (await store.UnfinishedAsync(datacenterId, vmIds, ct)).FirstOrDefault(r => r.JobId is { } id && jobs.Get(id) is { IsFinished: false });
        if (moving is not null)
            throw ApiException.Conflict(F(Messages.Relocation_Error_AlreadyMoving, moving.Name, moving.DestinationName));
    }

    /// <summary>Tag kept on arrival: only when the card stays on a bridge with the same name (not on a VNet, which carries the VLAN).</summary>
    private static int? TargetTagOf(RelocationNicDto nic, IReadOnlyList<NetworkVnetNetwork> networks) =>
        nic.TargetNetwork == nic.Bridge && networks.All(n => n.Vnet.Name != nic.TargetNetwork) ? nic.Vlan : null;

    /// <summary>Storage of the first disk (space the original keeps).</summary>
    private static string? MainStorage(IReadOnlyDictionary<string, string> raw, GuestType type) =>
        GuestConfigParser.Parse(type, raw).Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsUnused: false })?.Storage;

    // ============================================================================ course of one VM

    /// <summary>The number on arrival is already held by the same machine: copy left by a move that stopped. In doubt (unreadable), no.</summary>
    private async Task<bool> IsOwnCopyAsync(DatacenterRecord source, int vmId, GuestType type, DatacenterRecord destination, int targetVmId, CancellationToken ct)
    {
        try
        {
            return SameMachine(type, await guests.GetRawConfigAsync(source.Id, vmId, ct), await guests.GetRawConfigAsync(destination.Id, targetVmId, ct));
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>A copy left on arrival by an earlier move, whatever the number chosen now: Proxmox would refuse a second one, and it may be the one in service.</summary>
    private async Task EnsureNoCopyLeftAsync(DatacenterRecord source, DatacenterRecord destination, IReadOnlyList<RelocationGuestDto> moving, IReadOnlySet<int> present,
        CancellationToken ct)
    {
        var earlier = (await store.UnfinishedAsync(source.Id, [.. moving.Select(g => g.VmId)], ct)).Concat(await store.KeptAsync(ct))
            .Where(r => r.SourceId == source.Id && r.DestinationId == destination.Id && present.Contains(r.ArrivalVmId)).ToList();
        foreach (var guest in moving)
            foreach (var id in earlier.Where(r => r.VmId == guest.VmId).Select(r => r.ArrivalVmId).Distinct())
                if (await IsOwnCopyAsync(source, guest.VmId, guest.Type, destination, id, ct))
                    throw ApiException.Conflict(await OwnCopyRefusalAsync(source, guest.VmId, guest.Name, destination, id, ct));
    }

    /// <summary>What to do with the copy left by a move that stopped: an unfinished one is named as such, never as the VM that runs.</summary>
    private async Task<string> OwnCopyRefusalAsync(DatacenterRecord source, int vmId, string name, DatacenterRecord destination, int targetVmId, CancellationToken ct) =>
        await guests.CutCopyAsync(source.Id, vmId, ct) is { Silent: false }
            ? F(Messages.Relocation_Error_HalfCopy, name, destination.Name, source.Name)
            : F(Messages.Relocation_Error_OwnCopy, targetVmId, destination.Name, name);

    /// <summary>Why one of these addresses cannot be used on arrival (held by another VM or a node), or null; the VM itself does not count.</summary>
    private static string? TakenAddress(IEnumerable<string?> addresses, NetworkDatacenterFacts facts, int targetVmId, string destinationName)
    {
        var owners = Owners(facts with { Guests = [.. facts.Guests.Where(g => g.VmId != targetVmId)] });
        return addresses.Select(NetworkAddress.Ip).OfType<System.Net.IPAddress>().Select(ip => owners.GetValueOrDefault(ip.ToString()))
            .FirstOrDefault(owner => owner is not null) is { } owner ? F(Messages.Relocation_Ip_Taken, destinationName, owner) : null;
    }

    /// <summary>
    ///     Step of one VM. An error stops the step "pending" with its reason and the place where the VM is: "Resume" (Done)
    ///     resumes where it stopped (<see cref="RetryAsync" />), "Leave" (Skip) leaves it where it is. "Interrupt" once the original was
    ///     stopped is such an error too, without "Resume": the step ends saying where the VM is.
    /// </summary>
    private async Task<string?> RunStepAsync(Attempt attempt, JobStepContext context, CancellationToken ct)
    {
        attempt.Followed = context;
        try
        {
            await RunGuestAsync(attempt, context, ct);
            return null;
        }
        catch (Exception ex) when (ex is not JobManualActionRequiredException && (attempt.Stopped || attempt.Whole || !WasInterrupted(attempt, ex)))
        {
            attempt.Failed = true;
            var where = await FailedAsync(attempt, ex);
            logger.LogWarning("Déménager {Guest} vers {Destination} arrêté : {Reason}", attempt.Guest.Name, attempt.Destination.Name, ex.Message);
            if (WasInterrupted(attempt, ex))
                throw ApiException.InvalidState(where);
            throw new JobManualActionRequiredException(new JobManualAction(where));
        }
    }

    /// <summary>"Interrupt" cut a wait of this move (locked VM): nobody resumes it.</summary>
    private static bool WasInterrupted(Attempt attempt, Exception ex) =>
        ex is OperationCanceledException && attempt.Followed is { Interrupted.IsCancellationRequested: true };

    /// <summary>
    ///     The move stopped: the original started again if it can be, and the end of the move noted ("Leave" is not told to this service; "Resume"
    ///     takes it back). Returns the reason and where the VM is.
    /// </summary>
    private async Task<string> FailedAsync(Attempt attempt, Exception ex)
    {
        await StartAgainAsync(attempt);
        var interrupted = WasInterrupted(attempt, ex);
        var where = await WhereaboutsAsync(attempt, interrupted ? Messages.SousTaches_WaitInterrupted : ex.Message, interrupted);
        // Whole copy on arrival: the original is kept (reminder), with "Back" and "Delete".
        var now = time.GetUtcNow();
        await store.UpdateAsync(attempt.RowId, r => (r.State, r.Reason, r.FinishedAt, r.ReminderAt) =
            (RelocationState.Failed, where, attempt.ComparedAt ?? now, attempt.Whole ? now.AddDays(ReminderDays) : null), CancellationToken.None);
        // The original is the kept VM from now on: its move and its reminder speak of it.
        if (attempt.Whole)
            await ForgetStopAsync(attempt.Source.Id, attempt.Guest.VmId);
        return where;
    }

    /// <summary>
    ///     Reason of the failure, and where the VM is, read on both sides: a copy that failed at its very end may already run on arrival, a move
    ///     through the PBS leaves the original stopped. Unreadable: said as such.
    /// </summary>
    private async Task<string> WhereaboutsAsync(Attempt attempt, string reason, bool interrupted)
    {
        var (source, destination, guest) = (attempt.Source, attempt.Destination, attempt.Guest);
        // The sentence that follows brings its own full stop.
        reason = reason.TrimEnd('.');
        if (attempt.Whole)
            return F(interrupted ? Messages.Relocation_Interrupted_AtDestination : Messages.Relocation_Failed_AtDestination, reason, guest.Name, destination.Name);
        if (attempt.Unproven is { } unproven)
            return F(Messages.Relocation_Failed_NotStarted, reason, guest.Name, source.Name, unproven);
        try
        {
            var original = await LiveStatusAsync(source.Id, guest.VmId, CancellationToken.None);
            if (attempt.CopyTask is not null || attempt.Copied || attempt.CopyLost)
            {
                inventory.Invalidate(destination.Id);
                if ((await VmIdOwnersAsync(destination, CancellationToken.None)).ContainsKey(attempt.TargetVmId))
                {
                    var copy = await LiveAsync(destination.Id, attempt.TargetVmId, CancellationToken.None);
                    // The original no longer runs: nothing will end this copy.
                    return copy == GuestStatuses.InMigrate && original != GuestStatuses.Running
                        ? $"{reason}. {F(Messages.Relocation_Error_HalfCopy, guest.Name, destination.Name, source.Name)}"
                        : F(Messages.Relocation_Failed_BothSides, reason, guest.Name, source.Name, GuestFacts.StatusLabel(original), destination.Name, GuestFacts.StatusLabel(copy));
                }
            }

            if (attempt.CopyLost)
                return F(Messages.Relocation_Failed_Unknown, reason, guest.Name, source.Name, destination.Name);
            // Proxmox shows a stopped VM as running while it backs it up.
            return F(original == GuestStatuses.Running && attempt.BackupTask is null ? Messages.Relocation_Failed_KeptRunning
                : !guest.Running ? Messages.Relocation_Failed_Kept
                : interrupted ? Messages.Relocation_Interrupted_KeptStopped : Messages.Relocation_Failed_KeptStopped, reason, guest.Name, source.Name);
        }
        catch (ApiException)
        {
            return F(attempt.CopyTask is null && !attempt.Copied && !attempt.CopyLost ? Messages.Relocation_Failed_Kept : Messages.Relocation_Failed_Unknown, reason, guest.Name, source.Name,
                destination.Name);
        }
    }

    /// <summary>
    ///     The move shut the original down then failed without a copy: it is started again. Never beside a copy, nor when it is not known whether one is
    ///     there or on its way: it stays stopped, the reason of the failure says so. The same when its number is not proven to be still its own.
    /// </summary>
    private async Task StartAgainAsync(Attempt attempt)
    {
        var (source, destination, vmId, ct) = (attempt.Source, attempt.Destination, attempt.Guest.VmId, CancellationToken.None);
        attempt.Unproven = null;
        if (!attempt.Stopped || attempt.Copied || attempt.CopyLost)
            return;
        try
        {
            // A backup that goes on needs it stopped, "Resume" waits for it.
            if (attempt.BackupTask is { } backup && await EndOfAsync(source, backup, ct) == TaskEnd.Running)
                return;
            attempt.BackupTask = null;
            if (attempt.CopyTask is { } copy && await EndOfAsync(destination, copy, ct) != TaskEnd.Badly)
                return;
            inventory.Invalidate(destination.Id);
            // Number taken: by another VM (restore refused), or by what this move left there.
            if ((await VmIdOwnersAsync(destination, ct)).ContainsKey(attempt.TargetVmId)
                && (attempt.Ordered || SameMachine(attempt.Guest.Type, await guests.GetRawConfigAsync(source.Id, vmId, ct),
                    await guests.GetRawConfigAsync(destination.Id, attempt.TargetVmId, ct))))
                return;
            // A copy takes hours: the VM may have been deleted meanwhile, and its number given to another one.
            inventory.Invalidate(source.Id);
            attempt.Unproven = await UnprovenAsync(attempt, ct);
            if (attempt.Unproven is not null)
            {
                logger.LogWarning("Move: {Guest} not started again in {Datacenter}: {Reason}", attempt.Guest.Name, source.Name, attempt.Unproven);
                return;
            }

            var current = await inventory.FindFreshGuestAsync(source.Id, vmId, ct);
            if (!current.Guest.IsStopped || current.Guest.Lock is { Length: > 0 })
                return;
            await WaitAsync(await guests.PowerAsync(source.Id, vmId, PowerAction.Start, attempt.User, ct), F(Messages.Relocation_Step_StartOriginal, source.Name), ct);
            // Under HA, the end of the task only says that the request was passed on. Not seen running: its note stays, Health says it.
            if (!await SeenRunningAsync(source.Id, vmId, ct))
                return;
            attempt.Stopped = false;
            await ForgetStopAsync(source.Id, vmId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Déménager : {Guest} pas rallumée à {Datacenter}", attempt.Guest.Name, source.Name);
        }
    }

    /// <summary>Why the VM that has the number now is not proven to be the original read at the start of the move; null: it is.</summary>
    private async Task<string?> UnprovenAsync(Attempt attempt, CancellationToken ct)
    {
        var gone = F(Messages.Error_Guest_NotFound, attempt.Guest.VmId, attempt.Source.Name);
        if (attempt.Original is not { } original)
            return gone;
        try
        {
            return await guests.EnsureSameGuestAsync(original, ct) == GuestIdentityMatch.Same ? null : gone;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    ///     The answer to a change was lost (timeout, link cut): it may be done, or running. Refused by Proxmox or by wilco, or certificate refused: not done.
    /// </summary>
    private static bool AnswerLost(ApiException ex) => ex is UnknownOutcomeException or ProxmoxApiException { Tls: false, ProxmoxStatus: null or >= 596 };

    /// <summary>State of a VM read live: the list of the cluster shows a start, a stop or the end of a migration a little late.</summary>
    private async Task<string> LiveStatusAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        return status.Status ?? context.Guest.Status;
    }

    /// <summary>State read now, a pause and a copy that waits for its end included.</summary>
    private async Task<string?> LiveAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        return GuestFacts.EffectiveStatus(status.Status ?? context.Guest.Status, status.QmpStatus);
    }

    /// <summary>"Resume" after an error (Done): the VM starts again from where it stopped; nothing to do after a success.</summary>
    private async Task RetryAsync(Attempt attempt, CancellationToken ct)
    {
        if (!attempt.Failed)
            return;
        attempt.Failed = false;
        try
        {
            await RunGuestAsync(attempt, null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var stopped = attempt.Stopped || attempt.Whole;
            var where = await FailedAsync(attempt, ex);
            if (stopped && WasInterrupted(attempt, ex))
                throw ApiException.InvalidState(where);
            throw;
        }
    }

    private async Task RunGuestAsync(Attempt attempt, JobStepContext? context, CancellationToken ct)
    {
        // Writes on arrival under the arming kept for this job, like those of the departure (the engine only keeps the job's datacenter).
        if (context is not null)
            arming.HoldForJob(context.JobId, attempt.User.ArmingId, attempt.Destination);
        Task Report(string message) => attempt.Followed?.ReportAsync(message) ?? Task.CompletedTask;
        var (source, destination, vmId) = (attempt.Source, attempt.Destination, attempt.Guest.VmId);
        var row = await store.UpdateAsync(attempt.RowId, r =>
        {
            if (r.State is not (RelocationState.Returned or RelocationState.Deleted))
                (r.State, r.Reason, r.FinishedAt, r.ReminderAt) = (RelocationState.Running, null, null, null);
        }, ct);
        // Step run again after "Back" or the deletion of the original: that move is over.
        if (row?.State != RelocationState.Running)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotKept, ObjectList.Block([attempt.Guest.Name])));

        if (!attempt.Copied && await CopiedMeanwhileAsync(attempt, ct))
            attempt.Copied = true;
        if (!attempt.Copied)
        {
            await EnsureArrivalFreeAsync(attempt, ct);
            attempt.Ordered = attempt.CopyLost = false;
            // Awaited before the VM is even looked at: Proxmox shows a stopped VM as running while it backs it up.
            if (attempt.BackupTask is { } backup)
                await AwaitEndAsync(source, backup, ct);
            attempt.BackupTask = null;
            inventory.Invalidate(source.Id);
            // Resume after a shutdown done by the PBS: the original is seen stopped, it was running (the copy will be started). With a direct link,
            // the state read again is authoritative (a VM stopped by hand before "Resume" arrives stopped).
            var running = await LiveAsync(source.Id, vmId, ct) is GuestStatuses.Running or GuestStatuses.Paused;
            attempt.WasRunning = running || (attempt.Mode == RelocationMode.Pbs && attempt.WasRunning);
            attempt.Node ??= await LeastLoadedAsync(destination, attempt.Guest.Type == GuestType.Qemu, attempt.Storage, ct);
            await store.UpdateAsync(attempt.RowId, r => (r.DestinationNode, r.Interrupted) = (attempt.Node, attempt.Mode == RelocationMode.Pbs && attempt.WasRunning), ct);
            // Read again: the job may have waited for hours, or be resumed after a change.
            var moved = await clients.MovedConfigAsync(await inventory.FindGuestAsync(source.Id, vmId, ct), ct);
            if (RelocationSafetyRules.RootOnly(attempt.Guest.Type, moved, attempt.Mode == RelocationMode.Pbs) is { Count: > 0 } root)
                throw ApiException.InvalidState(F(Messages.Relocation_Refusal_RootOnly, ObjectList.Block(root)));
            if (attempt.Mode == RelocationMode.Direct)
                await CopyDirectAsync(attempt, Report, ct);
            else
                await CopyByPbsAsync(attempt, Report, ct);
            attempt.Copied = true;
        }

        await FinishAsync(attempt, Report, ct);
    }

    /// <summary>The last copy sent went to its end although its follow-up was lost: it is not sent twice. Still running: awaited.</summary>
    private async Task<bool> CopiedMeanwhileAsync(Attempt attempt, CancellationToken ct)
    {
        if (attempt.CopyTask is not { } task)
            return false;
        if (await AwaitEndAsync(attempt.Mode == RelocationMode.Direct ? attempt.Source : attempt.Destination, task, ct) == TaskEnd.Well)
            return true;
        attempt.CopyTask = null;
        return false;
    }

    private enum TaskEnd
    {
        Running,
        Well,

        /// <summary>Failed, or no longer known by Proxmox.</summary>
        Badly
    }

    private async Task<TaskEnd> EndOfAsync(DatacenterRecord datacenter, string task, CancellationToken ct)
    {
        if (!Upid.TryParse(task, out var upid))
            return TaskEnd.Badly;
        var reader = clients.CreateReader(datacenter);
        PveTaskStatus status;
        try
        {
            status = await reader.GetAsync<PveTaskStatus>($"nodes/{reader.Connection.TaskNode(upid.Node)}/tasks/{Uri.EscapeDataString(task)}/status", ct: ct);
        }
        catch (ProxmoxApiException ex) when (TaskNodeWaitRules.Classify(false, ex.ProxmoxStatus, ex.Message, ex.TechnicalDetails) == TaskReadFailure.TaskMissing)
        {
            return TaskEnd.Badly;
        }

        var state = TaskStateMapper.From(status.Status, status.ExitStatus);
        return TaskExitRules.Succeeded(state, status.ExitStatus) ? TaskEnd.Well : state == TaskState.Running ? TaskEnd.Running : TaskEnd.Badly;
    }

    private async Task<TaskEnd> AwaitEndAsync(DatacenterRecord datacenter, string task, CancellationToken ct)
    {
        while (true)
        {
            var end = await EndOfAsync(datacenter, task, ct);
            if (end != TaskEnd.Running)
                return end;
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.PollReadSeconds))), time, ct);
        }
    }

    /// <summary>Last tasks of a VM that the online nodes remember, of these types.</summary>
    private async Task<IReadOnlyList<PveTaskListItem>> TasksOfAsync(DatacenterRecord datacenter, int vmId, IReadOnlyCollection<string> types, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var tasks = new List<PveTaskListItem>();
        foreach (var node in (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online))
        {
            tasks.AddRange((await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node.Name)}/tasks", new Dictionary<string, string?>
            {
                ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture), ["source"] = "all", ["limit"] = "500"
            }, ct)).Where(t => t.Type is { } type && types.Contains(type)));
        }

        return tasks;
    }

    /// <summary>What would stop the copy on arrival, seen before the original is touched: number taken, address taken since the launch.</summary>
    private async Task EnsureArrivalFreeAsync(Attempt attempt, CancellationToken ct)
    {
        var (destination, guest) = (attempt.Destination, attempt.Guest);
        inventory.Invalidate(destination.Id);
        if (RelocationRules.VmIdRefusal(attempt.TargetVmId, destination.Name, await VmIdOwnersAsync(destination, ct), null) is { } refusal)
        {
            throw ApiException.Conflict(await IsOwnCopyAsync(attempt.Source, guest.VmId, guest.Type, destination, attempt.TargetVmId, ct)
                ? await OwnCopyRefusalAsync(attempt.Source, guest.VmId, guest.Name, destination, attempt.TargetVmId, ct)
                : F(Messages.Relocation_Error_Ip, guest.Name, refusal));
        }

        await EnsureAddressesFreeAsync(attempt, ct);
    }

    /// <summary>The addresses of the VM were free at the launch, maybe hours ago: read again, nobody else on arrival took one since.</summary>
    private async Task EnsureAddressesFreeAsync(Attempt attempt, CancellationToken ct)
    {
        var chosen = attempt.Nics.Any(n => n.NewIp is not null);
        if (!chosen && attempt.Nics.All(n => n.KeptIp is null))
            return;
        await network.RefreshDatacenterQuietlyAsync(attempt.Destination);
        var facts = chosen ? await network.GetSureFactsAsync(attempt.Destination, ct) : await FactsAsync(attempt.Destination, ct);
        if (facts is not null && TakenAddress(attempt.Nics.Select(n => n.NewIp ?? n.KeptIp), facts, attempt.TargetVmId, attempt.Destination.Name) is { } taken)
            throw ApiException.Conflict(F(Messages.Relocation_Error_Ip, attempt.Guest.Name, taken));
    }

    private async Task CopyDirectAsync(Attempt attempt, Func<string, Task> report, CancellationToken ct)
    {
        var destination = attempt.Destination;
        var nodes = await inventory.GetNodesAsync(destination, ct);
        var node = nodes.FirstOrDefault(n => n.Name == attempt.Node && n.Online)
                   ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_Node, attempt.Node, destination.Name));
        var api = new Uri(destination.ApiUrl);
        var host = string.IsNullOrWhiteSpace(node.Ip) ? api.Host : node.Ip;
        var fingerprint = host == api.Host && destination.TlsFingerprint is { Length: > 0 } pinned ? pinned : await FingerprintAsync(destination, node.Name, ct);
        var endpoint = RelocationRules.Endpoint(host, api.IsDefaultPort && api.Scheme == Uri.UriSchemeHttps ? RelocationRules.DefaultPort : api.Port,
            destination.TokenId, destination.TokenSecret, fingerprint);
        var bridges = RelocationRules.BridgeMap(attempt.Nics.Select(n => (n.SourceBridge, n.TargetBridge)));
        await report(attempt.WasRunning && attempt.Guest.Type == GuestType.Qemu ? Messages.Relocation_Step_Copy : Messages.Relocation_Step_CopyCold);
        attempt.Before = await RunsAsync(attempt, ct);
        var result = await guests.RemoteMigrateAsync(attempt.Source.Id, attempt.Guest.VmId,
            new RemoteMigrateRequest(endpoint, host, destination.Name, attempt.Storage, bridges, attempt.WasRunning, attempt.TargetVmId), attempt.User, ct);
        attempt.CopyTask = result.Upid;
        await WaitAsync(result, Messages.Relocation_Step_CopyCold, ct);
    }

    private async Task CopyByPbsAsync(Attempt attempt, Func<string, Task> report, CancellationToken ct)
    {
        var (source, destination, guest) = (attempt.Source, attempt.Destination, attempt.Guest);
        var pbs = attempt.Pbs ?? throw ApiException.InvalidState(Messages.Relocation_Detail_NoPbs);
        attempt.Original ??= await guests.CaptureIdentityAsync(source.Id, guest.VmId, ct);
        // Backed up again at each try: after a failed restore, the original may have worked since the previous backup.
        var left = RelocationSafetyRules.LeftByBackup(guest.Type, await guests.GetRawConfigAsync(source.Id, guest.VmId, ct));
        if (left.Count > 0)
            throw ApiException.InvalidState(F(Messages.Relocation_Refusal_NotBackedUp, ObjectList.Block(left)));
        // Read before the shutdown: a node that does not answer is seen while the original still runs.
        attempt.Before = await RunsAsync(attempt, ct);
        var current = await inventory.FindGuestAsync(source.Id, guest.VmId, ct);
        if (current.Guest.IsRunning || current.Guest.IsPaused)
        {
            await guests.EnsureBackupRoomAsync(source.Id, guest.VmId, pbs.Source, attempt.User, ct);
            await report(F(Messages.Relocation_Step_Shutdown, source.Name));
            await NoteStopAsync(source.Id, guest.VmId, ct);
            attempt.Stopped = true;
            await StopAsync(source.Id, guest.VmId, attempt.User, report, ct);
        }

        await report(F(Messages.Relocation_Step_Backup, pbs.Source));
        // The backup made = a volume that was not there before (never the node's clock compared with wilco's).
        backupLists.Invalidate(source.Id);
        var before = (await guests.GetAllBackupsAsync(source.Id, guest.VmId, ct)).Backups.Where(b => b.Storage == pbs.Source)
            .Select(b => b.VolId).ToHashSet(StringComparer.Ordinal);
        var known = await TasksOfAsync(source, guest.VmId, _Backups, ct);
        try
        {
            var backup = await guests.BackupAsync(source.Id, guest.VmId, new BackupRequest
            {
                Storage = pbs.Source, Mode = BackupMode.Stop, Notes = F(Messages.Relocation_Backup_Notes, destination.Name)
            }, attempt.User, ct);
            attempt.BackupTask = backup.Upid;
            await WaitAsync(backup, F(Messages.Relocation_Step_Backup, pbs.Source), ct);
        }
        catch (ApiException ex) when (attempt.BackupTask is null && AnswerLost(ex))
        {
            attempt.BackupTask = await SentBackupAsync(source, guest.VmId, known, ct);
            if (attempt.BackupTask is not { } sent || await AwaitEndAsync(source, sent, ct) != TaskEnd.Well)
                throw;
        }

        attempt.BackupTask = null;
        backupLists.Invalidate(source.Id);
        var made = (await guests.GetAllBackupsAsync(source.Id, guest.VmId, ct)).Backups.Where(b => b.Storage == pbs.Source && !before.Contains(b.VolId))
            .MaxBy(b => b.Created)
            ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_BackupMissing, guest.Name, pbs.Source));
        var volume = RelocationRules.TargetVolume(made.VolId, pbs.Source, pbs.Target)
                     ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_BackupMissing, guest.Name, pbs.Target));
        await report(F(Messages.Relocation_Step_Restore, destination.Name));
        attempt.Ordered = attempt.CopyLost = true;
        OperationResult restore;
        try
        {
            restore = await guests.RelocationRestoreAsync(destination.Id, attempt.Node!, guest.Type, attempt.TargetVmId, guest.Name, volume, attempt.Storage,
                attempt.User, ct);
        }
        catch (ApiException ex) when (!AnswerLost(ex))
        {
            attempt.Ordered = attempt.CopyLost = false;
            throw;
        }

        attempt.CopyTask = restore.Upid;
        attempt.CopyLost = false;
        await WaitAsync(restore, F(Messages.Relocation_Step_Restore, destination.Name), ct);
    }

    private static readonly string[] _Backups = ["vzdump"];

    /// <summary>
    ///     The answer of the backup was lost: it is the task that was not there before, which appears a moment after its launch. None: it was not sent.
    /// </summary>
    private async Task<string?> SentBackupAsync(DatacenterRecord datacenter, int vmId, IReadOnlyList<PveTaskListItem> known, CancellationToken ct)
    {
        for (var look = 0; look < 5; look++)
        {
            if (look > 0)
                await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
            var ours = (await TasksOfAsync(datacenter, vmId, _Backups, ct)).Where(t => known.All(k => k.Upid != t.Upid)).MaxBy(t => t.StartTime);
            if (ours is not null)
                return ours.Upid;
        }

        return null;
    }

    /// <summary>
    ///     Before anything is written on arrival: the VM with the number is the copy, every disk of the original is there, at least as large,
    ///     and the original has not been started again meanwhile (two VMs with the same addresses, data that part).
    /// </summary>
    /// <returns>Configuration of the original.</returns>
    private async Task<IReadOnlyDictionary<string, string>> EnsureCompleteAsync(Attempt attempt, IReadOnlyDictionary<string, string> arrived, CancellationToken ct)
    {
        var type = attempt.Guest.Type;
        var original = await guests.GetRawConfigAsync(attempt.Source.Id, attempt.Guest.VmId, ct);
        if (!SameMachine(type, original, arrived))
            throw ApiException.InvalidState(F(Messages.Relocation_Error_NotCopy, attempt.Guest.Name, attempt.Source.Name, attempt.Destination.Name));
        // Before the reading: what starts during it counts as later.
        var at = time.GetUtcNow();
        await EnsureOriginalStoppedAsync(attempt, ct);
        await EnsureNotRunSinceCopyAsync(attempt, ct);
        var missing = RelocationSafetyRules.MissingOnArrival(GuestConfigParser.Parse(type, original).Disks, GuestConfigParser.Parse(type, arrived).Disks);
        if (missing.Count > 0)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_DisksMissing, ObjectList.Block(missing), attempt.Destination.Name));
        attempt.ComparedAt = at;
        return original;
    }

    /// <summary>After one of these tasks, the disks of the VM are no longer those of its copy.</summary>
    private static readonly string[] _Runs =
        ["qmstart", "qmresume", "qmreboot", "qmrollback", "qmrestore", "qmcreate", "vzstart", "vzresume", "vzreboot", "vzrollback", "vzrestore", "vzcreate"];

    private async Task<Runs> RunsAsync(Attempt attempt, CancellationToken ct)
    {
        var at = time.GetUtcNow();
        var nodes = (await inventory.GetNodesAsync(attempt.Source, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var tasks = await TasksOfAsync(attempt.Source, attempt.Guest.VmId, _Runs, ct);
        return new Runs(at, nodes, tasks.Select(t => t.Upid ?? "").ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    ///     The original has not run since its copy was taken: otherwise the copy misses what it wrote, and would replace it. A node read then and silent
    ///     now: refused, it may have run there. A node that came back since: only what it ran after the copy counts.
    /// </summary>
    private async Task EnsureNotRunSinceCopyAsync(Attempt attempt, CancellationToken ct)
    {
        if (attempt.Before is not { } before)
            return;
        var (source, name) = (attempt.Source, attempt.Guest.Name);
        inventory.Invalidate(source.Id);
        var nodes = await inventory.GetNodesAsync(source, ct);
        if (nodes.FirstOrDefault(n => !n.Online && before.Nodes.Contains(n.Name)) is { } silent)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_RunsUnread, name, silent.Name, source.Name));
        var ran = (await TasksOfAsync(source, attempt.Guest.VmId, _Runs, ct)).Any(t => t.Upid is { } upid && !before.Tasks.Contains(upid)
            && ((Upid.TryParse(upid, out var task) && before.Nodes.Contains(task.Node)) || t.StartTime is not { } started || started >= before.At.ToUnixTimeSeconds()));
        if (ran)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_RanSince, name, source.Name));
    }

    /// <summary>The original does not run: never the two together, with the same addresses.</summary>
    private async Task EnsureOriginalStoppedAsync(Attempt attempt, CancellationToken ct)
    {
        if (await LiveStatusAsync(attempt.Source.Id, attempt.Guest.VmId, ct) == GuestStatuses.Running)
            throw ApiException.InvalidState(F(Messages.Relocation_Error_KeptRunning, attempt.Guest.Name, attempt.Source.Name));
    }

    /// <summary>
    ///     Start with the node ("onboot") given or taken away; nothing if it is already so, or if the VM is locked (Proxmox then refuses the
    ///     change, and the start as well).
    /// </summary>
    private async Task SetOnbootAsync(string datacenterId, int vmId, bool wanted, AppUser user, CancellationToken ct)
    {
        inventory.Invalidate(datacenterId);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Lock is { Length: > 0 } || StartsWithNode(await guests.GetRawConfigAsync(datacenterId, vmId, ct)) == wanted)
            return;
        await WaitAsync(await guests.RelocationNetworkAsync(datacenterId, vmId, new Dictionary<string, string?> { ["onboot"] = wanted ? "1" : "0" }, user, ct),
            context.Guest.Name, ct);
    }

    internal static bool StartsWithNode(IReadOnlyDictionary<string, string> raw) => raw.GetValueOrDefault("onboot") == "1";

    /// <summary>On arrival: network cards on their network, new address (cloud-init, a container's card), restart or start.</summary>
    private async Task FinishAsync(Attempt attempt, Func<string, Task> report, CancellationToken ct)
    {
        var (destination, guest) = (attempt.Destination, attempt.Guest);
        inventory.Invalidate(destination.Id);
        var arrived = await inventory.FindGuestAsync(destination.Id, attempt.TargetVmId, ct);
        var raw = await guests.GetRawConfigAsync(destination.Id, attempt.TargetVmId, ct);
        var original = await EnsureCompleteAsync(attempt, raw, ct);
        attempt.Whole = true;
        // The original no longer starts with its node, beside its copy: the copy has this setting, "Back" gives it back.
        if (StartsWithNode(original))
            await SetOnbootAsync(attempt.Source.Id, guest.VmId, false, attempt.User, ct);
        var lxc = guest.Type == GuestType.Lxc;
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var newIp = attempt.Nics.FirstOrDefault(n => n.NewIp is not null);
        foreach (var nic in attempt.Nics)
        {
            if (!raw.TryGetValue(nic.Key, out var value))
                continue;
            var parsed = GuestConfigParser.ParseNetwork(guest.Type, nic.Key, value);
            var prefix = RelocationRules.PrefixOf(nic.Network);
            var ipCidr = lxc && nic.NewIp is not null && prefix is { } p ? $"{nic.NewIp}/{p.ToString(CultureInfo.InvariantCulture)}" : null;
            if (parsed.Bridge != nic.TargetBridge || parsed.VlanTag != nic.TargetTag || ipCidr is not null)
                changes[nic.Key] = RelocationRules.NetValue(value, nic.TargetBridge, nic.TargetTag, ipCidr, nic.Gateway);
            if (!lxc && guest.AutoIp && nic.NewIp is not null && prefix is { } q)
                changes["ipconfig" + nic.Key[3..]] = RelocationRules.IpConfig(nic.NewIp, q, nic.Gateway);
        }

        // The list may be late on a copy that has just taken over: asked to the VM itself, otherwise its start is refused as already done.
        var running = arrived.Guest.IsRunning || await LiveStatusAsync(destination.Id, attempt.TargetVmId, ct) == GuestStatuses.Running;
        // A copy that already runs with its kept address has nothing left to check.
        if (newIp is not null || (!running && attempt.WasRunning))
            await EnsureAddressesFreeAsync(attempt, ct);
        if (changes.Count > 0)
        {
            await report(F(Messages.Relocation_Step_Network, destination.Name));
            await WaitAsync(await guests.RelocationNetworkAsync(destination.Id, attempt.TargetVmId, changes, attempt.User, ct),
                F(Messages.Relocation_Step_Network, destination.Name), ct);
        }

        var interrupted = attempt.Mode == RelocationMode.Pbs && attempt.WasRunning;
        if (running && !lxc && guest.AutoIp && newIp is not null)
        {
            // New address through cloud-init: taken at restart (outage of about a minute).
            await report(F(Messages.Relocation_Step_Reboot, destination.Name, newIp.NewIp));
            // Not back from it: "Back" knows that it ran, Health that it is off.
            await NoteStopAsync(destination.Id, attempt.TargetVmId, ct);
            await WaitAsync(await guests.PowerAsync(destination.Id, attempt.TargetVmId, PowerAction.Reboot, attempt.User, ct),
                F(Messages.Relocation_Step_Reboot, destination.Name, newIp.NewIp), ct);
            // The task of the restart ends once the VM is stopped, a task of its own starts it again: read, never assumed.
            if (!await SeenRunningAsync(destination.Id, attempt.TargetVmId, ct))
                throw ApiException.InvalidState(F(Messages.Relocation_Error_NotBack, guest.Name, destination.Name));
            await ForgetStopAsync(destination.Id, attempt.TargetVmId);
            interrupted = true;
        }
        else if (!running && attempt.WasRunning)
        {
            await EnsureOriginalStoppedAsync(attempt, ct);
            await report(F(Messages.Relocation_Step_Start, destination.Name));
            await WaitAsync(await guests.PowerAsync(destination.Id, attempt.TargetVmId, PowerAction.Start, attempt.User, ct),
                F(Messages.Relocation_Step_Start, destination.Name), ct);
            if (!await SeenRunningAsync(destination.Id, attempt.TargetVmId, ct))
                throw ApiException.InvalidState(F(Messages.Relocation_Error_NotStarted, guest.Name, destination.Name));
            await ForgetStopAsync(destination.Id, attempt.TargetVmId);
        }

        var now = time.GetUtcNow();
        var compared = attempt.ComparedAt ?? now;
        var manual = newIp is not null && !guest.AutoIp;
        await store.UpdateAsync(attempt.RowId, r =>
        {
            r.State = RelocationState.Done;
            r.Reason = null;
            // From this moment, a start of the original keeps it from being deleted.
            r.FinishedAt = compared;
            r.ReminderAt = now.AddDays(ReminderDays);
            r.ReminderSentAt = null;
            r.DestinationNode = arrived.Guest.Node;
            r.NewIp = newIp?.NewIp;
            r.NewNetwork = newIp?.Network;
            r.NewGateway = newIp?.Gateway;
            r.ManualIp = manual;
            r.Interrupted = interrupted;
        }, CancellationToken.None);
        // The original is the kept VM from now on: off on purpose.
        await ForgetStopAsync(attempt.Source.Id, guest.VmId);
        inventory.Invalidate(attempt.Source.Id);
        var at = TimeZoneInfo.ConvertTime(now, time.LocalTimeZone).ToString("HH:mm", CultureInfo.CurrentCulture);
        await report(manual
            ? F(Messages.Relocation_Step_DoneManual, destination.Name, at, newIp!.NewIp)
            : F(Messages.Relocation_Step_Done, destination.Name, at));
    }

    /// <summary>Least loaded node of the arrival among those carrying the chosen (active) storage, with KVM for a VM.</summary>
    private async Task<string?> LeastLoadedAsync(DatacenterRecord destination, bool qemu, string storage, CancellationToken ct)
    {
        var carriers = (await inventory.GetStoragesAsync(destination, ct)).Where(s => s.Storage == storage && s.Active).Select(s => s.Node)
            .ToHashSet(StringComparer.Ordinal);
        return RelocationRules.LeastLoaded((await inventory.GetNodesAsync(destination, ct)).Where(n => carriers.Contains(n.Name))
                   .Select(n => (n.Name, n.Online, n.MemUsed, n.MemTotal)), qemu ? await maintenances.NoKvmNodesAsync(destination, ct) : null)
               ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_Node, "—", destination.Name));
    }

    /// <summary>Certificate fingerprint of the arrival node's API (null if unreadable: Proxmox will check the chain).</summary>
    private async Task<string?> FingerprintAsync(DatacenterRecord destination, string node, CancellationToken ct)
    {
        try
        {
            var certificates = await clients.CreateReader(destination).GetAsync<List<PveCertificate>>($"nodes/{Uri.EscapeDataString(node)}/certificates/info", ct: ct);
            return RelocationRules.Fingerprint(certificates.Select(c => (c.Filename, c.Fingerprint)));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Déménager : certificat de {Node} ({Datacenter}) illisible ({Message})", node, destination.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Launched task awaited; on failure, its reason ("62 %: link cut") makes the step fail.</summary>
    private async Task WaitAsync(OperationResult result, string what, CancellationToken ct)
    {
        if (result.Upid is not { } upid)
            return;
        var task = await tracker.WaitAsync(upid, ct);
        if (task.State is not (TaskState.Ok or TaskState.Warning))
            throw ApiException.InvalidState(F(Messages.Relocation_Error_Task, what, task.ExitStatus ?? task.State.ToString()));
    }

    /// <summary>VM read as running, at most for the "Clean shutdown of a VM" delay; false: it does not run.</summary>
    private async Task<bool> SeenRunningAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(Entities.Settings.OperationsSettings.ShutdownTimeoutSeconds));
        while (await LiveAsync(datacenterId, vmId, ct) != GuestStatuses.Running)
        {
            if (time.GetUtcNow() >= deadline)
                return false;
            await Task.Delay(TimeSpan.FromSeconds(2), time, ct);
        }

        return true;
    }

    /// <summary>Noted in the database before a stop: after a restart of wilco, Health still says this VM is off, and "Back" still knows that its copy ran.</summary>
    private async Task NoteStopAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var guest = (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest;
        await stops.AddAsync(new GuestStopRecord(datacenterId, vmId, guest.Name, guest.Node, ArmingService.CurrentJobId, time.GetUtcNow()), ct);
    }

    /// <summary>VM started again, or kept off on purpose: its note goes away; a database error does not undo what is done.</summary>
    private async Task ForgetStopAsync(string datacenterId, int vmId)
    {
        try
        {
            await stops.CloseAsync(datacenterId, vmId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Move: note of the stopped VM {VmId} not removed", vmId);
        }
    }

    /// <summary>
    ///     Clean shutdown, otherwise forced (VM paused, clean shutdown failed), and only over once the VM is seen stopped: under HA, the end of the task only
    ///     says that the request was passed on. Still running: refused, nothing that follows may start its twin. A forced stop is said on the step.
    /// </summary>
    private async Task StopAsync(string datacenterId, int vmId, AppUser user, Func<string, Task> report, CancellationToken ct)
    {
        try
        {
            var shutdown = await guests.PowerAsync(datacenterId, vmId, PowerAction.Shutdown, user, ct);
            if ((shutdown.Upid is not { } upid || TaskExitRules.ShutdownMayFollow(await tracker.WaitAsync(upid, ct))) && await SeenStoppedAsync())
                return;
        }
        catch (UnknownOutcomeException)
        {
            // Answer lost: the clean shutdown may be under way, it keeps its whole delay before the stop is forced.
            if (await SeenStoppedAsync())
                return;
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            // Clean shutdown impossible in the current state (paused): forced stop.
        }

        var current = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        if (current.Guest.IsStopped)
            return;
        await report(F(Messages.GuestDelete_Forced, current.Guest.Name));
        // Forced stop retried as for deletion ("Deletion: forced stop attempts" setting).
        var attempts = GuestDeleteRules.ForcedStopAttempts(settings.GetInteger(Entities.Settings.OperationsSettings.DeleteStopAttempts));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await WaitAsync(await guests.PowerAsync(datacenterId, vmId, PowerAction.Stop, user, ct), current.Guest.Name, ct);
                if (await SeenStoppedAsync())
                    return;
                throw ApiException.InvalidState(F(Messages.Relocation_Error_StillRunning, current.Guest.Name, current.Datacenter.Name));
            }
            catch (ApiException) when (GuestDeleteRules.NextStop(attempt, attempts, false) == StopDecision.Retry)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(Entities.Settings.OperationsSettings.DeleteStopRetryPauseSeconds))), time, ct);
            }
        }

        // Read again, at most for the "Clean shutdown of a VM" delay; false: it still runs.
        async Task<bool> SeenStoppedAsync()
        {
            var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(Entities.Settings.OperationsSettings.ShutdownTimeoutSeconds));
            while (!(await inventory.FindFreshGuestAsync(datacenterId, vmId, ct)).Guest.IsStopped)
            {
                if (time.GetUtcNow() >= deadline)
                    return false;
                await Task.Delay(TimeSpan.FromSeconds(2), time, ct);
            }

            return true;
        }
    }
}
