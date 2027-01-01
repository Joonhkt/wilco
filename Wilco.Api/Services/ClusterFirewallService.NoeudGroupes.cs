using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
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

public partial interface IClusterFirewallService
{
    /// <summary>Firewall of a node (Firewall tab of the node): its rules and options, wilco's access and the rules that protect it.</summary>
    Task<ClusterFirewallDto> GetNodeAsync(string datacenterId, string node, CancellationToken ct);

    Task<ClusterFirewallDto> SetNodeOptionsAsync(string datacenterId, string node, NodeFirewallOptionsRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> AddNodeRuleAsync(string datacenterId, string node, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> UpdateNodeRuleAsync(string datacenterId, string node, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> DeleteNodeRuleAsync(string datacenterId, string node, int pos, string? digest, AppUser user, CancellationToken ct);

    /// <summary>Adds at the top of the node the rules that let wilco reach the interface (8006) and SSH (22), those that are missing.</summary>
    Task<ClusterFirewallDto> AddNodeAccessRulesAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Last lines of the firewall log of a node (reading).</summary>
    Task<IReadOnlyList<FirewallLogLineDto>> GetNodeLogAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>Creates (<paramref name="group" /> null) a security group, or changes its comment.</summary>
    Task<ClusterFirewallDto> SaveGroupAsync(string datacenterId, string? group, FirewallGroupRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes a group and its rules; refused as long as a rule (datacenter, node, VM) references it.</summary>
    Task<ClusterFirewallDto> DeleteGroupAsync(string datacenterId, string group, AppUser user, CancellationToken ct);

    Task<ClusterFirewallDto> AddGroupRuleAsync(string datacenterId, string group, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> UpdateGroupRuleAsync(string datacenterId, string group, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> DeleteGroupRuleAsync(string datacenterId, string group, int pos, string? digest, AppUser user, CancellationToken ct);

    /// <summary>Where each security group is referenced: datacenter rules, nodes, VMs and containers (reading).</summary>
    Task<IReadOnlyList<FirewallGroupUsageDto>> GetGroupUsageAsync(string datacenterId, CancellationToken ct);

    /// <summary>Firewall of a VNet (SDN): forward rules and options (PVE 8.3+).</summary>
    Task<ClusterFirewallDto> GetVnetAsync(string datacenterId, string vnet, CancellationToken ct);

    Task<ClusterFirewallDto> SetVnetOptionsAsync(string datacenterId, string vnet, VnetFirewallOptionsRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> AddVnetRuleAsync(string datacenterId, string vnet, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> UpdateVnetRuleAsync(string datacenterId, string vnet, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> DeleteVnetRuleAsync(string datacenterId, string vnet, int pos, string? digest, AppUser user, CancellationToken ct);
}

/// <summary>
///     Firewall of a node, security groups and firewall of a VNet. Same core as the datacenter: read again,
///     version compared, write by the armed client, audit of success as of failure. Node and groups: any change that would cut
///     wilco's access (8006, 22) is refused before sending, evaluated also with the firewall on (a rule that keeps the access stays locked
///     even with the firewall off, without exemption). A VNet only filters the forwarding of its VMs: wilco's access is not at stake there.
/// </summary>
internal sealed partial class ClusterFirewallService
{
    // ------------------------------------------------------------------ node

    public async Task<ClusterFirewallDto> GetNodeAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        var read = await ReadAsync(datacenter, ct);
        return NodeDto(datacenter, read, node, await ReadHostAsync(datacenter, node, ct)) with { WriteBlocked = await guard.BlockedAsync(datacenter, [node], ct) };
    }

    public Task<ClusterFirewallDto> SetNodeOptionsAsync(string datacenterId, string node, NodeFirewallOptionsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Valid(FirewallValidator.NodeOptions(request));
        var details = $"nœud {node} : {(request.Enabled ? "activé" : "désactivé")}, nftables {(request.Nftables ? "oui" : "non")}, journal {request.LogLevelIn}/{request.LogLevelOut}";
        return NodeChangeAsync(datacenterId, node, user, details, host => host with { Enabled = request.Enabled },
            (writer, _, token) => writer.PutAsync($"{NodeRoot(node)}/options",
            [
                new("enable", request.Enabled ? "1" : "0"), new("nftables", request.Nftables ? "1" : "0"), new("log_level_in", request.LogLevelIn),
                new("log_level_out", request.LogLevelOut)
            ], token), ct);
    }

    public async Task<ClusterFirewallDto> AddNodeRuleAsync(string datacenterId, string node, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ValidRuleAsync(datacenterId, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, 0);
        return await NodeChangeAsync(datacenterId, node, user, $"nœud {node} : règle ajoutée en tête : {ClusterFirewallRules.Describe(rule)}",
            host => ClusterFirewallRules.Duplicate(host.Rules, rule) is { } same
                ? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Firewall_DuplicateRule, same))
                : host with { Rules = Placed(ClusterFirewallRules.Added(host.Rules, rule), request.MoveTo) },
            (writer, host, token) => AddRuleAtAsync(writer, $"{NodeRoot(node)}/rules", request, host.Rules.Count, token), ct);
    }

    public async Task<ClusterFirewallDto> UpdateNodeRuleAsync(string datacenterId, string node, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ValidRuleAsync(datacenterId, request, ct);
        return await NodeChangeAsync(datacenterId, node, user, $"nœud {node} : règle {pos} modifiée",
            host => host with { Rules = Edited(host.Rules, pos, request) },
            (writer, host, token) => WriteRuleEditAsync(writer, NodeRoot(node), host.Rules, host.Digest, pos, request, token), ct,
            describe: host => $"nœud {node} : règle {pos} modifiée : {ClusterFirewallRules.DescribeChange(At(host.Rules, pos), Edited(host.Rules, pos, request)[Math.Clamp(request.MoveTo ?? pos, 0, host.Rules.Count - 1)])}",
            digest: ReadVersion(request.Digest));
    }

    public Task<ClusterFirewallDto> DeleteNodeRuleAsync(string datacenterId, string node, int pos, string? digest, AppUser user, CancellationToken ct) =>
        NodeChangeAsync(datacenterId, node, user, $"nœud {node} : règle {pos} supprimée",
            host =>
            {
                At(host.Rules, pos);
                return host with { Rules = ClusterFirewallRules.Removed(host.Rules, pos) };
            },
            (writer, host, token) => writer.DeleteAsync($"{NodeRoot(node)}/rules/{Pos(pos)}", DigestQuery(host.Digest), token), ct,
            describe: host => $"nœud {node} : règle {pos} supprimée : {ClusterFirewallRules.Describe(At(host.Rules, pos))}", digest: ReadVersion(digest));

    public Task<ClusterFirewallDto> AddNodeAccessRulesAsync(string datacenterId, string node, AppUser user, CancellationToken ct) =>
        NodeChangeAsync(datacenterId, node, user, $"nœud {node} : règles d'accès de {AppIdentity.Name} ajoutées en tête",
            host => host with { Rules = WithAccess(host.Rules, MissingAccess(host, wilcoAddress.For(datacenterId))) },
            async (writer, host, token) =>
            {
                var missing = MissingAccess(host, wilcoAddress.For(datacenterId));
                if (missing.Count == 0)
                    throw ApiException.InvalidState(Messages.Firewall_AccessPresent);
                foreach (var add in missing.Reverse())
                    await writer.PostAsync($"{NodeRoot(node)}/rules", ClusterFirewallRules.Form(add, null), token);
            }, ct);

    public async Task<IReadOnlyList<FirewallLogLineDto>> GetNodeLogAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureNodeAsync(datacenter, node, ct);
        return await ReadLogAsync(clients.CreateReader(datacenter), $"{NodeRoot(node)}/log", LogLines, ct);
    }

    /// <summary>Log lines read from Proxmox (GET …/firewall/log?limit=N), split by <see cref="FirewallLogParser" />.</summary>
    internal static async Task<IReadOnlyList<FirewallLogLineDto>> ReadLogAsync(ProxmoxClient reader, string path, int limit, CancellationToken ct)
    {
        var json = await reader.GetAsync<JsonElement>($"{path}?limit={limit.ToString(CultureInfo.InvariantCulture)}", ct: ct);
        return FirewallLogParser.Parse(ClusterFirewallParsers.Log(json));
    }

    private int LogLines => (int)Math.Clamp(settings.GetInteger(ReseauSettings.FirewallLogLines), 10, 1000);

    /// <summary>wilco access rules missing on the node, evaluated with the firewall on; unknown address: refusal.</summary>
    private static IReadOnlyList<FirewallRuleRequest> MissingAccess(HostRead host, string? ownAddress)
    {
        var lit = host.Cluster with { Enabled = true };
        var access = ClusterFirewallRules.Access(ClusterFirewallRules.NodeState(lit, true, host.Rules), ownAddress);
        if (access.WilcoAddress is null)
            throw ApiException.InvalidState(Messages.Firewall_Lockout_NoAddress);
        return ClusterFirewallRules.AccessRules(access);
    }

    private static IReadOnlyList<FirewallRuleDto> WithAccess(IReadOnlyList<FirewallRuleDto> rules, IReadOnlyList<FirewallRuleRequest> missing)
    {
        foreach (var add in missing.Reverse())
            rules = ClusterFirewallRules.Added(rules, ClusterFirewallRules.ToRule(add, 0));
        return rules;
    }

    /// <summary>
    ///     A change of a node's firewall: datacenter and node read again, version compared, resulting state evaluated twice (as is, then
    ///     with the firewall on): refusal if it would cut wilco's access; armed write, audit (success and failure), node read again for the screen.
    /// </summary>
    private async Task<ClusterFirewallDto> NodeChangeAsync(string datacenterId, string node, AppUser user, string details, Func<HostRead, HostRead> simulate,
        Func<ProxmoxClient, HostRead, CancellationToken, Task> write, CancellationToken ct, Func<HostRead, string>? describe = null, string? digest = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        string? number;
        try
        {
            await EnsureNodeAsync(datacenter, node, ct);
            var read = await ReadAsync(datacenter, ct);
            var host = new HostRead(read.State, await ReadHostAsync(datacenter, node, ct));
            if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, host.Digest, StringComparison.Ordinal))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            if (describe is not null)
                context = context with { Details = describe(host) };
            var after = simulate(host);
            if (NodeRefusal(host, after, wilcoAddress.For(datacenter.Id)) is { } refusal)
                throw ApiException.InvalidState(refusal);
            // Automatic rollback set on the node (host.fw), one node at a time.
            await guard.RunAsync(datacenter, user, [node], context.Details ?? details, writer => write(writer, host, ct), ct);
            number = await audit.LogAsync(user, AuditActions.Firewall, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed });
            logger.LogInformation("Pare-feu du nœud {Node} ({Datacenter}) : {Details} par {User}", node, datacenter.Name, context.Details, user.Email);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Firewall, AuditEntityTypes.Node, node, context.Failed(ex.Message, stopwatch.Elapsed));
            if (ex.Message.Contains(ModifiedReason, StringComparison.OrdinalIgnoreCase))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            throw;
        }

        var dto = NodeDto(datacenter, await ReadAsync(datacenter, ct), node, await ReadHostAsync(datacenter, node, ct));
        return dto with { OperationNumber = string.IsNullOrEmpty(number) ? null : number, WriteBlocked = await guard.BlockedAsync(datacenter, [node], ct) };
    }

    /// <summary>Refusal of a node change: wilco's access cut as is, or the day the firewall is turned on (locked rule).</summary>
    private static string? NodeRefusal(HostRead before, HostRead after, string? ownAddress)
    {
        var now = ClusterFirewallRules.Lockout(ClusterFirewallRules.NodeState(before.Cluster, before.Enabled, before.Rules),
            ClusterFirewallRules.NodeState(before.Cluster, after.Enabled, after.Rules), ownAddress);
        if (now is not null)
            return now;
        var lit = before.Cluster with { Enabled = true };
        return ClusterFirewallRules.Lockout(ClusterFirewallRules.NodeState(lit, true, before.Rules), ClusterFirewallRules.NodeState(lit, true, after.Rules),
            ownAddress);
    }

    private ClusterFirewallDto NodeDto(DatacenterRecord datacenter, FirewallRead read, string node, HostFirewall host)
    {
        var lit = read.State with { Enabled = true };
        return ToDto(datacenter, read) with
        {
            Node = node, Enabled = host.Enabled, Rules = host.Rules, Digest = host.Digest, DatacenterEnabled = read.State.Enabled,
            Access = ClusterFirewallRules.Access(ClusterFirewallRules.NodeState(lit, true, host.Rules), wilcoAddress.For(datacenter.Id)),
            ProtectedRules = ClusterFirewallRules.ProtectedRules(read.State, host.Rules, wilcoAddress.For(datacenter.Id)), Nftables = host.Nftables,
            LogLevelIn = host.LogLevelIn, LogLevelOut = host.LogLevelOut
        };
    }

    /// <summary>Firewall of a node (GET nodes/{n}/firewall/options and rules); "enable" absent: active (Proxmox default for a host).</summary>
    private async Task<HostFirewall> ReadHostAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"{NodeRoot(node)}/options", ct: ct);
        var rules = await reader.GetAsync<JsonElement>($"{NodeRoot(node)}/rules", ct: ct);
        var options = await optionsTask;
        var isObject = options.ValueKind == JsonValueKind.Object;
        var enabled = !isObject || !options.TryGetProperty("enable", out _) || NodeParsers.Flag(options, "enable");
        return new HostFirewall(enabled, ClusterFirewallParsers.Rules(rules), ClusterFirewallParsers.Digest(rules, options),
            isObject && NodeParsers.Flag(options, "nftables"), (isObject ? NodeParsers.Text(options, "log_level_in") : null) ?? "nolog",
            (isObject ? NodeParsers.Text(options, "log_level_out") : null) ?? "nolog");
    }

    private async Task EnsureNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        if (nodes.All(n => n.Name != node))
            throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
    }

    private static string NodeRoot(string node) => $"nodes/{E(node)}/firewall";

    private sealed record HostFirewall(bool Enabled, IReadOnlyList<FirewallRuleDto> Rules, string? Digest, bool Nftables, string LogLevelIn, string LogLevelOut);

    /// <summary>Node read with the datacenter firewall (policies, lists, groups, cluster network); Enabled and Rules: those of the node.</summary>
    private sealed record HostRead(FirewallState Cluster, bool Enabled, IReadOnlyList<FirewallRuleDto> Rules, string? Digest)
    {
        public HostRead(FirewallState cluster, HostFirewall host) : this(cluster, host.Enabled, host.Rules, host.Digest)
        {
        }
    }

    // ------------------------------------------------------------------ rules of a list designated by their position (node, group, VNet)

    /// <summary>Rule edited at its position then moved if MoveTo is given (source port kept, Proxmox does not erase it).</summary>
    private static IReadOnlyList<FirewallRuleDto> Edited(IReadOnlyList<FirewallRuleDto> rules, int pos, FirewallRuleRequest request)
    {
        var current = At(rules, pos);
        var edited = ClusterFirewallRules.Replaced(rules, pos, ClusterFirewallRules.ToRule(request, pos) with { Sport = current.Sport });
        return request.MoveTo is { } to && to != pos ? ClusterFirewallRules.Moved(edited, pos, to) : edited;
    }

    /// <summary>
    ///     New rule of a list ("list": …/rules or groups/{g}; its rules at "list/{pos}"): Proxmox inserts it at the top. Placed lower,
    ///     it is sent disabled, moved, then enabled at its place: wilco's access, checked on the final state, is never cut
    ///     between two calls (a rule that would cut at the top, but not at its place), and a failure on the way leaves only a disabled rule.
    /// </summary>
    private static async Task AddRuleAtAsync(ProxmoxClient writer, string list, FirewallRuleRequest request, int count, CancellationToken ct)
    {
        if (request.MoveTo is not > 0 || count == 0)
        {
            await writer.PostAsync(list, ClusterFirewallRules.Form(request, null), ct);
            return;
        }

        var to = Math.Min(request.MoveTo.Value, count);
        var off = request with { Enabled = false };
        await writer.PostAsync(list, ClusterFirewallRules.Form(off, null), ct);
        await writer.PutAsync($"{list}/0", [new("moveto", Pos(ClusterFirewallRules.MoveTo(0, to)))], ct);
        if (request.Enabled)
            await writer.PutAsync($"{list}/{Pos(to)}", ClusterFirewallRules.Form(request, ClusterFirewallRules.ToRule(off, to)), ct);
    }

    /// <summary>New rule inserted at the top then placed at MoveTo (bounded to the last one).</summary>
    private static IReadOnlyList<FirewallRuleDto> Placed(IReadOnlyList<FirewallRuleDto> rules, int? moveTo) =>
        moveTo is > 0 and var to ? ClusterFirewallRules.Moved(rules, 0, to) : rules;

    /// <summary>Write of an edited rule: fields (with the version read), then move; nothing sent for an unchanged field.</summary>
    private static async Task WriteRuleEditAsync(ProxmoxClient writer, string root, IReadOnlyList<FirewallRuleDto> rules, string? digest, int pos,
        FirewallRuleRequest request, CancellationToken ct)
    {
        var current = At(rules, pos);
        List<KeyValuePair<string, string?>> version = digest is { Length: > 0 } ? [new("digest", digest)] : [];
        if (ClusterFirewallRules.ToRule(request, pos) with { Sport = current.Sport } != current)
        {
            await writer.PutAsync($"{root}/rules/{Pos(pos)}", [.. ClusterFirewallRules.Form(request, current), .. version], ct);
            version = [];
        }

        if (request.MoveTo is { } to && to != pos)
        {
            var target = Math.Clamp(to, 0, rules.Count - 1);
            await writer.PutAsync($"{root}/rules/{Pos(pos)}", [new("moveto", Pos(ClusterFirewallRules.MoveTo(pos, target))), .. version], ct);
        }
    }

    private static FirewallRuleDto At(IReadOnlyList<FirewallRuleDto> rules, int pos) =>
        pos >= 0 && pos < rules.Count ? rules[pos] : throw ApiException.NotFound(F(Messages.Firewall_RuleUnknown, pos));

    private static Dictionary<string, string?>? DigestQuery(string? digest) => digest is { Length: > 0 } ? new() { ["digest"] = digest } : null;

    // ------------------------------------------------------------------ security groups

    public Task<ClusterFirewallDto> SaveGroupAsync(string datacenterId, string? group, FirewallGroupRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Name = group ?? request.Name.Trim(), Comment = TextRules.NullIfBlank(request.Comment) };
        Valid(FirewallValidator.Group(request));
        var name = request.Name;
        return ChangeAsync(datacenterId, user, group is null ? $"groupe de sécurité {name} créé" : $"groupe de sécurité {name} : commentaire modifié",
            read =>
            {
                var exists = read.Groups.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
                if (group is null && exists)
                    throw ApiException.InvalidState(F(Messages.Firewall_GroupExists, name));
                if (group is not null && read.Groups.All(g => g.Name != name))
                    throw ApiException.NotFound(F(Messages.Firewall_GroupUnknown, name));
                return group is null ? read.State with { Groups = ClusterFirewallRules.WithGroup(read.State.Groups, name, []) } : read.State;
            },
            (writer, read, token) =>
            {
                List<KeyValuePair<string, string?>> form = [new("group", name), new("comment", request.Comment ?? "")];
                // Comment changed: Proxmox renames the group to itself with "rename" and the version read.
                if (group is not null)
                {
                    form.Add(new("rename", name));
                    if (read.Digest is { Length: > 0 } version)
                        form.Add(new("digest", version));
                }

                return writer.PostAsync($"{Root}/groups", form.Where(f => f.Value is not null).ToList(), token);
            }, ct, check: group is null ? null : (_, token) => GroupWritableAsync(datacenterId, token));
    }

    /// <summary>An existing group is read only as long as a node firewall is unreadable; refusal (audited by the caller).</summary>
    private async Task GroupWritableAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (FirewallGuardRules.GroupReadOnly((await NodeFirewallsAsync(datacenter, ct)).Unreadable) is { } readOnly)
            throw ApiException.InvalidState(readOnly);
    }

    /// <summary>
    ///     Firewall rules of each node; unreadable (error, missing permission) or offline: named in Unreadable (they could reference
    ///     a group: the groups become read only).
    /// </summary>
    private async Task<(Dictionary<string, IReadOnlyList<FirewallRuleDto>> Rules, List<string> Unreadable)> NodeFirewallsAsync(DatacenterRecord datacenter,
        CancellationToken ct)
    {
        var rules = new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(StringComparer.Ordinal);
        var unreadable = new List<string>();
        foreach (var node in await inventory.GetNodesAsync(datacenter, ct))
        {
            if (!node.Online)
            {
                unreadable.Add(node.Name);
                continue;
            }

            try
            {
                rules[node.Name] = (await ReadHostAsync(datacenter, node.Name, ct)).Rules;
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Pare-feu du nœud {Node} illisible pour les groupes : {Message}", node.Name, ex.Message);
                unreadable.Add(node.Name);
            }
        }

        return (rules, unreadable);
    }

    public async Task<ClusterFirewallDto> DeleteGroupAsync(string datacenterId, string group, AppUser user, CancellationToken ct)
    {
        // Referenced by a rule (datacenter, node, VM): Proxmox would leave orphan rules; refusal with what references it.
        var usage = (await GetGroupUsageAsync(datacenterId, ct)).FirstOrDefault(u => u.Group == group);
        return await ChangeAsync(datacenterId, user, $"groupe de sécurité {group} supprimé",
            read =>
            {
                var found = GroupOf(read, group);
                if (FirewallGuardRules.GroupDeleteRefusal(usage, group, usage is null ? "" : UsageText(usage)) is { } refusal)
                    throw ApiException.InvalidState(refusal);
                return read.State with { Groups = ClusterFirewallRules.WithGroup(read.State.Groups, found.Name, null) };
            },
            async (writer, read, token) =>
            {
                // Proxmox refuses to delete a group that has rules: they go first, from the last to the first.
                for (var pos = GroupOf(read, group).Rules.Count - 1; pos >= 0; pos--)
                    await writer.DeleteAsync($"{Root}/groups/{E(group)}/{Pos(pos)}", ct: token);
                await writer.DeleteAsync($"{Root}/groups/{E(group)}", ct: token);
            }, ct);
    }

    public async Task<ClusterFirewallDto> AddGroupRuleAsync(string datacenterId, string group, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type is "group" or "forward")
            throw ApiException.Validation(Messages.Validation_FirewallType);
        await ValidRuleAsync(datacenterId, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, 0);
        return await GroupChangeAsync(datacenterId, group, user, $"groupe {group} : règle ajoutée en tête : {ClusterFirewallRules.Describe(rule)}",
            rules => Placed(ClusterFirewallRules.Added(rules, rule), request.MoveTo),
            (writer, rules, _, token) => AddRuleAtAsync(writer, $"{Root}/groups/{E(group)}", request, rules.Count, token), ct);
    }

    public async Task<ClusterFirewallDto> UpdateGroupRuleAsync(string datacenterId, string group, int pos, FirewallRuleRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Type is "group" or "forward")
            throw ApiException.Validation(Messages.Validation_FirewallType);
        await ValidRuleAsync(datacenterId, request, ct);
        return await GroupChangeAsync(datacenterId, group, user, $"groupe {group} : règle {pos} modifiée",
            rules => Edited(rules, pos, request),
            (writer, rules, digest, token) => WriteGroupRuleEditAsync(writer, group, rules, digest, pos, request, token), ct, ReadVersion(request.Digest));
    }

    public Task<ClusterFirewallDto> DeleteGroupRuleAsync(string datacenterId, string group, int pos, string? digest, AppUser user, CancellationToken ct) =>
        GroupChangeAsync(datacenterId, group, user, $"groupe {group} : règle {pos} supprimée",
            rules =>
            {
                At(rules, pos);
                return ClusterFirewallRules.Removed(rules, pos);
            },
            (writer, _, version, token) => writer.DeleteAsync($"{Root}/groups/{E(group)}/{Pos(pos)}", DigestQuery(version), token), ct, ReadVersion(digest));

    /// <summary>The rules of a group are at "groups/{g}/{pos}" (not "rules/"): same write as <see cref="WriteRuleEditAsync" />.</summary>
    private static async Task WriteGroupRuleEditAsync(ProxmoxClient writer, string group, IReadOnlyList<FirewallRuleDto> rules, string? digest, int pos,
        FirewallRuleRequest request, CancellationToken ct)
    {
        var current = At(rules, pos);
        List<KeyValuePair<string, string?>> version = digest is { Length: > 0 } ? [new("digest", digest)] : [];
        if (ClusterFirewallRules.ToRule(request, pos) with { Sport = current.Sport } != current)
        {
            await writer.PutAsync($"{Root}/groups/{E(group)}/{Pos(pos)}", [.. ClusterFirewallRules.Form(request, current), .. version], ct);
            version = [];
        }

        if (request.MoveTo is { } to && to != pos)
            await writer.PutAsync($"{Root}/groups/{E(group)}/{Pos(pos)}",
                [new("moveto", Pos(ClusterFirewallRules.MoveTo(pos, Math.Clamp(to, 0, rules.Count - 1)))), .. version], ct);
    }

    /// <summary>
    ///     A change of a group's rules: the group changed in the datacenter state (refusal if wilco's access would be cut by
    ///     the datacenter rules that reference it), then each node with a rule referencing it evaluated likewise before sending.
    /// </summary>
    private Task<ClusterFirewallDto> GroupChangeAsync(string datacenterId, string group, AppUser user, string details,
        Func<IReadOnlyList<FirewallRuleDto>, IReadOnlyList<FirewallRuleDto>> change, Func<ProxmoxClient, IReadOnlyList<FirewallRuleDto>, string?, CancellationToken, Task> write,
        CancellationToken ct, string? digest = null) =>
        ChangeAsync(datacenterId, user, details,
            read =>
            {
                var rules = GroupOf(read, group).Rules;
                if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, read.Digest, StringComparison.Ordinal))
                    throw ApiException.Conflict(Messages.Firewall_Changed);
                return read.State with { Groups = ClusterFirewallRules.WithGroup(read.State.Groups, group, change(rules)) };
            },
            (writer, read, token) => write(writer, GroupOf(read, group).Rules, read.Digest, token), ct,
            check: (read, token) => CheckNodesForGroupAsync(datacenterId, read, group, change(GroupOf(read, group).Rules), token));

    /// <summary>
    ///     Nodes with a rule that references the group: their access for wilco evaluated with the changed group; refusal at the first one that
    ///     would be cut. An
    ///     unreadable (or offline) node firewall: group read only, refusal (before, this node was skipped).
    /// </summary>
    private async Task CheckNodesForGroupAsync(string datacenterId, FirewallRead read, string group, IReadOnlyList<FirewallRuleDto> rules, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (nodes, unreadable) = await NodeFirewallsAsync(datacenter, ct);
        if (FirewallGuardRules.GroupReadOnly(unreadable) is { } readOnly)
            throw ApiException.InvalidState(readOnly);
        var after = read.State with { Groups = ClusterFirewallRules.WithGroup(read.State.Groups, group, rules) };
        foreach (var (node, hostRules) in nodes.OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            if (ClusterFirewallRules.GroupUsers(hostRules, group).Count == 0)
                continue;
            var lit = read.State with { Enabled = true };
            if (ClusterFirewallRules.Lockout(ClusterFirewallRules.NodeState(lit, true, hostRules), ClusterFirewallRules.NodeState(after with { Enabled = true }, true, hostRules),
                    wilcoAddress.For(datacenter.Id)) is { } refusal)
                throw ApiException.InvalidState($"{node} : {refusal}");
        }
    }

    public async Task<IReadOnlyList<FirewallGroupUsageDto>> GetGroupUsageAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var read = await ReadAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var (nodeRules, unreadable) = await NodeFirewallsAsync(datacenter, ct);
        var readOnly = FirewallGuardRules.GroupReadOnly(unreadable);

        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        var partial = false;
        var guestRules = new List<(string Name, IReadOnlyList<FirewallRuleDto> Rules)>();
        using var gate = new SemaphoreSlim((int)Math.Clamp(settings.GetInteger(ReseauSettings.ParallelReads), 1, 32));
        await Task.WhenAll(guests.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var context = new GuestContext(datacenter, g);
                var rules = ClusterFirewallParsers.Rules(await reader.GetAsync<JsonElement>($"{context.Path}/firewall/rules", ct: ct));
                lock (guestRules)
                    guestRules.Add((g.Name, rules));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Pare-feu de {Guest} illisible pour les groupes : {Message}", g.Name, ex.Message);
                partial = true;
            }
            finally
            {
                gate.Release();
            }
        }));

        return [.. read.Groups.Select(g => new FirewallGroupUsageDto
        {
            Group = g.Name, DatacenterRules = ClusterFirewallRules.GroupUsers(read.State.Rules, g.Name),
            Nodes = [.. nodeRules.Where(n => ClusterFirewallRules.GroupUsers(n.Value, g.Name).Count > 0).Select(n => n.Key).Order(StringComparer.Ordinal)],
            Guests = [.. guestRules.Where(r => ClusterFirewallRules.GroupUsers(r.Rules, g.Name).Count > 0).Select(r => r.Name).Order(StringComparer.Ordinal)],
            Partial = partial, ReadOnly = readOnly
        })];
    }

    private static string UsageText(FirewallGroupUsageDto usage) =>
        string.Join(Words.Semicolon, new[]
        {
            usage.DatacenterRules.Count > 0 ? F(Messages.Firewall_GroupUsers_Datacenter, usage.DatacenterRules.Count) : null,
            usage.Nodes.Count > 0 ? F(Messages.Firewall_GroupUsers_Nodes, string.Join(", ", usage.Nodes)) : null,
            usage.Guests.Count > 0 ? F(Messages.Firewall_GroupUsers_Guests, usage.Guests.Count) : null
        }.Where(t => t is not null));

    private static FirewallGroupDto GroupOf(FirewallRead read, string group) =>
        read.Groups.FirstOrDefault(g => g.Name == group) ?? throw ApiException.NotFound(F(Messages.Firewall_GroupUnknown, group));

    // ------------------------------------------------------------------ VNet (SDN)

    public async Task<ClusterFirewallDto> GetVnetAsync(string datacenterId, string vnet, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var read = await ReadAsync(datacenter, ct);
        return VnetDto(datacenter, read, vnet, await ReadVnetAsync(datacenter, vnet, ct));
    }

    public Task<ClusterFirewallDto> SetVnetOptionsAsync(string datacenterId, string vnet, VnetFirewallOptionsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Valid(FirewallValidator.VnetOptions(request));
        return VnetChangeAsync(datacenterId, vnet, user,
            $"VNet {vnet} : {(request.Enabled ? "activé" : "désactivé")}, transfert {request.PolicyForward}, journal {request.LogLevelForward}",
            (writer, _, token) => writer.PutAsync($"{VnetRoot(vnet)}/options",
            [
                new("enable", request.Enabled ? "1" : "0"), new("policy_forward", request.PolicyForward), new("log_level_forward", request.LogLevelForward)
            ], token), ct);
    }

    public async Task<ClusterFirewallDto> AddVnetRuleAsync(string datacenterId, string vnet, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Type = "forward" };
        await ValidRuleAsync(datacenterId, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, 0);
        return await VnetChangeAsync(datacenterId, vnet, user, $"VNet {vnet} : règle ajoutée en tête : {ClusterFirewallRules.Describe(rule)}",
            async (writer, rules, token) =>
            {
                if (ClusterFirewallRules.Duplicate(rules.Rules, rule) is { } same)
                    throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Firewall_DuplicateRule, same));
                await writer.PostAsync($"{VnetRoot(vnet)}/rules", ClusterFirewallRules.Form(request, null), token);
                if (request.MoveTo is > 0 and var to)
                    await writer.PutAsync($"{VnetRoot(vnet)}/rules/0", [new("moveto", Pos(ClusterFirewallRules.MoveTo(0, Math.Min(to, rules.Rules.Count))))], token);
            }, ct);
    }

    public async Task<ClusterFirewallDto> UpdateVnetRuleAsync(string datacenterId, string vnet, int pos, FirewallRuleRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Type = "forward" };
        await ValidRuleAsync(datacenterId, request, ct);
        var known = ReadVersion(request.Digest);
        return await VnetChangeAsync(datacenterId, vnet, user, $"VNet {vnet} : règle {pos} modifiée",
            (writer, read, token) =>
            {
                if (!string.Equals(known, read.Digest, StringComparison.Ordinal))
                    throw ApiException.Conflict(Messages.Firewall_Changed);
                return WriteRuleEditAsync(writer, VnetRoot(vnet), read.Rules, read.Digest, pos, request, token);
            }, ct);
    }

    public Task<ClusterFirewallDto> DeleteVnetRuleAsync(string datacenterId, string vnet, int pos, string? digest, AppUser user, CancellationToken ct)
    {
        var known = ReadVersion(digest);
        return VnetChangeAsync(datacenterId, vnet, user, $"VNet {vnet} : règle {pos} supprimée",
            (writer, read, token) =>
            {
                if (!string.Equals(known, read.Digest, StringComparison.Ordinal))
                    throw ApiException.Conflict(Messages.Firewall_Changed);
                At(read.Rules, pos);
                return writer.DeleteAsync($"{VnetRoot(vnet)}/rules/{Pos(pos)}", DigestQuery(read.Digest), token);
            }, ct);
    }

    /// <summary>A change of a VNet's firewall: read again, armed write, audit (success and failure), VNet read again for the screen.</summary>
    private async Task<ClusterFirewallDto> VnetChangeAsync(string datacenterId, string vnet, AppUser user, string details,
        Func<ProxmoxClient, VnetFirewall, CancellationToken, Task> write, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = vnet, Datacenter = datacenter, Details = details };
        string? number;
        try
        {
            var current = await ReadVnetAsync(datacenter, vnet, ct);
            await write(clients.CreateWriter(datacenter, user), current, ct);
            number = await audit.LogAsync(user, AuditActions.Firewall, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed });
            logger.LogInformation("Pare-feu du VNet {Vnet} ({Datacenter}) : {Details} par {User}", vnet, datacenter.Name, details, user.Email);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Firewall, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            if (ex.Message.Contains(ModifiedReason, StringComparison.OrdinalIgnoreCase))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            throw;
        }

        var dto = VnetDto(datacenter, await ReadAsync(datacenter, ct), vnet, await ReadVnetAsync(datacenter, vnet, ct));
        return dto with { OperationNumber = string.IsNullOrEmpty(number) ? null : number };
    }

    private ClusterFirewallDto VnetDto(DatacenterRecord datacenter, FirewallRead read, string vnet, VnetFirewall fw) =>
        ToDto(datacenter, read) with
        {
            Vnet = vnet, Enabled = fw.Enabled, Rules = fw.Rules, Digest = fw.Digest, DatacenterEnabled = read.State.Enabled, PolicyForward = fw.PolicyForward,
            LogLevelForward = fw.LogLevelForward
        };

    /// <summary>
    ///     Firewall of a VNet (GET cluster/sdn/vnets/{v}/firewall/options and rules, PVE 8.3+); unknown VNet: 404; older Proxmox (route
    ///     absent): clear refusal.
    /// </summary>
    private async Task<VnetFirewall> ReadVnetAsync(DatacenterRecord datacenter, string vnet, CancellationToken ct)
    {
        // Name refused: named message, before Proxmox (which would answer "Parameter verification failed").
        Valid(SdnValidator.Name(vnet));
        var reader = clients.CreateReader(datacenter);
        try
        {
            var optionsTask = reader.GetAsync<JsonElement>($"{VnetRoot(vnet)}/options", ct: ct);
            var rules = await reader.GetAsync<JsonElement>($"{VnetRoot(vnet)}/rules", ct: ct);
            var options = await optionsTask;
            var isObject = options.ValueKind == JsonValueKind.Object;
            return new VnetFirewall(isObject && NodeParsers.Flag(options, "enable"), ClusterFirewallParsers.Rules(rules), ClusterFirewallParsers.Digest(rules, options),
                (isObject ? NodeParsers.Text(options, "policy_forward") : null) ?? "ACCEPT", (isObject ? NodeParsers.Text(options, "log_level_forward") : null) ?? "nolog");
        }
        catch (ProxmoxApiException ex) when (VnetAbsent(ex))
        {
            throw ApiException.NotFound(F(Messages.Firewall_VnetUnknown, vnet));
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status501NotImplemented || ex.Message.Contains("not implemented", StringComparison.OrdinalIgnoreCase))
        {
            throw ApiException.InvalidState(F(Messages.Firewall_VnetUnsupported, ex.Message));
        }
    }

    /// <summary>VNet absent or without a firewall: Proxmox answers "Bad Request" (400, without detail) or "does not exist"; a refused name keeps
    /// its reason.</summary>
    private static bool VnetAbsent(ProxmoxApiException ex) =>
        !ex.Message.Contains("verification failed", StringComparison.OrdinalIgnoreCase)
        && (ex.ProxmoxStatus is StatusCodes.Status400BadRequest or StatusCodes.Status404NotFound
            || ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase));

    private static string VnetRoot(string vnet) => $"cluster/sdn/vnets/{E(vnet)}/firewall";

    private sealed record VnetFirewall(bool Enabled, IReadOnlyList<FirewallRuleDto> Rules, string? Digest, string PolicyForward, string LogLevelForward);
}
