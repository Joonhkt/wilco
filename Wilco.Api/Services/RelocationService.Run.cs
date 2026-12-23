using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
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

                    list.Add(new NicPlan(nic.Key, nic.Bridge ?? "", nic.TargetNetwork!, TargetTagOf(nic, networks), null, null, null));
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

        if (choices.Count > 0)
        {
            var facts = await network.GetSureFactsAsync(destination, ct);
            if (Verdicts(choices, facts, destination.Name, names, IpRange).FirstOrDefault(v => v.Refusal is not null) is { } refused)
                throw ApiException.Validation(F(Messages.Relocation_Error_Ip, names[refused.VmId], refused.Refusal));
        }

        // Number of each VM on arrival (the same by default): free on arrival, never twice; otherwise refused with its reason.
        var owners = await VmIdOwnersAsync(destination, ct);
        var targetIds = moving.ToDictionary(g => g.VmId, g => request.VmIds.FirstOrDefault(v => v.VmId == g.VmId)?.TargetVmId ?? g.VmId);
        foreach (var guest in moving)
        {
            var id = targetIds[guest.VmId];
            var twice = moving.FirstOrDefault(o => o.VmId != guest.VmId && targetIds[o.VmId] == id);
            if (RelocationRules.VmIdRefusal(id, destination.Name, owners, twice?.Name) is { } refusal)
            {
                var message = F(Messages.Relocation_Error_Ip, guest.Name, refusal);
                throw owners.ContainsKey(id) || twice is not null ? ApiException.Conflict(message) : ApiException.Validation(message);
            }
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

        foreach (var row in rows)
            await store.UpdateAsync(row.Id, r => r.JobId = job.Id, CancellationToken.None);
        return job;
    }


    /// <summary>Tag kept on arrival: only when the card stays on a bridge with the same name (not on a VNet, which carries the VLAN).</summary>
    private static int? TargetTagOf(RelocationNicDto nic, IReadOnlyList<NetworkVnetNetwork> networks) =>
        nic.TargetNetwork == nic.Bridge && networks.All(n => n.Vnet.Name != nic.TargetNetwork) ? nic.Vlan : null;

    /// <summary>Storage of the first disk (space the original keeps).</summary>
    private static string? MainStorage(IReadOnlyDictionary<string, string> raw, GuestType type) =>
        GuestConfigParser.Parse(type, raw).Disks.FirstOrDefault(d => d is { IsCdrom: false, IsCloudInit: false, IsUnused: false })?.Storage;

    // ============================================================================ course of one VM

    /// <summary>
    ///     Step of one VM. An error stops the step "pending" with its reason and the place where the VM is: "Resume" (Done)
    ///     resumes where it stopped (<see cref="RetryAsync" />), "Leave" (Skip) leaves it where it is.
    /// </summary>
    private async Task<string?> RunStepAsync(Attempt attempt, JobStepContext context, CancellationToken ct)
    {
        try
        {
            await RunGuestAsync(attempt, context, ct);
            return null;
        }
        catch (Exception ex) when (ex is not JobManualActionRequiredException && !(ex is OperationCanceledException && context.Interrupted.IsCancellationRequested))
        {
            attempt.Failed = true;
            var reason = ex.Message;
            var where = attempt.Copied
                ? F(Messages.Relocation_Failed_AtDestination, reason, attempt.Guest.Name, attempt.Destination.Name)
                : F(attempt.Guest.Running && attempt.Mode == RelocationMode.Direct
                    ? Messages.Relocation_Failed_KeptRunning : Messages.Relocation_Failed_Kept, reason, attempt.Guest.Name, attempt.Source.Name);
            await store.UpdateAsync(attempt.RowId, r => (r.State, r.Reason) = (RelocationState.Failed, where), CancellationToken.None);
            logger.LogWarning("Déménager {Guest} vers {Destination} arrêté : {Reason}", attempt.Guest.Name, attempt.Destination.Name, reason);
            throw new JobManualActionRequiredException(new JobManualAction(where));
        }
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
        catch (Exception ex)
        {
            await store.UpdateAsync(attempt.RowId, r => (r.State, r.Reason, r.FinishedAt) = (RelocationState.Failed, ex.Message, time.GetUtcNow()),
                CancellationToken.None);
            throw;
        }
    }

    private async Task RunGuestAsync(Attempt attempt, JobStepContext? context, CancellationToken ct)
    {
        // Writes on arrival under the arming kept for this job, like those of the departure (the engine only keeps the job's datacenter).
        if (context is not null)
            arming.HoldForJob(context.JobId, attempt.User.ArmingId, attempt.Destination);
        Task Report(string message) => context?.ReportAsync(message) ?? Task.CompletedTask;
        var (source, destination, vmId) = (attempt.Source, attempt.Destination, attempt.Guest.VmId);
        await store.UpdateAsync(attempt.RowId, r => (r.State, r.Reason) = (RelocationState.Running, null), ct);

        if (!attempt.Copied)
        {
            var current = await inventory.FindGuestAsync(source.Id, vmId, ct);
            // Resume after a shutdown done by the PBS: the original is seen stopped, it was running (the copy will be started). With a direct link,
            // the state read again is authoritative (a VM stopped by hand before "Resume" arrives stopped).
            var running = current.Guest.IsRunning || current.Guest.IsPaused;
            attempt.WasRunning = running || (attempt.Mode == RelocationMode.Pbs && attempt.WasRunning);
            attempt.Node ??= await LeastLoadedAsync(destination, attempt.Guest.Type == GuestType.Qemu, attempt.Storage, ct);
            await store.UpdateAsync(attempt.RowId, r => (r.DestinationNode, r.Interrupted) = (attempt.Node, attempt.Mode == RelocationMode.Pbs && attempt.WasRunning), ct);
            if (attempt.Mode == RelocationMode.Direct)
                await CopyDirectAsync(attempt, Report, ct);
            else
                await CopyByPbsAsync(attempt, Report, ct);
            attempt.Copied = true;
        }

        await FinishAsync(attempt, Report, ct);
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
        await report(attempt.WasRunning ? Messages.Relocation_Step_Copy : Messages.Relocation_Step_CopyCold);
        var result = await guests.RemoteMigrateAsync(attempt.Source.Id, attempt.Guest.VmId,
            new RemoteMigrateRequest(endpoint, host, destination.Name, attempt.Storage, bridges, attempt.WasRunning, attempt.TargetVmId), attempt.User, ct);
        await WaitAsync(result, Messages.Relocation_Step_CopyCold, ct);
    }

    private async Task CopyByPbsAsync(Attempt attempt, Func<string, Task> report, CancellationToken ct)
    {
        var (source, destination, guest) = (attempt.Source, attempt.Destination, attempt.Guest);
        var pbs = attempt.Pbs ?? throw ApiException.InvalidState(Messages.Relocation_Detail_NoPbs);
        if (attempt.Volume is null)
        {
            var current = await inventory.FindGuestAsync(source.Id, guest.VmId, ct);
            if (current.Guest.IsRunning || current.Guest.IsPaused)
            {
                await report(F(Messages.Relocation_Step_Shutdown, source.Name));
                await StopAsync(source.Id, guest.VmId, attempt.User, ct);
            }

            await report(F(Messages.Relocation_Step_Backup, pbs.Source));
            // The backup made = a volume that was not there before (never the node's clock compared with wilco's).
            backupLists.Invalidate(source.Id);
            var before = (await guests.GetBackupsAsync(source.Id, guest.VmId, ct)).Backups.Where(b => b.Storage == pbs.Source)
                .Select(b => b.VolId).ToHashSet(StringComparer.Ordinal);
            var backup = await guests.BackupAsync(source.Id, guest.VmId, new BackupRequest
            {
                Storage = pbs.Source, Mode = BackupMode.Stop, Notes = F(Messages.Relocation_Backup_Notes, destination.Name)
            }, attempt.User, ct);
            await WaitAsync(backup, F(Messages.Relocation_Step_Backup, pbs.Source), ct);
            backupLists.Invalidate(source.Id);
            var made = (await guests.GetBackupsAsync(source.Id, guest.VmId, ct)).Backups.Where(b => b.Storage == pbs.Source && !before.Contains(b.VolId))
                .MaxBy(b => b.Created)
                ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_BackupMissing, guest.Name, pbs.Source));
            attempt.Volume = RelocationRules.TargetVolume(made.VolId, pbs.Source, pbs.Target)
                             ?? throw ApiException.InvalidState(F(Messages.Relocation_Error_BackupMissing, guest.Name, pbs.Target));
        }

        await report(F(Messages.Relocation_Step_Restore, destination.Name));
        var restore = await guests.RelocationRestoreAsync(destination.Id, attempt.Node!, guest.Type, attempt.TargetVmId, guest.Name, attempt.Volume, attempt.Storage,
            attempt.User, ct);
        await WaitAsync(restore, F(Messages.Relocation_Step_Restore, destination.Name), ct);
    }

    /// <summary>On arrival: network cards on their network, new address (cloud-init, a container's card), restart or start.</summary>
    private async Task FinishAsync(Attempt attempt, Func<string, Task> report, CancellationToken ct)
    {
        var (destination, guest) = (attempt.Destination, attempt.Guest);
        inventory.Invalidate(destination.Id);
        var arrived = await inventory.FindGuestAsync(destination.Id, attempt.TargetVmId, ct);
        var raw = await guests.GetRawConfigAsync(destination.Id, attempt.TargetVmId, ct);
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

        if (changes.Count > 0)
        {
            await report(F(Messages.Relocation_Step_Network, destination.Name));
            await WaitAsync(await guests.RelocationNetworkAsync(destination.Id, attempt.TargetVmId, changes, attempt.User, ct),
                F(Messages.Relocation_Step_Network, destination.Name), ct);
        }

        var running = arrived.Guest.IsRunning;
        var interrupted = attempt.Mode == RelocationMode.Pbs && attempt.WasRunning;
        if (running && !lxc && guest.AutoIp && newIp is not null)
        {
            // New address through cloud-init: taken at restart (outage of about a minute).
            await report(F(Messages.Relocation_Step_Reboot, destination.Name, newIp.NewIp));
            await WaitAsync(await guests.PowerAsync(destination.Id, attempt.TargetVmId, PowerAction.Reboot, attempt.User, ct),
                F(Messages.Relocation_Step_Reboot, destination.Name, newIp.NewIp), ct);
            interrupted = true;
        }
        else if (!running && attempt.WasRunning)
        {
            await report(F(Messages.Relocation_Step_Start, destination.Name));
            await WaitAsync(await guests.PowerAsync(destination.Id, attempt.TargetVmId, PowerAction.Start, attempt.User, ct),
                F(Messages.Relocation_Step_Start, destination.Name), ct);
        }

        var now = time.GetUtcNow();
        var manual = newIp is not null && !guest.AutoIp;
        await store.UpdateAsync(attempt.RowId, r =>
        {
            r.State = RelocationState.Done;
            r.Reason = null;
            r.FinishedAt = now;
            r.ReminderAt = now.AddDays(ReminderDays);
            r.ReminderSentAt = null;
            r.DestinationNode = arrived.Guest.Node;
            r.NewIp = newIp?.NewIp;
            r.NewNetwork = newIp?.Network;
            r.NewGateway = newIp?.Gateway;
            r.ManualIp = manual;
            r.Interrupted = interrupted;
        }, CancellationToken.None);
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

    /// <summary>Clean shutdown, otherwise forced (VM paused, clean shutdown failed).</summary>
    private async Task StopAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        try
        {
            var shutdown = await guests.PowerAsync(datacenterId, vmId, PowerAction.Shutdown, user, ct);
            if (shutdown.Upid is { } upid && (await tracker.WaitAsync(upid, ct)).State is TaskState.Ok or TaskState.Warning)
                return;
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            // Clean shutdown impossible in the current state (paused): forced stop.
        }

        inventory.Invalidate(datacenterId);
        var current = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (!current.Guest.IsRunning && !current.Guest.IsPaused)
            return;
        // Forced stop retried as for deletion ("Deletion: forced stop attempts" setting).
        var attempts = GuestDeleteRules.ForcedStopAttempts(settings.GetInteger(Entities.Settings.OperationsSettings.DeleteStopAttempts));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await WaitAsync(await guests.PowerAsync(datacenterId, vmId, PowerAction.Stop, user, ct), current.Guest.Name, ct);
                return;
            }
            catch (ApiException) when (GuestDeleteRules.NextStop(attempt, attempts, false) == StopDecision.Retry)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(Entities.Settings.OperationsSettings.DeleteStopRetryPauseSeconds))), time, ct);
            }
        }
    }
}
