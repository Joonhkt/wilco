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
    /// <summary>Options, rules, address lists, aliases and groups of the datacenter firewall, with wilco's access according to them.</summary>
    Task<ClusterFirewallDto> GetAsync(string datacenterId, CancellationToken ct);

    Task<ClusterFirewallDto> SetOptionsAsync(string datacenterId, FirewallOptionsRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> AddRuleAsync(string datacenterId, FirewallRuleRequest request, AppUser user, CancellationToken ct);
    /// <summary>Edits the rule at this position; <see cref="FirewallRuleRequest.Digest" />: version read with the list (refused if it has
    /// changed).</summary>
    Task<ClusterFirewallDto> UpdateRuleAsync(string datacenterId, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes the rule at this position; <paramref name="digest" />: version read with the list (refused if it has changed).</summary>
    Task<ClusterFirewallDto> DeleteRuleAsync(string datacenterId, int pos, string? digest, AppUser user, CancellationToken ct);

    /// <summary>Adds at the top the rules that let wilco reach the interface (8006) and SSH (22), those that are missing.</summary>
    Task<ClusterFirewallDto> AddAccessRulesAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>Adds at the top the rule that opens Ceph (Ceph macro) from the cluster network, before an input DROP.</summary>
    Task<ClusterFirewallDto> AddCephRuleAsync(string datacenterId, AppUser user, CancellationToken ct);

    Task<ClusterFirewallDto> AddIpSetAsync(string datacenterId, FirewallIpSetRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> DeleteIpSetAsync(string datacenterId, string name, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> AddIpSetEntryAsync(string datacenterId, string name, FirewallIpSetEntryRequest request, AppUser user, CancellationToken ct);
    Task<ClusterFirewallDto> DeleteIpSetEntryAsync(string datacenterId, string name, string cidr, AppUser user, CancellationToken ct);

    /// <summary>Adds (<paramref name="name" /> null) or edits an alias.</summary>
    Task<ClusterFirewallDto> SaveAliasAsync(string datacenterId, string? name, FirewallAliasRequest request, AppUser user, CancellationToken ct);

    Task<ClusterFirewallDto> DeleteAliasAsync(string datacenterId, string name, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Firewall profiles: rules read from the datacenter (<paramref name="node" /> null) or from a node, current state, and the refusal that
    ///     applying them would get (wilco's access cut), without writing anything.
    /// </summary>
    Task<FirewallProfileTargetRead> PreviewProfilesAsync(string datacenterId, string? node, IReadOnlyList<FirewallProfileResolved> profiles, CancellationToken ct);

    /// <summary>
    ///     Applies the profiles to the firewall of the datacenter (<paramref name="node" /> null) or of a node: only their marked rules are
    ///     replaced, options set; refused if wilco's access (8006, 22) would be cut. Audited; returns the operation no. (null: nothing to do).
    /// </summary>
    Task<string?> ApplyProfilesAsync(string datacenterId, string? node, IReadOnlyList<FirewallProfileResolved> profiles, AppUser user, CancellationToken ct);
}

/// <summary>Firewall of a target read for profiles: rules, enabled, policies, plan and possible refusal of the application.</summary>
public sealed record FirewallProfileTargetRead(bool Enabled, string PolicyIn, string PolicyOut, FirewallProfilePlan Plan, string? Refusal);

/// <summary>
///     Datacenter firewall (Firewall tab of the page): reading of /cluster/firewall, and each change by the armed client
///     (arming veto), audited on success as on failure. Before writing, the resulting state is evaluated by
///     <see cref="ClusterFirewallRules.Lockout" />: a change that would cut wilco's access to the nodes (8006, 22) is refused, with
///     "Add the access rules" to protect it. A rule designated by its position is edited with the version read ("digest"),
///     checked here then by Proxmox: if the list has changed, refusal. The cluster network (opened by default by Proxmox) and Ceph are read
///     to evaluate the access and warn that an input DROP would cut Ceph.
/// </summary>
internal sealed partial class ClusterFirewallService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IWilcoAddress wilcoAddress,
    IAuditService audit,
    CephNodeMemory cephNodes,
    ISettingsService settings,
    FirewallGuardService guard,
    OwnVmFirewall ownVm,
    ILogger<ClusterFirewallService> logger) : IClusterFirewallService
{
    private const string Root = "cluster/firewall";

    /// <summary>Reason Proxmox gives when the sent version is no longer that of the file (PVE::Tools::assert_if_modified).</summary>
    internal const string ModifiedReason = "detected modified configuration";

    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<ClusterFirewallDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var read = await ReadAsync(datacenter, ct);
        return ToDto(datacenter, read) with { WriteBlocked = await guard.BlockedAsync(datacenter, await GuardNodesAsync(datacenter, ct), ct) };
    }

    /// <summary>Online nodes of the datacenter: cluster.fw (rules, lists, aliases, groups) affects each of them, the guard is set there.</summary>
    private async Task<IReadOnlyList<string>> GuardNodesAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        [.. (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal)];

    public Task<ClusterFirewallDto> SetOptionsAsync(string datacenterId, FirewallOptionsRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Valid(FirewallValidator.Options(request));
        var details = $"options : {(request.Enabled ? "activé" : "désactivé")}, entrée {request.PolicyIn}, sortie {request.PolicyOut}";
        return ChangeAsync(datacenterId, user, details,
            read => read.State with { Enabled = request.Enabled, PolicyIn = request.PolicyIn, PolicyOut = request.PolicyOut },
            (writer, _, token) => writer.PutAsync($"{Root}/options",
            [
                new("enable", request.Enabled ? "1" : "0"), new("policy_in", request.PolicyIn), new("policy_out", request.PolicyOut)
            ], token), ct);
    }

    public async Task<ClusterFirewallDto> AddRuleAsync(string datacenterId, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ValidRuleAsync(datacenterId, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, 0);
        return await ChangeAsync(datacenterId, user, $"règle ajoutée en tête : {ClusterFirewallRules.Describe(rule)}",
            read => ClusterFirewallRules.Duplicate(read.State.Rules, rule) is { } same
                ? throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Firewall_DuplicateRule, same))
                : read.State with { Rules = ClusterFirewallRules.Added(read.State.Rules, rule) },
            // Proxmox inserts it at the top: placed lower, sent disabled then enabled at its place.
            (writer, read, token) => AddRuleAtAsync(writer, $"{Root}/rules", request, read.State.Rules.Count, token), ct, after: read => request.MoveTo is > 0 and var to ? read with { Rules = ClusterFirewallRules.Moved(read.Rules, 0, to) } : read);
    }

    public async Task<ClusterFirewallDto> UpdateRuleAsync(string datacenterId, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ValidRuleAsync(datacenterId, request, ct);
        var rule = ClusterFirewallRules.ToRule(request, pos);
        var moved = request.MoveTo is { } moveTo && moveTo != pos ? $", déplacée en {moveTo}" : "";
        return await ChangeAsync(datacenterId, user, $"règle {pos} modifiée : {ClusterFirewallRules.Describe(rule)}{moved}",
            read =>
            {
                var current = RuleAt(read, pos);
                var rules = ClusterFirewallRules.Replaced(read.State.Rules, pos, rule with { Sport = current.Sport });
                if (request.MoveTo is { } to && to != pos)
                    rules = ClusterFirewallRules.Moved(rules, pos, to);
                return read.State with { Rules = rules };
            },
            async (writer, read, token) =>
            {
                var current = RuleAt(read, pos);
                var digest = Digest(read);
                if (ClusterFirewallRules.ToRule(request, pos) with { Sport = current.Sport } != current)
                {
                    await writer.PutAsync($"{Root}/rules/{Pos(pos)}", [.. ClusterFirewallRules.Form(request, current), .. digest], token);
                    digest = [];
                }

                if (request.MoveTo is { } to && to != pos)
                {
                    var target = Math.Clamp(to, 0, read.State.Rules.Count - 1);
                    await writer.PutAsync($"{Root}/rules/{Pos(pos)}", [new("moveto", Pos(ClusterFirewallRules.MoveTo(pos, target))), .. digest], token);
                }
            }, ct,
            describe: read => $"règle {pos} modifiée : {ClusterFirewallRules.DescribeChange(RuleAt(read, pos), rule with { Sport = RuleAt(read, pos).Sport })}{moved}",
            digest: ReadVersion(request.Digest));
    }

    public Task<ClusterFirewallDto> DeleteRuleAsync(string datacenterId, int pos, string? digest, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, $"règle {pos} supprimée",
            read =>
            {
                RuleAt(read, pos);
                return read.State with { Rules = ClusterFirewallRules.Removed(read.State.Rules, pos) };
            },
            (writer, read, token) => writer.DeleteAsync($"{Root}/rules/{Pos(pos)}", Digest(read).ToDictionary(), token), ct,
            describe: read => $"règle {pos} supprimée : {ClusterFirewallRules.Describe(RuleAt(read, pos))}",
            digest: ReadVersion(digest));

    public Task<ClusterFirewallDto> AddAccessRulesAsync(string datacenterId, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, $"règles d'accès de {AppIdentity.Name} ajoutées en tête",
            read =>
            {
                var access = ClusterFirewallRules.Access(read.State, wilcoAddress.For(datacenterId));
                if (access.WilcoAddress is null)
                    throw ApiException.InvalidState(Messages.Firewall_Lockout_NoAddress);
                var rules = read.State.Rules;
                foreach (var add in ClusterFirewallRules.AccessRules(access).Reverse())
                    rules = ClusterFirewallRules.Added(rules, ClusterFirewallRules.ToRule(add, 0));
                return read.State with { Rules = rules };
            },
            async (writer, read, token) =>
            {
                var missing = ClusterFirewallRules.AccessRules(ClusterFirewallRules.Access(read.State, wilcoAddress.For(datacenterId)));
                if (missing.Count == 0)
                    throw ApiException.InvalidState(Messages.Firewall_AccessPresent);
                // Inserted at the top one by one: the last one sent is the first.
                foreach (var add in missing.Reverse())
                    await writer.PostAsync($"{Root}/rules", ClusterFirewallRules.Form(add, null), token);
            }, ct);

    public Task<ClusterFirewallDto> AddCephRuleAsync(string datacenterId, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, "règle Ceph ajoutée en tête",
            read => read.State with { Rules = ClusterFirewallRules.Added(read.State.Rules, ClusterFirewallRules.ToRule(CephRule(read), 0)) },
            (writer, read, token) => writer.PostAsync($"{Root}/rules", ClusterFirewallRules.Form(CephRule(read), null), token), ct,
            describe: read => $"règle Ceph ajoutée en tête : {ClusterFirewallRules.Describe(ClusterFirewallRules.ToRule(CephRule(read), 0))}");

    /// <summary>Ceph rule from the cluster network; refused without Ceph, without a known network, or if Ceph is already open.</summary>
    private static FirewallRuleRequest CephRule(FirewallRead read)
    {
        if (!read.HasCeph || read.State.LocalNetwork is not { } network)
            throw ApiException.InvalidState(Messages.Firewall_CephUnknown);
        return ClusterFirewallRules.CephRuleMissing(read.State)
            ? ClusterFirewallRules.CephRule(network)
            : throw ApiException.InvalidState(Messages.Firewall_CephPresent);
    }

    public Task<ClusterFirewallDto> AddIpSetAsync(string datacenterId, FirewallIpSetRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Valid(FirewallValidator.IpSet(request));
        return ChangeAsync(datacenterId, user, $"liste d'adresses {request.Name} créée",
            read => ClusterFirewallRules.HasIpSet(read.State, request.Name)
                ? throw ApiException.InvalidState(F(Messages.Firewall_IpSetExists, request.Name))
                : read.State with { IpSets = [.. read.State.IpSets, new FirewallIpSetDto { Name = request.Name, Comment = request.Comment }] },
            (writer, _, token) => writer.PostAsync($"{Root}/ipset", Optional([new("name", request.Name)], ("comment", request.Comment)), token), ct);
    }

    public Task<ClusterFirewallDto> DeleteIpSetAsync(string datacenterId, string name, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, $"liste d'adresses {name} supprimée",
            read =>
            {
                SetOf(read, name);
                // Still referenced by a rule: deleting it would make the rule wrong (Proxmox would ignore it), refusal with the rules.
                if (ClusterFirewallRules.IpSetUsers(read.State, name) is { Count: > 0 } users)
                    throw ApiException.InvalidState(F(Messages.Firewall_IpSetInUse, name, string.Join(Words.Semicolon, users)));
                return read.State with { IpSets = read.State.IpSets.Where(s => s.Name != name).ToList() };
            },
            async (writer, read, token) =>
            {
                // Proxmox refuses to delete a list that has entries: they go first.
                foreach (var entry in SetOf(read, name).Entries)
                    await writer.DeleteAsync($"{Root}/ipset/{E(name)}/{E(entry.Cidr)}", ct: token);
                await writer.DeleteAsync($"{Root}/ipset/{E(name)}", ct: token);
            }, ct);

    public Task<ClusterFirewallDto> AddIpSetEntryAsync(string datacenterId, string name, FirewallIpSetEntryRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Valid(FirewallValidator.IpSetEntry(request));
        var entry = new FirewallIpSetEntryDto { Cidr = request.Cidr.Trim(), Comment = request.Comment, NoMatch = request.NoMatch };
        var form = Optional([new("cidr", entry.Cidr)], ("comment", request.Comment));
        if (request.NoMatch)
            form.Add(new KeyValuePair<string, string?>("nomatch", "1"));
        return ChangeAsync(datacenterId, user, $"liste {name} : {entry.Cidr}{(entry.NoMatch ? " (exclue)" : "")} ajoutée",
            read =>
            {
                var set = SetOf(read, name);
                if (ClusterFirewallRules.HasEntry(set, entry.Cidr))
                    throw ApiException.InvalidState(F(Messages.Firewall_EntryExists, entry.Cidr, set.Name));
                return read.State with { IpSets = read.State.IpSets.Select(s => s.Name == set.Name ? s with { Entries = [.. s.Entries, entry] } : s).ToList() };
            },
            (writer, _, token) => writer.PostAsync($"{Root}/ipset/{E(name)}", form, token), ct);
    }

    public Task<ClusterFirewallDto> DeleteIpSetEntryAsync(string datacenterId, string name, string cidr, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, $"liste {name} : {cidr} retirée",
            read =>
            {
                if (SetOf(read, name).Entries.All(e => e.Cidr != cidr))
                    throw ApiException.NotFound(F(Messages.Firewall_EntryUnknown, cidr, name));
                return read.State with
                {
                    IpSets = read.State.IpSets.Select(s => s.Name == name ? s with { Entries = s.Entries.Where(e => e.Cidr != cidr).ToList() } : s).ToList()
                };
            },
            (writer, _, token) => writer.DeleteAsync($"{Root}/ipset/{E(name)}/{E(cidr)}", ct: token), ct);

    public Task<ClusterFirewallDto> SaveAliasAsync(string datacenterId, string? name, FirewallAliasRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Name = name ?? request.Name, Cidr = request.Cidr.Trim() };
        Valid(FirewallValidator.Alias(request));
        var alias = new FirewallAliasDto { Name = request.Name, Cidr = request.Cidr, Comment = request.Comment };
        return ChangeAsync(datacenterId, user, $"alias {alias.Name} = {alias.Cidr} {(name is null ? "ajouté" : "modifié")}",
            read =>
            {
                var exists = read.State.Aliases.Any(a => a.Name == alias.Name);
                if (name is null && ClusterFirewallRules.HasAlias(read.State, alias.Name))
                    throw ApiException.InvalidState(F(Messages.Firewall_AliasExists, alias.Name));
                if (name is not null && !exists)
                    throw ApiException.NotFound(F(Messages.Firewall_AliasUnknown, alias.Name));
                // "local_network" changed: the cluster network that Proxmox will open is simulated with the new alias.
                return ClusterFirewallRules.WithAliases(read.State, [.. read.State.Aliases.Where(a => a.Name != alias.Name), alias]);
            },
            (writer, _, token) => name is null
                ? writer.PostAsync($"{Root}/aliases", Optional([new("name", alias.Name), new("cidr", alias.Cidr)], ("comment", alias.Comment)), token)
                : writer.PutAsync($"{Root}/aliases/{E(alias.Name)}", Optional([new("cidr", alias.Cidr)], ("comment", alias.Comment)), token), ct);
    }

    public Task<ClusterFirewallDto> DeleteAliasAsync(string datacenterId, string name, AppUser user, CancellationToken ct) =>
        ChangeAsync(datacenterId, user, $"alias {name} supprimé",
            read =>
            {
                if (read.State.Aliases.All(a => a.Name != name))
                    throw ApiException.NotFound(F(Messages.Firewall_AliasUnknown, name));
                // Still referenced (rule, group, address list): refusal with what references it.
                if (ClusterFirewallRules.AliasUsers(read.State, name) is { Count: > 0 } users)
                    throw ApiException.InvalidState(F(Messages.Firewall_AliasInUse, name, string.Join(Words.Semicolon, users)));
                return ClusterFirewallRules.WithAliases(read.State, read.State.Aliases.Where(a => a.Name != name).ToList());
            },
            (writer, _, token) => writer.DeleteAsync($"{Root}/aliases/{E(name)}", ct: token), ct);

    // ------------------------------------------------------------------ profils de pare-feu

    public async Task<FirewallProfileTargetRead> PreviewProfilesAsync(string datacenterId, string? node, IReadOnlyList<FirewallProfileResolved> profiles,
        CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var read = await ReadAsync(datacenter, ct);
        if (node is null)
        {
            var plan = FirewallProfileRules.Plan(read.State.Rules, profiles);
            return new FirewallProfileTargetRead(read.State.Enabled, read.State.PolicyIn, read.PolicyOut, plan,
                ClusterFirewallRules.Lockout(read.State, ClusterAfter(read, plan, profiles), wilcoAddress.For(datacenter.Id)));
        }

        var host = await ReadNodeAsync(datacenter, node, ct);
        var nodePlan = FirewallProfileRules.Plan(host.Rules, profiles);
        return new FirewallProfileTargetRead(host.Enabled, read.State.PolicyIn, read.PolicyOut, nodePlan, NodeLockout(wilcoAddress.For(datacenter.Id), read, host, nodePlan, profiles));
    }

    public async Task<string?> ApplyProfilesAsync(string datacenterId, string? node, IReadOnlyList<FirewallProfileResolved> profiles, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        var names = string.Join(", ", profiles.Select(p => p.Name));
        if (node is null)
        {
            var preview = await PreviewProfilesAsync(datacenterId, null, profiles, ct);
            if (preview.Plan.RulesUnchanged && ClusterOptions(preview, profiles).Count == 0)
                return null;
            var dto = await ChangeAsync(datacenterId, user, $"profils {names} appliqués au datacenter",
                read => ClusterAfter(read, FirewallProfileRules.Plan(read.State.Rules, profiles), profiles),
                async (writer, read, token) =>
                {
                    var plan = FirewallProfileRules.Plan(read.State.Rules, profiles);
                    var options = ClusterOptions(new FirewallProfileTargetRead(read.State.Enabled, read.State.PolicyIn, read.PolicyOut, plan, null), profiles);
                    await WriteProfileRulesAsync(writer, Root, read.State.Rules, plan, options, token);
                }, ct, action: AuditActions.FirewallProfileApply);
            return dto.OperationNumber;
        }

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var details = $"profils {names} appliqués au nœud {node}";
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var read = await ReadAsync(datacenter, ct);
            var host = await ReadNodeAsync(datacenter, node, ct);
            var plan = FirewallProfileRules.Plan(host.Rules, profiles);
            var enable = profiles.Any(p => p.EnableFirewall) && !host.Enabled;
            if (plan.RulesUnchanged && !enable)
                return null;
            if (NodeLockout(wilcoAddress.For(datacenter.Id), read, host, plan, profiles) is { } refusal)
                throw ApiException.InvalidState(refusal);
            // A node has no policies of its own (set at the datacenter): only the activation is set. Automatic rollback set on the node.
            List<KeyValuePair<string, string?>> options = enable ? [new("enable", "1")] : [];
            await guard.RunAsync(datacenter, user, [node], details,
                writer => WriteProfileRulesAsync(writer, $"nodes/{E(node)}/firewall", host.Rules, plan, options, ct), ct);
            var number = await audit.LogAsync(user, AuditActions.FirewallProfileApply, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed });
            logger.LogInformation("Pare-feu de {Node} ({Datacenter}) : {Details} par {User}", node, datacenter.Name, details, user.Email);
            return number;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.FirewallProfileApply, AuditEntityTypes.Node, node, context.Failed(ex.Message, stopwatch.Elapsed));
            if (ex.Message.Contains(ModifiedReason, StringComparison.OrdinalIgnoreCase))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            throw;
        }
    }

    /// <summary>
    ///     Write of a plan made from <paramref name="rules" />: profile rules inserted at the top, from the last to the first, then the old marked
    ///     rules removed, then options set. New rules first: a write that stops halfway leaves both, never a target without its rules (applied
    ///     again, the marked ones are cleaned up). The list is read again before the first write and before each removal, its version sent
    ///     along: another list than the expected one and nothing more is removed, the positions no longer being those of the plan. Options last:
    ///     the policy cuts nothing before the rules that open are in place.
    /// </summary>
    internal static async Task WriteProfileRulesAsync(ProxmoxClient writer, string root, IReadOnlyList<FirewallRuleDto> rules, FirewallProfilePlan plan,
        IReadOnlyList<KeyValuePair<string, string?>> options, CancellationToken ct)
    {
        var expected = rules.Select((r, i) => r with { Pos = i }).ToList();
        if (!plan.RulesUnchanged)
            await ExpectAsync(0);
        foreach (var rule in plan.Adds.Reverse())
            await writer.PostAsync($"{root}/rules", ClusterFirewallRules.Form(rule, null), ct);
        foreach (var pos in plan.Deletes)
        {
            await writer.DeleteAsync($"{root}/rules/{Pos(pos + plan.Adds.Count)}", DigestQuery(await ExpectAsync(plan.Adds.Count)), ct);
            expected.RemoveAt(expected.FindIndex(r => r.Pos == pos));
        }

        if (options.Count > 0)
            await writer.PutAsync($"{root}/options", options, ct);

        // The rules of the plan are still there, moved down by the ones just added; returns the version read.
        async Task<string?> ExpectAsync(int added)
        {
            var json = await writer.GetAsync<JsonElement>($"{root}/rules", ct: ct);
            var now = ClusterFirewallParsers.Rules(json);
            if (now.Count != expected.Count + added || !now.Skip(added).Select(r => r with { Pos = 0 }).SequenceEqual(expected.Select(r => r with { Pos = 0 })))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            return ClusterFirewallParsers.Digest(json, default);
        }
    }

    /// <summary>Datacenter options to change: activation, input and output policies set by the profiles and different.</summary>
    private static List<KeyValuePair<string, string?>> ClusterOptions(FirewallProfileTargetRead read, IReadOnlyList<FirewallProfileResolved> profiles)
    {
        var options = new List<KeyValuePair<string, string?>>();
        if (profiles.Any(p => p.EnableFirewall) && !read.Enabled)
            options.Add(new("enable", "1"));
        if (FirewallProfileRules.PolicyIn(profiles) is { } policyIn && policyIn != read.PolicyIn)
            options.Add(new("policy_in", policyIn));
        if (FirewallProfileRules.PolicyOut(profiles) is { } policyOut && policyOut != read.PolicyOut)
            options.Add(new("policy_out", policyOut));
        return options;
    }

    private static FirewallState ClusterAfter(FirewallRead read, FirewallProfilePlan plan, IReadOnlyList<FirewallProfileResolved> profiles) =>
        read.State with
        {
            Rules = plan.Result, Enabled = read.State.Enabled || profiles.Any(p => p.EnableFirewall),
            PolicyIn = FirewallProfileRules.PolicyIn(profiles) ?? read.State.PolicyIn,
            PolicyOut = FirewallProfileRules.PolicyOut(profiles) ?? read.State.PolicyOut
        };

    /// <summary>
    ///     Refusal of a profile plan on a node: wilco's access cut as is, or the day the datacenter firewall (off or not) and
    ///     that of the node are turned on; null: nothing to object.
    /// </summary>
    private static string? NodeLockout(string? ownAddress, FirewallRead read, NodeFirewall host, FirewallProfilePlan plan, IReadOnlyList<FirewallProfileResolved> profiles)
    {
        var (before, after) = NodeStates(read, host, plan, profiles);
        if (ClusterFirewallRules.Lockout(before, after, ownAddress) is { } refusal)
            return refusal;
        var lit = read.State with { Enabled = true };
        return ClusterFirewallRules.Lockout(ClusterFirewallRules.NodeState(lit, true, host.Rules), ClusterFirewallRules.NodeState(lit, true, plan.Result), ownAddress);
    }

    /// <summary>
    ///     wilco's access to a node before and after: the node rules evaluated before those of the datacenter, firewall active only if that of the
    ///     datacenter is; lists, aliases, cluster network and input policy of the datacenter.
    /// </summary>
    private static (FirewallState Before, FirewallState After) NodeStates(FirewallRead read, NodeFirewall host, FirewallProfilePlan plan,
        IReadOnlyList<FirewallProfileResolved> profiles)
    {
        var before = read.State with { Enabled = read.State.Enabled && host.Enabled, Rules = [.. host.Rules, .. read.State.Rules] };
        var after = read.State with
        {
            Enabled = read.State.Enabled && (host.Enabled || profiles.Any(p => p.EnableFirewall)), Rules = [.. plan.Result, .. read.State.Rules]
        };
        return (before, after);
    }

    /// <summary>Firewall of a node (GET nodes/{n}/firewall/options and rules); "enable" absent: active (Proxmox default for a host).</summary>
    private async Task<NodeFirewall> ReadNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"nodes/{E(node)}/firewall/options", ct: ct);
        var rules = await reader.GetAsync<JsonElement>($"nodes/{E(node)}/firewall/rules", ct: ct);
        var options = await optionsTask;
        var enabled = options.ValueKind != JsonValueKind.Object || !options.TryGetProperty("enable", out _) || ClusterFirewallParsers.Options(options).Enabled;
        return new NodeFirewall(enabled, ClusterFirewallParsers.Rules(rules), ClusterFirewallParsers.Digest(rules, options));
    }

    private sealed record NodeFirewall(bool Enabled, IReadOnlyList<FirewallRuleDto> Rules, string? Digest);

    // ------------------------------------------------------------------ common core

    /// <summary>Version of the list read by the caller, required for a rule designated by its position: without it, another rule may be there by now.</summary>
    internal static string ReadVersion(string? digest) =>
        string.IsNullOrWhiteSpace(digest) ? throw ApiException.Validation(Messages.Firewall_NoVersion) : digest.Trim();

    /// <summary>
    ///     A change: firewall read again, version compared with the one the screen read (<paramref name="digest" />, refusal if the list has
    ///     changed), audit detail taken from the state read (<paramref name="describe" />: the rule before and after), resulting state evaluated
    ///     (refusal
    ///     if it would cut wilco's access), write by the armed client, audit (success and failure), then the firewall read again for the screen.
    /// </summary>
    private async Task<ClusterFirewallDto> ChangeAsync(string datacenterId, AppUser user, string details, Func<FirewallRead, FirewallState> simulate,
        Func<ProxmoxClient, FirewallRead, CancellationToken, Task> write, CancellationToken ct, Func<FirewallState, FirewallState>? after = null,
        Func<FirewallRead, string>? describe = null, string? digest = null, string action = AuditActions.Firewall,
        Func<FirewallRead, CancellationToken, Task>? check = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Details = details };
        string? number;
        try
        {
            var read = await ReadAsync(datacenter, ct);
            if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, read.Digest, StringComparison.Ordinal))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            if (describe is not null)
            {
                details = describe(read);
                context = context with { Details = details };
            }

            var state = simulate(read);
            if (after is not null)
                state = after(state);
            if (ClusterFirewallRules.Lockout(read.State, state, wilcoAddress.For(datacenter.Id)) is { } refusal)
                throw ApiException.InvalidState(refusal);
            if (check is not null)
                await check(read, ct);
            await ownVm.CheckClusterAsync(datacenter, read.State, state, ct);
            // cluster.fw is read by every node: automatic rollback set on all the online ones.
            await guard.RunAsync(datacenter, user, await GuardNodesAsync(datacenter, ct), context.Details ?? details,
                writer => write(writer, read, ct), ct);
            number = await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed });
            logger.LogInformation("Pare-feu de {Datacenter} : {Details} par {User}", datacenter.Name, details, user.Email);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            // Version refused by Proxmox (list changed between the new reading and the write): same refusal as the check above.
            if (ex.Message.Contains(ModifiedReason, StringComparison.OrdinalIgnoreCase))
                throw ApiException.Conflict(Messages.Firewall_Changed);
            throw;
        }

        // Operation no. returned with the firewall read again: the toast shows it.
        return ToDto(datacenter, await ReadAsync(datacenter, ct)) with
        {
            OperationNumber = string.IsNullOrEmpty(number) ? null : number,
            WriteBlocked = await guard.BlockedAsync(datacenter, await GuardNodesAsync(datacenter, ct), ct)
        };
    }

    /// <summary>Macros of the targeted Proxmox, read only when the rule references one (input check).</summary>
    /// <summary>
    ///     Rule checked as in the front end: referenced macro, aliases and lists against those of the datacenter, read only if the rule references
    ///     any (otherwise
    ///     no extra call); unreadable: Proxmox decides.
    /// </summary>
    private async Task ValidRuleAsync(string datacenterId, FirewallRuleRequest request, CancellationToken ct)
    {
        var macros = await MacrosForAsync(datacenterId, request, ct);
        IReadOnlyList<string>? aliases = null, ipSets = null;
        var cites = FirewallValidator.UnknownAlias(request.Source, []) is not null || FirewallValidator.UnknownAlias(request.Dest, []) is not null;
        var citesSets = FirewallValidator.UnknownIpSet(request.Source, []) is not null || FirewallValidator.UnknownIpSet(request.Dest, []) is not null;
        if (cites || citesSets)
        {
            var reader = clients.CreateReader(await inventory.GetDatacenterAsync(datacenterId, ct));
            try
            {
                if (cites)
                    aliases = [.. ClusterFirewallParsers.Aliases(await reader.GetAsync<JsonElement>($"{Root}/aliases", ct: ct)).Select(a => a.Name)];
                if (citesSets)
                    ipSets = [.. ClusterFirewallParsers.Names(await reader.GetAsync<JsonElement>($"{Root}/ipset", ct: ct), "name").Select(s => s.Name)];
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Alias ou listes du pare-feu de {Datacenter} illisibles : {Message}", datacenterId, ex.Message);
                aliases = ipSets = null;
            }
        }

        Valid(FirewallValidator.Rule(request, macros, aliases, ipSets));
    }

    private async Task<IReadOnlyList<string>?> MacrosForAsync(string datacenterId, FirewallRuleRequest request, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(request.Macro)
            ? null
            : await MacrosAsync(clients.CreateReader(await inventory.GetDatacenterAsync(datacenterId, ct)), logger, ct);

    /// <summary>
    ///     Firewall macros read from Proxmox (GET cluster/firewall/macros): a macro added by a Proxmox version is allowed
    ///     without waiting for wilco; unreadable or empty, the default Proxmox VE list.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> MacrosAsync(ProxmoxClient reader, ILogger logger, CancellationToken ct)
    {
        try
        {
            var macros = ClusterFirewallParsers.Macros(await reader.GetAsync<JsonElement>($"{Root}/macros", ct: ct));
            return macros.Count > 0 ? macros : FirewallMacros.Names;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Macros du pare-feu illisibles, liste par défaut : {Message}", ex.Message);
            return FirewallMacros.Names;
        }
    }

    /// <summary>Version read, to send with the write of a rule designated by its position (Proxmox checks it); nothing if missing.</summary>
    private static List<KeyValuePair<string, string?>> Digest(FirewallRead read) =>
        read.Digest is { Length: > 0 } digest ? [new("digest", digest)] : [];

    private async Task<FirewallRead> ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var optionsTask = reader.GetAsync<JsonElement>($"{Root}/options", ct: ct);
        var rulesTask = reader.GetAsync<JsonElement>($"{Root}/rules", ct: ct);
        var setsTask = reader.GetAsync<JsonElement>($"{Root}/ipset", ct: ct);
        var aliasesTask = reader.GetAsync<JsonElement>($"{Root}/aliases", ct: ct);
        var groupsTask = reader.GetAsync<JsonElement>($"{Root}/groups", ct: ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var networkTask = NodeAddressesAsync(reader, nodes, ct);
        var cephTask = HasCephAsync(reader, nodes, ct);
        var macrosTask = MacrosAsync(reader, logger, ct);
        var flowsTask = FlowInputsAsync(reader, ct);
        var linksTask = CorosyncLinksAsync(reader, ct);
        await Task.WhenAll(optionsTask, rulesTask, setsTask, aliasesTask, groupsTask, networkTask, cephTask, macrosTask, flowsTask, linksTask);
        var cephNetworks = cephTask.Result ? await CephNetworksAsync(reader, nodes, ct) : ([], []);

        var parallel = settings.GetInteger(ReseauSettings.ParallelReads);
        var sets = await BoundedReads.WhenAllAsync([.. ClusterFirewallParsers.Names(setsTask.Result, "name")], parallel, async s => new FirewallIpSetDto
        {
            Name = s.Name, Comment = s.Comment,
            Entries = ClusterFirewallParsers.Entries(await reader.GetAsync<JsonElement>($"{Root}/ipset/{E(s.Name)}", ct: ct))
        }, ct);
        var groups = await BoundedReads.WhenAllAsync([.. ClusterFirewallParsers.Names(groupsTask.Result, "group")], parallel, async g =>
            (g.Name, g.Comment, Rules: ClusterFirewallParsers.Rules(await reader.GetAsync<JsonElement>($"{Root}/groups/{E(g.Name)}", ct: ct))), ct);
        var (enabled, policyIn, policyOut) = ClusterFirewallParsers.Options(optionsTask.Result);
        var aliases = ClusterFirewallParsers.Aliases(aliasesTask.Result);
        var (nodeAddress, cidrs, interfaces) = networkTask.Result;
        var state = new FirewallState(enabled, policyIn, ClusterFirewallParsers.Rules(rulesTask.Result), aliases, sets,
            groups.ToDictionary(g => g.Name, g => g.Rules, StringComparer.Ordinal), ClusterFirewallRules.LocalNetwork(nodeAddress, cidrs, aliases),
            cephTask.Result, policyOut, flowsTask.Result.BackupServers, flowsTask.Result.InsecureMigration,
            [.. nodes.Where(n => !string.IsNullOrWhiteSpace(n.Ip)).Select(n => n.Ip!)], interfaces, cephNetworks.Public, linksTask.Result,
            ClusterFirewallRules.LocalNetwork(nodeAddress, cidrs, []), cephNetworks.Cluster);
        return new FirewallRead(state, policyOut,
            groups.Select(g => new FirewallGroupDto { Name = g.Name, Comment = g.Comment, RuleCount = g.Rules.Count, Rules = g.Rules }).ToList(),
            ClusterFirewallParsers.Digest(rulesTask.Result, optionsTask.Result), cephTask.Result, macrosTask.Result);
    }

    /// <summary>
    ///     Address of an online node and the networks of its interfaces, hence the cluster network that Proxmox opens by default; nothing if the
    ///     network is unreadable (the access is then evaluated without it).
    /// </summary>
    private async Task<(string? Address, IReadOnlyList<string?> Cidrs, IReadOnlyList<FirewallInterface>? Interfaces)> NodeAddressesAsync(ProxmoxClient reader,
        IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var online = nodes.Where(n => n.Online && !string.IsNullOrWhiteSpace(n.Ip)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        if (online.Count == 0)
            return (null, [], null);
        var read = await BoundedReads.WhenAllAsync(online, settings.GetInteger(ReseauSettings.ParallelReads), async node =>
        {
            try
            {
                return NodeParsers.Network(await reader.GetAsync<JsonElement>($"nodes/{E(node.Name)}/network", ct: ct));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Réseau de {Node} illisible : {Message}", node.Name, ex.Message);
                return null;
            }
        }, ct);
        // Interfaces of all the nodes (an "-iface" rule is judged against them); an unreadable node: interfaces unknown (caution).
        IReadOnlyList<FirewallInterface>? interfaces = read.Any(r => r is null) ? null
            : [.. read.SelectMany(r => r!).SelectMany(i => new[] { i.Cidr, i.Cidr6 }.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => new FirewallInterface(i.Name, c!)))];
        if (read[0] is not { } first)
        {
            logger.LogInformation("Réseau de {Node} illisible, réseau du cluster inconnu", online[0].Name);
            return (null, [], interfaces);
        }

        return (online[0].Ip, [.. first.SelectMany(i => new[] { i.Cidr, i.Cidr6 })], interfaces);
    }

    /// <summary>Addresses of each corosync link (ring0_addr, ring1_addr…); unreadable: null (the node addresses are used).</summary>
    private async Task<IReadOnlyList<IReadOnlyList<string>>?> CorosyncLinksAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var nodes = await reader.GetAsync<JsonElement>("cluster/config/nodes", ct: ct);
            var links = Enumerable.Range(0, 8).Select(link => (IReadOnlyList<string>)[.. CorosyncLinkRules.Addresses(nodes, link).Values]).Where(l => l.Count > 0).ToList();
            return links.Count > 0 ? links : null;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Liens corosync illisibles pour le pare-feu : {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Ceph networks (public, replication) read from the ceph.conf of an online node; unreadable: none (the node addresses are used).</summary>
    private async Task<(IReadOnlyList<string> Public, IReadOnlyList<string> Cluster)> CephNetworksAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        foreach (var node in nodes.Where(n => n.Online).OrderBy(n => n.Name, StringComparer.Ordinal).Take(3))
        {
            try
            {
                var conf = await reader.GetAsync<string>($"nodes/{E(node.Name)}/ceph/cfg/raw", ct: ct);
                return (ClusterFirewallRules.CephPublicNetworks(conf), ClusterFirewallRules.CephClusterNetworks(conf));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("ceph.conf de {Node} illisible pour le pare-feu : {Message}", node.Name, ex.Message);
            }
        }

        return ([], []);
    }

    /// <summary>
    ///     Proxmox Backup Server servers of the active storages and unencrypted migration chosen: flows the firewall must not cut;
    ///     unreadable: nothing (the flow is then not checked).
    /// </summary>
    private async Task<(IReadOnlyList<string> BackupServers, bool InsecureMigration)> FlowInputsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        IReadOnlyList<string> servers = [];
        var insecure = false;
        try
        {
            servers = [.. (await reader.GetAsync<List<PveStorageConfig>>("storage", ct: ct))
                .Where(s => s is { Type: "pbs", Server: { Length: > 0 } } && s.Disable != 1).Select(s => s.Server!)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Stockages illisibles pour le pare-feu : {Message}", ex.Message);
        }

        try
        {
            var options = await reader.GetAsync<JsonElement>("cluster/options", ct: ct);
            insecure = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("migration", out var migration)
                && (migration.ValueKind == JsonValueKind.Object
                    ? migration.TryGetProperty("type", out var type) && type.GetString() == "insecure"
                    : migration.ValueKind == JsonValueKind.String && (migration.GetString() ?? "").Contains("type=insecure", StringComparison.Ordinal));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Options du cluster illisibles pour le pare-feu : {Message}", ex.Message);
        }

        return (servers, insecure);
    }

    /// <summary>Ceph installed on the cluster (status read from a node); false if not readable.</summary>
    private async Task<bool> HasCephAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        try
        {
            return (await CephReader.ReadAsync(reader, nodes, CephParts.Status, cephNodes, ct)).Installed;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Ceph illisible pour le pare-feu : {Message}", ex.Message);
            return false;
        }
    }

    private ClusterFirewallDto ToDto(DatacenterRecord datacenter, FirewallRead read) => new()
    {
        Datacenter = datacenter.ToRef(),
        Enabled = read.State.Enabled,
        PolicyIn = read.State.PolicyIn,
        PolicyOut = read.PolicyOut,
        Rules = read.State.Rules,
        IpSets = read.State.IpSets,
        Aliases = read.State.Aliases,
        Groups = read.Groups,
        Access = ClusterFirewallRules.Access(read.State, wilcoAddress.For(datacenter.Id)),
        Digest = read.Digest,
        LocalNetwork = read.State.LocalNetwork,
        CephRuleMissing = read.HasCeph && ClusterFirewallRules.CephRuleMissing(read.State),
        Macros = read.Macros
    };

    private static FirewallRuleDto RuleAt(FirewallRead read, int pos) =>
        pos >= 0 && pos < read.State.Rules.Count ? read.State.Rules[pos] : throw ApiException.NotFound(F(Messages.Firewall_RuleUnknown, pos));

    private static FirewallIpSetDto SetOf(FirewallRead read, string name) =>
        read.State.IpSets.FirstOrDefault(s => s.Name == name) ?? throw ApiException.NotFound(F(Messages.Firewall_IpSetUnknown, name));

    private static string Pos(int pos) => pos.ToString(CultureInfo.InvariantCulture);

    private static void Valid(string? error)
    {
        if (error is not null)
            throw ApiException.Validation(error);
    }

    /// <summary>Fields sent, plus the optional ones that are filled in.</summary>
    private static List<KeyValuePair<string, string?>> Optional(IEnumerable<KeyValuePair<string, string?>> required, params (string Key, string? Value)[] optional) =>
        [.. required, .. optional.Where(o => !string.IsNullOrWhiteSpace(o.Value)).Select(o => new KeyValuePair<string, string?>(o.Key, o.Value!.Trim()))];

    /// <summary>Firewall read: the evaluated state, the output policy, the groups (reading), the version ("digest"), Ceph and the macros.</summary>
    private sealed record FirewallRead(FirewallState State, string PolicyOut, IReadOnlyList<FirewallGroupDto> Groups, string? Digest, bool HasCeph,
        IReadOnlyList<string> Macros);
}
