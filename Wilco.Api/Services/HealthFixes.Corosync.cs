using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     corosync-single-link and corosync-missing-link: add the missing link, through the SSH key. Link 1 on a
///     network present on all nodes outside link 0 (a single link), or the link that the other nodes declare (link missing on a node),
///     address of each node taken on this network. Invariants, before any write: all nodes online, each address distinct and
///     outside link 0, tested from each of the other nodes (otherwise the action is greyed with the reason); link 0 is never modified;
///     corosync.conf at version +1, the old one kept, the script checks again, reloads, waits for quorum and rolls back otherwise. Never done
///     on its own (network change of the cluster). Dialog: network chosen among the candidates, address of each node editable,
///     preview of corosync.conf; the choice comes back through <see cref="HealthFixContext.Shown" /> and everything is checked again before writing.
/// </summary>
internal sealed class CorosyncLinkFix(IInventoryService inventory, IProxmoxClientFactory clients, NodeSshService ssh) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CorosyncSingleLink, HealthCheckIds.CorosyncMissingLink];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    private sealed record Plan(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter = null, int Link = 0, CorosyncProposal? Proposal = null,
        CorosyncEdit? Edit = null, string? Writer = null, IReadOnlyList<string>? Outdated = null);

    /// <summary>
    ///     Diagnosis of the dialog choice (<see cref="HealthFixContext.Shown" />, otherwise the first candidate network): each address validated
    ///     again (ProxmoxValidator), then tested from the other nodes, then corosync.conf read and the preview computed. The first refusal greys
    ///     the action.
    /// </summary>
    private async Task<Plan> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var cause = HealthFixService.CauseOf(context.Finding);
        Plan Blocked(string blocker) => new(new HealthFixDiagnosis(cause, Messages.Sante_Fix_Corosync_Gesture, "bi-diagram-3", Blocker: blocker));

        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        if (nodes.FirstOrDefault(n => !n.Online) is { } offline)
            return Blocked(F(Messages.Sante_Fix_Corosync_NodeOffline, offline.Name));
        // Key script too old to test the addresses: the action is first the script update, not a block.
        if (await HealthFixScript.OutdatedAsync(ssh, datacenter.Id, nodes.Select(n => n.Name), NodeSshRules.CorosyncSince, ct) is { Count: > 0 } outdated)
            return new Plan(HealthFixScript.UpdateDiagnosis(outdated), datacenter, Outdated: outdated);
        var reader = clients.CreateReader(datacenter);
        JsonElement corosync;
        try
        {
            corosync = await reader.GetAsync<JsonElement>("cluster/config/nodes", ct: ct);
        }
        catch (ApiException ex)
        {
            return Blocked(F(Messages.Sante_Fix_Corosync_Unread, ex.Message));
        }

        var link0 = CorosyncLinkRules.Addresses(corosync, 0);
        int link;
        IReadOnlyCollection<string> targets;
        IReadOnlyCollection<string> near = [];
        if (context.Check == HealthCheckIds.CorosyncMissingLink)
        {
            var subject = context.Subject ?? "";
            if (CorosyncRules.MissingLinks(corosync).FirstOrDefault(m => m.Node == subject) is not { Links.Count: > 0 } missing)
                return Blocked(F(Messages.Sante_Fix_Corosync_Unread, subject));
            link = missing.Links[0];
            targets = [subject];
            near = [.. CorosyncLinkRules.Addresses(corosync, link).Values];
        }
        else
        {
            link = 1;
            targets = [.. link0.Keys];
        }

        var first = targets.Order(StringComparer.Ordinal).FirstOrDefault();
        var interfaces = new Dictionary<string, IReadOnlyList<(string Interface, string Cidr)>>(StringComparer.Ordinal);
        var comments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in targets)
        {
            try
            {
                var network = NodeParsers.Network(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/network", ct: ct));
                interfaces[node] = [.. network.Where(i => !string.IsNullOrWhiteSpace(i.Cidr)).Select(i => (i.Name, i.Cidr!))];
                if (node == first)
                    foreach (var item in network.Where(i => i.Comments is not null))
                        comments.TryAdd(item.Name, item.Comments!);
            }
            catch (ApiException ex)
            {
                return Blocked(F(Messages.Sante_Fix_Corosync_Unread, ex.Message));
            }
        }
        var candidates = CorosyncLinkRules.Candidates(targets, interfaces, link0.Values, near, comments);
        if (candidates.Count == 0)
            return Blocked(Messages.Sante_Fix_Corosync_NoNetwork);

        // Dialog choice: the network must still be common to the nodes, with exactly the targeted nodes.
        var proposal = candidates[0];
        if (CorosyncChoice.Parse(context.Shown) is { } choice)
        {
            if (candidates.FirstOrDefault(c => c.Network == choice.Network) is not { } picked)
                return Blocked(F(Messages.Sante_Fix_Corosync_NetworkGone, choice.Network));
            if (!choice.Addresses.Keys.Order(StringComparer.Ordinal).SequenceEqual(picked.Addresses.Keys.Order(StringComparer.Ordinal)))
                return Blocked(Messages.Sante_Fix_Corosync_NodesChanged);
            proposal = picked with { Addresses = choice.Addresses };
        }

        string? blocker = null;
        var rows = new List<CorosyncNodeDto>();
        foreach (var (owner, address) in proposal.Addresses.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            // Outside link 0, within the chosen network, distinct from the other nodes and from the link already declared by the others (missing link).
            var others = proposal.Addresses.Where(a => a.Key != owner).Select(a => a.Value).Concat(near);
            var refusal = ProxmoxValidator.CorosyncLinkAddress(address, proposal.Network, link0.Values, others);
            rows.Add(new CorosyncNodeDto(owner, link0.GetValueOrDefault(owner), address, null, refusal));
            blocker ??= refusal is null ? null : F(Messages.Sante_Fix_Corosync_Refused, owner, refusal);
        }
        if (blocker is null && CorosyncLinkRules.Refusal(proposal.Addresses, link0) is { } refused)
            blocker = refused.Reason switch
            {
                CorosyncRefusal.SameAsLink0 => F(Messages.Sante_Fix_Corosync_SameAsLink0, refused.Node),
                CorosyncRefusal.Duplicate => F(Messages.Sante_Fix_Corosync_Duplicate, refused.Node, refused.Other),
                _ => F(Messages.Sante_Fix_Corosync_Invalid, refused.Node)
            };

        // Each address tested from each of the other nodes: an address that does not answer would bring the link down as soon as it is written.
        if (blocker is null)
            for (var r = 0; r < rows.Count; r++)
            {
                var (owner, address, reached) = (rows[r].Node, rows[r].Address, true);
                foreach (var from in nodes.Select(n => n.Name).Where(n => n != owner))
                {
                    var run = await ssh.RunAsync(datacenter, from, NodeSshCommand.CorosyncPing, context.User, _ => Task.CompletedTask, ct, address);
                    if (!run.Success)
                        blocker ??= F(Messages.Sante_Fix_Corosync_PingFailed, address, from, run.Error);
                    else if (!CorosyncLinkRules.Reached(run.Output))
                        blocker ??= F(Messages.Sante_Fix_Corosync_NoAnswer, owner, address, from);
                    else
                        continue;
                    reached = false;
                    break;
                }
                rows[r] = rows[r] with { Reached = reached };
            }

        // Preview: corosync.conf read on a targeted node (pmxcfs copies it everywhere), rewritten by the pure core; that text is what will be written.
        CorosyncEdit? edit = null;
        var writer = proposal.Addresses.Keys.Order(StringComparer.Ordinal).First();
        IReadOnlyList<CorosyncDiffLineDto> diff = [];
        if (blocker is null)
        {
            var read = await ssh.RunAsync(datacenter, writer, NodeSshCommand.CorosyncConfRead, context.User, _ => Task.CompletedTask, ct);
            if (!read.Success)
                blocker = F(Messages.Sante_Fix_Corosync_Unread, read.Error);
            else if (CorosyncLinkRules.AddLink(read.Output, link, proposal.Addresses) is not { } added)
                blocker = Messages.Sante_Fix_Corosync_EditRefused;
            else
            {
                edit = added;
                diff = [.. CorosyncLinkRules.Preview(read.Output, added.Text).Select(l => new CorosyncDiffLineDto(l.Kind, l.Text))];
            }
        }

        var list = ObjectList.Block(proposal.Addresses.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key} {a.Value}"));
        var label = F(Messages.Sante_Fix_Corosync_Target, link, $"{proposal.Interface} · {proposal.Network}", list);
        var networks = candidates.Select(c => new CorosyncNetworkDto(c.Interface, c.Network, c.Comment, c.Addresses)).ToList();
        var window = new HealthFixCorosyncDto(link, proposal.Network, networks, rows, diff);
        var diagnosis = new HealthFixDiagnosis(blocker is null ? F(Messages.Sante_Fix_Corosync_Cause, cause) : cause, Messages.Sante_Fix_Corosync_Gesture,
            "bi-diagram-3", label, blocker, Shown: CorosyncChoice.Format(proposal.Network, proposal.Addresses), Corosync: window);
        return new Plan(diagnosis, datacenter, link, proposal, edit, writer);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var plan = await PlanAsync(context, ct);
        if (plan is { Datacenter: { } updated, Outdated: { } outdated })
        {
            await HealthFixScript.UpdateAsync(ssh, updated.Id, outdated, context.User, ct);
            return new OperationResult();
        }

        if (plan.Diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        if (plan is not { Datacenter: { } datacenter, Proposal: { } proposal, Edit: { } edit, Writer: { } writer })
            throw ApiException.InvalidState(Messages.Sante_Fix_Corosync_EditRefused);
        // No choice sent back (or an unreadable one) gives the first network: never written without having been shown.
        HealthFixShown.Ensure(context, plan.Diagnosis);

        var details = F(Messages.Sante_Fix_Corosync_Audit, plan.Link, proposal.Network, string.Join(", ", proposal.Addresses.Select(a => $"{a.Key} {a.Value}")),
            edit.OldVersion, edit.NewVersion);
        var write = await ssh.RunAsync(datacenter, writer, NodeSshCommand.CorosyncLinkWrite, context.User, _ => Task.CompletedTask, ct, input: edit.Text,
            auditDetails: details);
        if (!write.Success)
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Corosync_WriteFailed, string.IsNullOrWhiteSpace(write.Stderr) ? write.Error : write.Stderr.Trim()));
        return new OperationResult();
    }
}
