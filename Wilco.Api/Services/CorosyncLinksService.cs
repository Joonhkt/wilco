using System.Globalization;
using System.Text.Json;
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

public interface ICorosyncLinksService
{
    /// <summary>Corosync links of the cluster, quorum read right now, and what prevents touching them; nothing is modified.</summary>
    Task<CorosyncLinksDto> GetAsync(string datacenterId, CancellationToken ct);

    /// <summary>Modifies a link 1 to 7: one node at a time, quorum checked before and after each, automatic rollback if it drops.</summary>
    Task<JobDto> EditAsync(string datacenterId, CorosyncLinkEditRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes a link 1 to 7 (never link 0 nor the last reachable one): one write, quorum checked, automatic rollback.</summary>
    Task<JobDto> RemoveAsync(string datacenterId, CorosyncLinkRemoveRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Corosync links. "strong" action: a badly changed link loses the quorum. Invariants: link 0 is never
///     touched; all nodes online, full quorum and link 0 reachable from all before writing; each new address tested from
///     the other nodes; an address changes for a single node per write ("corosync-link-edit" verb of the SSH key, which rechecks the
///     file, waits for the quorum and rolls back by itself); after each node, the application re-reads the quorum and, if it dropped, puts
///     the old address back everywhere (reverse order); quorum lost: no more writes, the restore command is given. All the
///     steps are preconditions: a failed step stops the job, nothing is replayed.
/// </summary>
internal sealed class CorosyncLinksService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IJobRunner jobs,
    ISettingsService settings,
    TimeProvider time,
    ILogger<CorosyncLinksService> logger) : ICorosyncLinksService
{
    // Non-blocking subtask: all its steps are preconditions, a failed step stops the rest; the job then ends as
    // failed without waiting for a decision ("continue" would have nothing to run, and nothing is replayed).

    /// <summary>One run at a time: two clicks never start two link changes.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    /// <summary>Cluster state read right now (never the inventory cache: a node that left must be seen right away).</summary>
    private sealed record Facts(string ClusterName, bool? Quorate, IReadOnlySet<string> Online, IReadOnlyDictionary<string, int> Votes,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> Links, IReadOnlyDictionary<int, int?> Priorities, bool QDevice, JsonElement Nodes)
    {
        public int Expected => Votes.Values.Sum();
        public int Present => Votes.Where(v => Online.Contains(v.Key)).Sum(v => v.Value);
        public string Quorum => F(Messages.Corosync_Quorum, Present, Expected);
    }

    public async Task<CorosyncLinksDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var facts = await ReadAsync(datacenter, ct);
        var reachable = await ReachableAsync(datacenter, facts, ct);
        var outdated = await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, facts.Votes.Keys, NodeSshRules.CorosyncEditSince, ct);
        var nodes = facts.Votes.Keys.Order(StringComparer.Ordinal).ToList();
        return new CorosyncLinksDto
        {
            ClusterName = facts.ClusterName,
            Quorate = facts.Quorate == true,
            VotesPresent = facts.Present,
            VotesExpected = facts.Expected,
            VotesNeeded = facts.Expected / 2 + 1,
            QDevice = facts.QDevice,
            Nodes = [.. nodes.Select(n => new CorosyncLinkNodeDto(n, facts.Votes[n], facts.Online.Contains(n)))],
            Links = [.. facts.Links.OrderBy(l => l.Key).Select(l => new CorosyncLinkDto
            {
                Number = l.Key, Addresses = l.Value, Priority = facts.Priorities.GetValueOrDefault(l.Key), Reachable = reachable.GetValueOrDefault(l.Key),
                RemoveBlocked = RemovalText(CorosyncLinkRules.RemovalRefusal(l.Key, [.. facts.Links.Keys], reachable, nodes.Count), nodes.Count)
            })],
            Blocked = Blocked(datacenter, facts, outdated),
            ScriptOutdated = outdated,
            ActiveJobId = jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && !j.IsFinished && j.Tool is ToolIds.CorosyncLinkEdit or ToolIds.CorosyncLinkRemove)?.Id
        };
    }

    public async Task<JobDto> EditAsync(string datacenterId, CorosyncLinkEditRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await _Launch.WaitAsync(ct);
        try
        {
            var facts = await ReadAsync(datacenter, ct);
            await RefuseAsync(datacenter, facts, request.Link, request.Confirm, ct);
            var current = facts.Links[request.Link];
            if (request.Addresses.Keys.FirstOrDefault(n => !current.ContainsKey(n)) is { } stranger)
                throw ApiException.Validation(F(Messages.Corosync_UnknownNode, stranger, request.Link));
            var wanted = current.ToDictionary(c => c.Key, c => request.Addresses.TryGetValue(c.Key, out var a) ? a.Trim() : c.Value, StringComparer.Ordinal);
            var link0 = facts.Links.GetValueOrDefault(0)?.Values ?? [];
            foreach (var (node, address) in wanted.OrderBy(w => w.Key, StringComparer.Ordinal))
            {
                var others = wanted.Where(w => w.Key != node).Select(w => w.Value)
                    .Concat(facts.Links.Where(l => l.Key != 0 && l.Key != request.Link).SelectMany(l => l.Value.Values));
                if (ProxmoxValidator.CorosyncEditAddress(address, link0, others) is { } refusal)
                    throw ApiException.Validation(F(Messages.Corosync_AddressRefused, node, refusal));
            }
            if (request.Priority is { } p && ProxmoxValidator.CorosyncPriority(p) is { } bad)
                throw ApiException.Validation(bad);

            var changes = CorosyncLinkRules.Changes(current, wanted);
            var oldPriority = facts.Priorities.GetValueOrDefault(request.Link);
            var newPriority = request.ClearPriority ? null : request.Priority ?? oldPriority;
            if (changes.Count == 0 && newPriority == oldPriority)
                throw ApiException.Validation(Messages.Corosync_NothingToChange);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.CorosyncLinkEdit), ct);

            var run = new LinkRun(datacenter, user, request.Link, facts.Present) { Planned = changes.Count };
            List<JobStep> steps =
            [
                Guard(run, Messages.Corosync_Step_Start, (c, t) => StartCheckAsync(run, changes, c, t)),
                .. changes.Select(change => Guard(run, F(Messages.Corosync_Step_Node, change.Node, request.Link, change.New), (c, t) => NodeStepAsync(run, change, c, t)))
            ];
            if (newPriority != oldPriority)
                steps.Add(Guard(run, F(Messages.Corosync_Step_Priority, request.Link, newPriority?.ToString(CultureInfo.InvariantCulture) ?? "-"),
                    (c, t) => PriorityStepAsync(run, oldPriority, newPriority, c, t)));
            steps.Add(Final(run));
            var title = F(Messages.Corosync_EditTitle, request.Link, datacenter.Name);
            var job = await jobs.StartPhasesAsync(ToolIds.CorosyncLinkEdit, title, datacenter, user,
                [JobPhase.Of(F(Messages.Corosync_Phase_Edit, request.Link), steps, blocking: false, description: Messages.Corosync_Plan_Edit)], AppLinks.Datacenter(datacenter.Id));
            logger.LogInformation("Lien corosync {Link} de {Datacenter} modifié par {User} : {Count} nœud(s)", request.Link, datacenter.Name, user.Email, changes.Count);
            return job;
        }
        finally
        {
            _Launch.Release();
        }
    }

    public async Task<JobDto> RemoveAsync(string datacenterId, CorosyncLinkRemoveRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await _Launch.WaitAsync(ct);
        try
        {
            var facts = await ReadAsync(datacenter, ct);
            await RefuseAsync(datacenter, facts, request.Link, request.Confirm, ct);
            var reachable = await ReachableAsync(datacenter, facts, ct);
            if (RemovalText(CorosyncLinkRules.RemovalRefusal(request.Link, [.. facts.Links.Keys], reachable, facts.Votes.Count), facts.Votes.Count) is { } refused)
                throw ApiException.InvalidState(refused);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.CorosyncLinkRemove), ct);

            var run = new LinkRun(datacenter, user, request.Link, facts.Present);
            List<JobStep> steps =
            [
                Guard(run, Messages.Corosync_Step_Start, (c, t) => StartCheckAsync(run, [], c, t)),
                Guard(run, F(Messages.Corosync_Step_Remove, request.Link), (c, t) => RemoveStepAsync(run, c, t)),
                Final(run)
            ];
            var title = F(Messages.Corosync_RemoveTitle, request.Link, datacenter.Name);
            var job = await jobs.StartPhasesAsync(ToolIds.CorosyncLinkRemove, title, datacenter, user,
                [JobPhase.Of(F(Messages.Corosync_Phase_Remove, request.Link), steps, blocking: false, description: Messages.Corosync_Plan_Remove)], AppLinks.Datacenter(datacenter.Id));
            logger.LogInformation("Lien corosync {Link} de {Datacenter} retiré par {User}", request.Link, datacenter.Name, user.Email);
            return job;
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>What the job wrote (changed addresses, in order), for the rollback.</summary>
    private sealed class LinkRun(DatacenterRecord datacenter, AppUser user, int link, int present)
    {
        public DatacenterRecord Datacenter { get; } = datacenter;
        public AppUser User { get; } = user;
        public int Link { get; } = link;

        /// <summary>Votes present at the start: fewer afterwards = quorum dropped.</summary>
        public int Present { get; set; } = present;

        public List<(string Node, string Old, string New)> Done { get; } = [];

        /// <summary>Nodes to change: fewer done at the end = job interrupted between two nodes.</summary>
        public int Planned { get; init; }

        /// <summary>Failed step (its rollback already done, or quorum lost): the closing step writes nothing more.</summary>
        public string? Stopped { get; set; }

        /// <summary>Quorum lost by a write: nothing more is attempted, the restore command is stated.</summary>
        public bool Lost { get; set; }
        public List<string> Saved { get; } = [];
    }

    /// <summary>Precondition step; it returns null (no Proxmox task to follow) and gives its summary through ReportAsync; a failure is remembered.</summary>
    private static JobStep Guard(LinkRun run, string label, Func<JobStepContext, CancellationToken, Task<string?>> step) =>
        new(label, async (c, t) =>
        {
            try
            {
                return await step(c, t);
            }
            catch
            {
                run.Stopped ??= label;
                throw;
            }
        }) { Guard = true, NoReplay = true };

    /// <summary>
    ///     "always" closing step: run even after "Stop"; a job cut between two nodes puts back those already changed (otherwise the link
    ///     would stay half changed, without saying anything).
    /// </summary>
    private JobStep Final(LinkRun run) =>
        new(Messages.Corosync_Step_Final, (c, t) => FinalAsync(run, c, t)) { Closing = true, Always = true, NoReplay = true };

    /// <summary>
    ///     Start: all nodes online, full quorum, link 0 reachable from all; each new address answers from each of the other
    ///     nodes (a silent address would bring the link down as soon as it is written).
    /// </summary>
    private async Task<string?> StartCheckAsync(LinkRun run, IReadOnlyList<(string Node, string Old, string New)> changes, JobStepContext context, CancellationToken ct)
    {
        var facts = await ReadAsync(run.Datacenter, ct);
        if (facts.Quorate != true || facts.Online.Count < facts.Votes.Count || facts.Present < facts.Expected)
            throw ApiException.InvalidState(F(Messages.Corosync_NotComplete, facts.Quorum));
        var reachable = await ReachableAsync(run.Datacenter, facts, ct);
        if (reachable.GetValueOrDefault(0) is not { } link0 || link0 < facts.Votes.Count)
            throw ApiException.InvalidState(Messages.Corosync_Link0Down);
        foreach (var (owner, _, address) in changes)
            foreach (var from in facts.Votes.Keys.Where(n => n != owner).Order(StringComparer.Ordinal))
            {
                var ping = await ssh.RunAsync(run.Datacenter, from, NodeSshCommand.CorosyncPing, run.User, _ => Task.CompletedTask, ct, address);
                if (!ping.Success)
                    throw ApiException.InvalidState(F(Messages.Sante_Fix_Corosync_PingFailed, address, from, ping.Error));
                if (!CorosyncLinkRules.Reached(ping.Output))
                    throw ApiException.InvalidState(F(Messages.Sante_Fix_Corosync_NoAnswer, owner, address, from));
            }
        run.Present = facts.Present;
        await context.ReportAsync(F(Messages.Corosync_Checked, facts.Quorum));
        return null;
    }

    /// <summary>One node: its address changed through the SSH key, then the quorum re-read; dropped or refused: everything written is put back.</summary>
    private async Task<string?> NodeStepAsync(LinkRun run, (string Node, string Old, string New) change, JobStepContext context, CancellationToken ct)
    {
        var conf = await ReadConfAsync(run, change.Node, ct);
        if (CorosyncLinkRules.SetAddress(conf, run.Link, change.Node, change.New) is not { } edit)
            throw ApiException.InvalidState(await FailAsync(run, Messages.Sante_Fix_Corosync_EditRefused, ct));
        var details = F(Messages.Corosync_Audit_Address, run.Link, change.Node, change.Old, change.New, edit.OldVersion, edit.NewVersion);
        WriteOutcome outcome;
        try
        {
            outcome = await WriteAsync(run, change.Node, edit, details, ct);
        }
        catch (OperationCanceledException)
        {
            // Step too long, cut during the write: the node may be changed, the closing step reads it again and puts it back.
            run.Done.Add(change);
            throw;
        }

        if (outcome.Lost is { } lost)
            throw ApiException.InvalidState(lost);
        if (outcome.Failure is { } failure)
        {
            // Answer lost: the script may have written all the same, the node then goes back with the others.
            if (outcome.Unsure && await WrittenAsync(run, conf => CorosyncLinkRules.SetAddress(conf, run.Link, change.Node, change.Old) is not null, ct))
                run.Done.Add(change);
            throw ApiException.InvalidState(await FailAsync(run, failure, ct));
        }

        run.Done.Add(change);
        var after = await HeldAsync(run, ct);
        if (!after.Held)
            throw ApiException.InvalidState(await FailAsync(run, F(Messages.Corosync_QuorumDropped, change.Node, after.Quorum), ct));
        await context.ReportAsync(after.Quorum);
        return null;
    }

    /// <summary>knet priority of the link, in one write; same guard and same rollback as the addresses.</summary>
    private async Task<string?> PriorityStepAsync(LinkRun run, int? old, int? priority, JobStepContext context, CancellationToken ct)
    {
        var first = (await ReadAsync(run.Datacenter, ct)).Votes.Keys.Order(StringComparer.Ordinal).First();
        var conf = await ReadConfAsync(run, first, ct);
        if (CorosyncLinkRules.SetPriority(conf, run.Link, priority) is not { } edit)
            throw ApiException.InvalidState(await FailAsync(run, Messages.Sante_Fix_Corosync_EditRefused, ct));
        var details = F(Messages.Corosync_Audit_Priority, run.Link, old?.ToString(CultureInfo.InvariantCulture) ?? "-",
            priority?.ToString(CultureInfo.InvariantCulture) ?? "-", edit.OldVersion, edit.NewVersion);
        var outcome = await WriteAsync(run, first, edit, details, ct);
        if (outcome.Lost is { } lost)
            throw ApiException.InvalidState(lost);
        if (outcome.Failure is { } failure)
        {
            if (outcome.Unsure && await WrittenAsync(run, conf => CorosyncLinkRules.SetPriority(conf, run.Link, old) is not null, ct))
                await PriorityBackAsync(run, first, old, ct);
            throw ApiException.InvalidState(await FailAsync(run, failure, ct));
        }

        var after = await HeldAsync(run, ct);
        if (!after.Held)
        {
            // Priority put back first (most recent write), then the addresses.
            await PriorityBackAsync(run, first, old, ct);
            throw ApiException.InvalidState(await FailAsync(run, F(Messages.Corosync_QuorumDropped, first, after.Quorum), ct));
        }
        await context.ReportAsync(after.Quorum);
        return null;
    }

    private async Task PriorityBackAsync(LinkRun run, string first, int? old, CancellationToken ct)
    {
        var writer = await WriterAsync(run, ct) ?? first;
        if (CorosyncLinkRules.SetPriority(await ReadConfAsync(run, writer, ct), run.Link, old) is { } back)
            await WriteAsync(run, writer, back, F(Messages.Corosync_Audit_Rollback, run.Link), ct);
    }

    /// <summary>Removal in one write (corosync requires the same number of links everywhere); quorum dropped: the previous file is put back.</summary>
    private async Task<string?> RemoveStepAsync(LinkRun run, JobStepContext context, CancellationToken ct)
    {
        var first = (await ReadAsync(run.Datacenter, ct)).Votes.Keys.Order(StringComparer.Ordinal).First();
        var conf = await ReadConfAsync(run, first, ct);
        if (CorosyncLinkRules.RemoveLink(conf, run.Link) is not { } edit)
            throw ApiException.InvalidState(Messages.Sante_Fix_Corosync_EditRefused);
        var details = F(Messages.Corosync_Audit_Remove, run.Link, edit.OldVersion, edit.NewVersion);
        var outcome = await WriteAsync(run, first, edit, details, ct);
        if (outcome.Lost is { } lost)
            throw ApiException.InvalidState(lost);
        // Answer lost but link removed all the same: put back below, like a removal that drops the quorum.
        var unsure = outcome.Failure is not null && outcome.Unsure && await WrittenAsync(run, now => CorosyncLinkRules.RemoveLink(now, run.Link) is null, ct);
        if (outcome.Failure is { } failure && !unsure)
            throw ApiException.InvalidState(failure);
        var after = await HeldAsync(run, ct);
        if (after.Held && !unsure)
        {
            await context.ReportAsync(after.Quorum);
            return null;
        }

        var writer = await WriterAsync(run, ct) ?? first;
        var restored = CorosyncLinkRules.Restore(conf, await ReadConfAsync(run, writer, ct)) is { } back
                       && (await WriteAsync(run, writer, back, F(Messages.Corosync_Audit_Rollback, run.Link), ct)).Failure is null && (await HeldAsync(run, ct)).Held;
        throw ApiException.InvalidState(restored
            ? F(Messages.Corosync_RemoveRolledBack, run.Link, after.Quorum)
            : F(Messages.Corosync_RollbackIncomplete, after.Quorum, ManualRestore(run)));
    }

    /// <summary>End: quorum as at the start, and the changed link reached by all (otherwise a warning, without rollback: the quorum holds).</summary>
    private async Task<string?> FinalAsync(LinkRun run, JobStepContext context, CancellationToken ct)
    {
        if (run.Stopped is { } stopped)
        {
            // Step that failed before its own rollback (SSH read of corosync.conf, exception): nodes remain changed, put back here;
            // a rollback already done has emptied the list, a lost quorum is no longer touched.
            if (run.Done.Count > 0 && !run.Lost)
                throw ApiException.InvalidState(await FailAsync(run, F(Messages.SousTaches_GuardFailed, stopped), ct));
            throw new JobStepSkippedException(F(Messages.SousTaches_GuardFailed, stopped));
        }
        if (run.Done.Count > 0 && run.Done.Count < run.Planned)
            throw ApiException.InvalidState(await FailAsync(run, F(Messages.Corosync_Interrupted, ObjectList.Block(run.Done.Select(d => d.Node))), ct));
        var after = await HeldAsync(run, ct);
        if (!after.Held)
            throw ApiException.InvalidState(await FailAsync(run, F(Messages.Corosync_QuorumDropped, "-", after.Quorum), ct));
        var facts = await ReadAsync(run.Datacenter, ct);
        var note = after.Quorum;
        if (facts.Links.ContainsKey(run.Link) && (await ReachableAsync(run.Datacenter, facts, ct)).GetValueOrDefault(run.Link) is { } count && count < facts.Votes.Count)
            note = F(Messages.Corosync_LinkNotJoined, after.Quorum, run.Link, count, facts.Votes.Count);
        await context.ReportAsync(note);
        return null;
    }

    /// <summary>
    ///     Outcome of a write: <c>Failure</c> nothing changed (refusal, or rollback by the script), or no answer (<see cref="Unsure" />: written or
    ///     not, corosync.conf has to be read again); <c>Lost</c> quorum lost, nothing more to try.
    /// </summary>
    private sealed record WriteOutcome(string? Failure, string? Lost)
    {
        public bool Unsure { get; init; }
    }

    /// <summary>
    ///     After a write without an answer: is the change in corosync.conf (<paramref name="changed" />)? Read a few times, the script may still be
    ///     running on the node; unreadable: taken as written, so that it is put back or named.
    /// </summary>
    private async Task<bool> WrittenAsync(LinkRun run, Func<string, bool> changed, CancellationToken ct)
    {
        var read = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
            try
            {
                if (await WriterAsync(run, ct) is not { } reader)
                    continue;
                if (changed(await ReadConfAsync(run, reader, ct)))
                    return true;
                read = true;
            }
            catch (ApiException)
            {
                // Cut too: read again at the next attempt.
            }
        }

        return !read;
    }

    private static WriteOutcome Lose(LinkRun run, WriteOutcome outcome)
    {
        run.Lost = true;
        return outcome;
    }

    private async Task<WriteOutcome> WriteAsync(LinkRun run, string node, CorosyncEdit edit, string details, CancellationToken ct)
    {
        NodeSshRun write;
        try
        {
            write = await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.CorosyncLinkEdit, run.User, _ => Task.CompletedTask, ct, input: edit.Text,
                auditDetails: details);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TimeoutException)
        {
            return new WriteOutcome(F(Messages.Sante_Fix_Corosync_WriteFailed, ex.Message), null) { Unsure = true };
        }

        if (CorosyncLinkRules.Saved(write.Output) is { } saved)
            run.Saved.Add($"{node}:{saved}");
        var reason = string.IsNullOrWhiteSpace(write.Stderr) ? write.Error : write.Stderr.Trim();
        return write switch
        {
            { Success: true } => new WriteOutcome(null, null),
            { ExitCode: 5 } => Lose(run, new WriteOutcome(null, F(Messages.Corosync_QuorumLost, node, ManualRestore(run)))),
            { ExitCode: 4 } => new WriteOutcome(F(Messages.Corosync_ScriptRolledBack, node), null),
            _ => new WriteOutcome(F(Messages.Sante_Fix_Corosync_WriteFailed, reason), null) { Unsure = write.ExitCode is null }
        };
    }

    /// <summary>
    ///     Rollback: each already changed address put back, from the last node to the first, then the quorum re-read; the text says what happened,
    ///     what was put back, and, if a restore fails, the command to type.
    /// </summary>
    private async Task<string> FailAsync(LinkRun run, string cause, CancellationToken ct)
    {
        if (run.Done.Count == 0)
            return cause;
        // Written from a node that stayed in the cluster (preferably not yet changed): a node that left no longer has /etc/pve writable.
        var writer = await WriterAsync(run, ct);
        var failed = new List<string>();
        for (var i = run.Done.Count - 1; i >= 0; i--)
        {
            var (node, old, set) = run.Done[i];
            if (writer is null)
            {
                failed.Add(node);
                continue;
            }
            try
            {
                var conf = await ReadConfAsync(run, writer, ct);
                if (CorosyncLinkRules.SetAddress(conf, run.Link, node, old) is not { } back)
                {
                    // Already back at its old address (write without an answer, never done): nothing to put back.
                    if (CorosyncLinkRules.SetAddress(conf, run.Link, node, set) is null)
                        failed.Add(node);
                    continue;
                }
                var outcome = await WriteAsync(run, writer, back, F(Messages.Corosync_Audit_Rollback, run.Link), ct);
                if (outcome.Lost is not null)
                    return F(Messages.Corosync_RollbackIncomplete, cause, ManualRestore(run));
                if (outcome.Failure is not null)
                    failed.Add(node);
            }
            catch (ApiException)
            {
                failed.Add(node);
            }
        }
        var reverted = string.Join(", ", run.Done.Where(d => !failed.Contains(d.Node)).Select(d => $"{d.Node} → {d.Old}"));
        run.Done.Clear();
        if (failed.Count > 0)
            return F(Messages.Corosync_RollbackIncomplete, cause, ManualRestore(run));
        var final = await HeldAsync(run, ct);
        return F(Messages.Corosync_RolledBack, cause, reverted, final.Quorum);
    }

    /// <summary>Online node from which to write a rollback: a node not yet changed first, otherwise the first online one; null: none.</summary>
    private async Task<string?> WriterAsync(LinkRun run, CancellationToken ct)
    {
        try
        {
            var online = (await ReadAsync(run.Datacenter, ct)).Online.Order(StringComparer.Ordinal).ToList();
            return online.FirstOrDefault(n => run.Done.All(d => d.Node != n)) ?? online.FirstOrDefault();
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private static string ManualRestore(LinkRun run) => run.Saved.Count == 0 ? Messages.Corosync_NoCopy : string.Join(", ", run.Saved.Distinct());

    /// <summary>Quorum re-read until it holds as at the start, at most for the configured delay (reloading corosync takes a few seconds).</summary>
    private async Task<(bool Held, string Quorum)> HeldAsync(LinkRun run, CancellationToken ct)
    {
        var limit = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.CorosyncCheckSeconds));
        var start = time.GetUtcNow();
        while (true)
        {
            Facts? facts = null;
            try
            {
                facts = await ReadAsync(run.Datacenter, ct);
            }
            catch (ApiException)
            {
                // Read impossible during the reload: re-read until the delay.
            }
            if (facts is not null && CorosyncLinkRules.QuorumHeld(facts.Quorate, facts.Present, run.Present))
                return (true, facts.Quorum);
            if (time.GetUtcNow() - start >= limit)
                return (false, facts?.Quorum ?? Messages.Corosync_QuorumUnread);
            await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
        }
    }

    private async Task<string> ReadConfAsync(LinkRun run, string node, CancellationToken ct)
    {
        var read = await ssh.RunAsync(run.Datacenter, node, NodeSshCommand.CorosyncConfRead, run.User, _ => Task.CompletedTask, ct);
        return read.Success ? read.Output : throw ApiException.InvalidState(F(Messages.Sante_Fix_Corosync_Unread, read.Error));
    }

    /// <summary>Common refusals before starting: cluster name typed again, known link 1 to 7, complete cluster, script up to date everywhere,
    /// nothing running.</summary>
    private async Task RefuseAsync(DatacenterRecord datacenter, Facts facts, int link, string confirm, CancellationToken ct)
    {
        if (link == 0)
            throw ApiException.InvalidState(Messages.Corosync_Link0Never);
        if (!facts.Links.ContainsKey(link))
            throw ApiException.NotFound(F(Messages.Corosync_UnknownLink, link));
        if (!string.Equals((confirm ?? "").Trim(), facts.ClusterName, StringComparison.Ordinal))
            throw ApiException.Validation(F(Messages.Corosync_ConfirmName, facts.ClusterName));
        var outdated = await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, facts.Votes.Keys, NodeSshRules.CorosyncEditSince, ct);
        if (Blocked(datacenter, facts, outdated) is { } blocked)
            throw ApiException.InvalidState(blocked);
    }

    private string? Blocked(DatacenterRecord datacenter, Facts facts, IReadOnlyList<string> outdated)
    {
        if (jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && !j.IsFinished
                                                 && (ClusterNodeOpsRules.Conflicts(j.Tool) || j.Tool is ToolIds.CorosyncLinkEdit or ToolIds.CorosyncLinkRemove)) is { } running)
            return F(Messages.Corosync_Running, running.Title);
        if (facts.Votes.Keys.FirstOrDefault(n => !facts.Online.Contains(n)) is { } offline)
            return F(Messages.Sante_Fix_Corosync_NodeOffline, offline);
        if (facts.Quorate != true || facts.Present < facts.Expected)
            return F(Messages.Corosync_NotComplete, facts.Quorum);
        if (outdated.Count > 0)
            return F(Messages.Corosync_ScriptOutdated, ObjectList.Block(outdated), NodeSshRules.CorosyncEditSince);
        return null;
    }

    private static string? RemovalText(CorosyncRemoval? refusal, int nodes) => refusal switch
    {
        CorosyncRemoval.Link0 => Messages.Corosync_Link0Never,
        CorosyncRemoval.LastReachable => F(Messages.Corosync_LastReachable, nodes),
        CorosyncRemoval.Unknown => Messages.Corosync_UnknownLinkShort,
        _ => null
    };

    /// <summary>cluster/status (quorum, nodes online, name), cluster/config/nodes (addresses, votes), cluster/config/totem (priorities), QDevice.</summary>
    private async Task<Facts> ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var status = await reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
        var nodes = await reader.GetAsync<JsonElement>("cluster/config/nodes", ct: ct);
        JsonElement? totem = null;
        try
        {
            totem = await reader.GetAsync<JsonElement>("cluster/config/totem", ct: ct);
        }
        catch (ApiException)
        {
            // Unreadable priorities: shown as "default", the action re-reads corosync.conf anyway.
        }
        var qdevice = false;
        try
        {
            qdevice = QuorumRules.ParseQDevice(await reader.GetAsync<JsonElement>("cluster/config/qdevice", ct: ct)).State is not (QDeviceState.Absent or QDeviceState.Unknown);
        }
        catch (ApiException)
        {
            // No QDevice (or unreadable): nothing to show.
        }
        var cluster = status.FirstOrDefault(s => s.Type == "cluster");
        var votes = QuorumRules.ParseVotes(nodes);
        var links = new Dictionary<int, IReadOnlyDictionary<string, string>>();
        for (var link = 0; link <= 7; link++)
            if (CorosyncLinkRules.Addresses(nodes, link) is { Count: > 0 } addresses)
                links[link] = addresses;
        return new Facts(cluster?.Name ?? "", cluster?.Quorate is { } q ? q == 1 : null,
            status.Where(s => s.Type == "node" && s.Online == 1 && s.Name is not null).Select(s => s.Name!).ToHashSet(StringComparer.Ordinal),
            votes.Count > 0 ? votes : links.GetValueOrDefault(0)?.Keys.ToDictionary(k => k, _ => 1, StringComparer.Ordinal) ?? new Dictionary<string, int>(),
            links, totem is { } t ? CorosyncLinkRules.Priorities(t) : new Dictionary<int, int?>(), qdevice, nodes);
    }

    /// <summary>Nodes reachable per link (corosync-cfgtool -s of each online node, script up to date); link not read: absent.</summary>
    private async Task<IReadOnlyDictionary<int, int?>> ReachableAsync(DatacenterRecord datacenter, Facts facts, CancellationToken ct)
    {
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (await ssh.IsReadyAsync(ct))
        {
            var joined = await ssh.JoinedAsync(datacenter.Id, ct);
            var reads = await BoundedReads.WhenAllAsync([.. facts.Online.Where(n => joined.TryGetValue(n, out var v) && v is null or >= NodeSshRules.CorosyncLinksSince)
                    .Order(StringComparer.Ordinal)], settings.GetInteger(OperationsSettings.BulkParallelism),
                async n => (Node: n, Run: await ssh.RunAsync(datacenter, n, NodeSshCommand.CorosyncLinks, AppUser.System, _ => Task.CompletedTask, ct)), ct);
            foreach (var (node, run) in reads.Where(r => r.Run.Success))
                outputs[node] = run.Output;
            foreach (var (node, run) in reads.Where(r => !r.Run.Success))
                logger.LogDebug("Liens corosync de {Node} illisibles : {Error}", node, run.Error);
        }
        var names = CorosyncRules.NodeNames(facts.Nodes);
        return facts.Links.ToDictionary(l => l.Key, l => CorosyncLinkRules.Reachable(l.Key, [.. l.Value.Keys], outputs, names, facts.Online));
    }
}
