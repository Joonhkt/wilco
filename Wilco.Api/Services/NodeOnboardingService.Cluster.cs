using System.Diagnostics;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Cluster step, once the node has joined (pvecm add: <see cref="INodeJoinService" />): PBS storages reserved for some nodes opened to the
///     new one, host firewall of the model copied, TOTP of root@pam (by pvesh on the new host: the secret address is neither kept nor
///     written), Linux accounts of the @pam users, Prometheus exporter and governor as on the model host, HA test. Each action returns what
///     is needed to "Cancel"; the OSDs go through "Configure Ceph" (<see cref="ICephSetupService" />).
/// </summary>
internal sealed partial class NodeOnboardingService
{
    /// <summary>Firewall options of a host copied from the model host (GET /nodes/{node}/firewall/options, without "digest").</summary>
    private static readonly HashSet<string> _FirewallOptions = new(
        ["enable", "log_level_in", "log_level_out", "log_level_forward", "nosmurfs", "smurf_log_level", "tcpflags", "tcp_flags_log_level", "ndp",
            "nf_conntrack_allow_invalid", "nf_conntrack_helpers", "nf_conntrack_max", "nf_conntrack_tcp_timeout_established",
            "nf_conntrack_tcp_timeout_syn_recv", "nftables", "protection_synflood", "protection_synflood_burst", "protection_synflood_rate", "log_nf_conntrack"],
        StringComparer.Ordinal);

    /// <summary>Fields of a copied rule (POST /nodes/{node}/firewall/rules).</summary>
    private static readonly string[] _RuleFields = ["type", "action", "enable", "source", "dest", "proto", "dport", "sport", "comment", "macro", "iface", "log", "icmp-type"];

    /// <summary>VMs offered for the HA test, at most.</summary>
    private const int HaCandidates = 5;

    public async Task<NodeClusterStateDto> ClusterStateAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var node = request.Name;
        var joined = nodes.Any(n => n.Name == node && n.Online);
        var member = nodes.Where(n => n.Online && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal).FirstOrDefault();
        var reader = clients.CreateReader(datacenter);

        var (cephOn, install, disks) = (false, false, (IReadOnlyList<CephFreeDiskDto>)[]);
        try
        {
            var plan = await ceph.PlanAsync(datacenter.Id, ct);
            cephOn = plan.Initialized;
            if (plan.Nodes.FirstOrDefault(n => n.Name == node) is { } mine)
                (install, disks) = (mine.State is CephNodeState.NotInstalled, [.. mine.FreeDisks.Where(d => d.Type is "nvme" or "ssd")]);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : Ceph illisible ({Message})", ex.Message);
        }

        var (osds, modelPlace, nodeSite) = cephOn && member is not null ? await OsdsOfAsync(reader, member, node, ct) : ([], (null, null), null);
        var (pbs, missing) = await PbsStoragesAsync(reader, node, ct);
        var rules = member is null ? 0 : await RuleCountAsync(reader, member, ct);
        var nodeRules = joined ? await RuleCountAsync(reader, node, ct) : 0;
        var guestsList = await inventory.GetGuestsAsync(datacenter, ct);
        var candidates = guestsList.Where(g => g is { Type: GuestType.Qemu, IsRunning: true, IsTemplate: false } && g.Node != node)
            .OrderBy(g => g.MemTotal).ThenBy(g => g.VmId).Take(HaCandidates).Select(g => new NodeHaCandidateDto(g.VmId, g.Name, g.Node)).ToList();
        var (exporter, governor, _) = member is null ? (false, null, null) : await MemberExtrasAsync(datacenter, member, user, ct);

        return new NodeClusterStateDto
        {
            Datacenter = datacenter.ToRef(), Node = node, Joined = joined, Member = member, Ceph = cephOn, CephInstall = install, Disks = disks, Osds = osds,
            CephSite = modelPlace.Site, CephZone = modelPlace.Zone, NodeCephSite = nodeSite,
            Pbs = pbs, PbsMissing = missing, FirewallRules = rules, NodeFirewallRules = nodeRules, RootTotp = await RootTotpAsync(reader, ct),
            HaCandidates = candidates, PamUsers = await PamUsersAsync(reader, ct), Exporter = exporter, Governor = governor, TotpAllowed = MayChangeRootTotp(user)
        };
    }

    // ------------------------------------------------------------------ PBS

    public async Task<NodePbsResultDto> AddPbsAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var (_, missing) = await PbsStoragesAsync(clients.CreateReader(datacenter), node, ct);
        // A storage refused on the way: those already opened to the host are removed from it before the error (the result, so "Cancel", is not
        // returned).
        var added = new List<string>();
        try
        {
            foreach (var storage in missing)
            {
                await SetStorageNodesAsync(datacenter, storage, node, add: true, user, ct);
                added.Add(storage);
            }
        }
        catch (ApiException)
        {
            foreach (var storage in added)
                await UndoQuietlyAsync(() => SetStorageNodesAsync(datacenter, storage, node, add: false, user, CancellationToken.None), node);
            throw;
        }

        return new NodePbsResultDto { Storages = missing };
    }

    public async Task UndoPbsAsync(string datacenterId, NodePbsUndoRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateName(request.Name);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        foreach (var storage in request.Storages)
            await SetStorageNodesAsync(datacenter, storage, request.Name, add: false, user, ct);
    }

    /// <summary>Nodes of a PBS storage read again, the new host added or removed, rewritten (PUT /storage/{id} nodes=…); audited.</summary>
    private async Task SetStorageNodesAsync(DatacenterRecord datacenter, string storage, string node, bool add, AppUser user, CancellationToken ct)
    {
        var path = $"storage/{Uri.EscapeDataString(storage)}";
        var config = await clients.CreateReader(datacenter).GetAsync<PveStorageConfig>(path, ct: ct);
        if (config.Type != "pbs" || config.Nodes is not { Length: > 0 } current)
            throw ApiException.InvalidState(F(Messages.Onboard_PbsNotRestricted, storage));
        var list = current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(n => n != node).ToList();
        if (add)
            list.Add(node);
        if (list.Count == 0)
            throw ApiException.InvalidState(F(Messages.Onboard_PbsLastNode, storage, node));
        var details = F(add ? Messages.Onboard_Audit_PbsAdd : Messages.Onboard_Audit_PbsRemove, storage, node);
        await WriteAsync(datacenter, user, AuditActions.StorageAdd, node, details,
            w => w.PutAsync(path, new Dictionary<string, string?> { ["nodes"] = string.Join(',', list) }, ct));
    }

    /// <summary>Active PBS storages of the cluster; those reserved for some nodes without the new one.</summary>
    private async Task<(IReadOnlyList<string> All, IReadOnlyList<string> Missing)> PbsStoragesAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            var configs = (await reader.GetAsync<List<PveStorageConfig>>("storage", new Dictionary<string, string?> { ["type"] = "pbs" }, ct))
                .Where(c => c.Disable is not 1).OrderBy(c => c.Storage, StringComparer.Ordinal).ToList();
            var missing = configs.Where(c => c.Nodes is { Length: > 0 } nodes
                                             && !nodes.Split(',', StringSplitOptions.TrimEntries).Contains(node, StringComparer.Ordinal))
                .Select(c => c.Storage).ToList();
            return ([.. configs.Select(c => c.Storage)], missing);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : stockages PBS illisibles ({Message})", ex.Message);
            return ([], []);
        }
    }

    // ------------------------------------------------------------------ pare-feu

    public async Task<NodeFirewallResultDto> CopyFirewallAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var reader = clients.CreateReader(datacenter);
        var member = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal)
            .FirstOrDefault() ?? throw ApiException.InvalidState(Messages.Onboard_NoMember);
        var options = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(member)}/firewall/options", ct: ct);
        var rules = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(member)}/firewall/rules", ct: ct);
        var mine = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/firewall/options", ct: ct);
        var wasEnabled = NodeParsers.Number(mine, "enable") is not 0;
        var current = mine.ValueKind == JsonValueKind.Object
            ? mine.EnumerateObject().Where(p => PveJson.Text(p.Value) is not null).ToDictionary(p => p.Name, p => PveJson.Text(p.Value)!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        var form = options.ValueKind == JsonValueKind.Object
            ? options.EnumerateObject().Where(p => _FirewallOptions.Contains(p.Name) && PveJson.Text(p.Value) is not null)
                .Select(p => new KeyValuePair<string, string?>(p.Name, PveJson.Text(p.Value))).ToList()
            : [];
        var copied = rules.ValueKind == JsonValueKind.Array ? rules.EnumerateArray().OrderBy(r => NodeParsers.Number(r, "pos") ?? 0).ToList() : [];
        var path = $"nodes/{Uri.EscapeDataString(node)}/firewall";
        var details = F(Messages.Onboard_Audit_Firewall, member, node, copied.Count);
        await WriteAsync(datacenter, user, AuditActions.Firewall, node, details, async w =>
        {
            // The rules first, the options (including "enable") after: a firewall enabled without its rules would cut access to the host. A
            // rule or the options refused on the way: the rules already set (at the top) are removed, the host stays as before.
            var posted = 0;
            try
            {
                for (; posted < copied.Count; posted++)
                {
                    // Proxmox inserts each rule at the top ("pos" ignored): from the last to the first, the copied order is kept.
                    var rule = copied[copied.Count - 1 - posted];
                    var fields = _RuleFields.Select(f => new KeyValuePair<string, string?>(f, NodeParsers.Text(rule, f))).Where(f => f.Value is not null).ToList();
                    await w.PostAsync($"{path}/rules", fields, ct);
                }

                if (form.Count > 0)
                    await w.PutAsync($"{path}/options", form, ct);
            }
            catch (ApiException)
            {
                await RemoveCopiedRulesAsync(w, path, node, posted, ct);
                throw;
            }

            return null;
        });
        // Read back as the host keeps them: "Undo" will compare these very rules with those then at the top.
        var kept = await TopRulesAsync(clients.CreateReader(datacenter), node, copied.Count, ct) ?? [.. copied.Select(RuleText)];
        return new NodeFirewallResultDto
        {
            Rules = copied.Count, Copied = kept, WasEnabled = wasEnabled, Previous = NodeFirewallUndoRules.Previous(form.Select(f => f.Key), current)
        };
    }

    /// <summary>A rule on one line (the fields that the copy sets, in a fixed order), to recognize it.</summary>
    private static string RuleText(JsonElement rule) =>
        string.Join(' ', _RuleFields.Select(f => (Field: f, Value: NodeParsers.Text(rule, f))).Where(f => f.Value is not null).Select(f => $"{f.Field}={f.Value}"));

    /// <summary>The first rules of the host, from the top; null: unreadable.</summary>
    private async Task<IReadOnlyList<string>?> TopRulesAsync(ProxmoxClient reader, string node, int count, CancellationToken ct)
    {
        try
        {
            var rules = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/firewall/rules", ct: ct);
            return rules.ValueKind == JsonValueKind.Array
                ? [.. rules.EnumerateArray().OrderBy(r => NodeParsers.Number(r, "pos") ?? 0).Take(count).Select(RuleText)]
                : [];
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : règles du pare-feu de {Node} illisibles ({Message})", node, ex.Message);
            return null;
        }
    }

    public async Task UndoFirewallAsync(string datacenterId, NodeFirewallUndoRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var path = $"nodes/{Uri.EscapeDataString(node)}/firewall";
        // The rules at the top must still be the copied ones: another one added or changed since would be removed in their place.
        if (!NodeFirewallUndoRules.Untouched(request.Rules, request.Copied, await TopRulesAsync(clients.CreateReader(datacenter), node, request.Rules, ct)))
            throw ApiException.InvalidState(F(Messages.Onboard_FirewallChanged, node));
        await WriteAsync(datacenter, user, AuditActions.Firewall, node, F(Messages.Onboard_Audit_FirewallUndo, node, request.Rules), async w =>
        {
            // Rules added at the top: removed from the top, as many as were set.
            for (var i = 0; i < request.Rules; i++)
                await w.DeleteAsync($"{path}/rules/0", ct: ct);
            // Copied options put back as before (previous value, or removed), not only "enable".
            await w.PutAsync($"{path}/options", NodeFirewallUndoRules.Restore(request.Previous, request.WasEnabled, _FirewallOptions), ct);
            return null;
        });
    }

    /// <summary>Removes the <paramref name="count" /> rules set at the top by an interrupted copy; a refused removal is logged.</summary>
    private async Task RemoveCopiedRulesAsync(ProxmoxClient writer, string path, string node, int count, CancellationToken ct)
    {
        try
        {
            for (var i = 0; i < count; i++)
                await writer.DeleteAsync($"{path}/rules/0", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Nouvel hôte {Node} : règles du pare-feu copiées en partie, retrait refusé ({Message})", node, ex.Message);
        }
    }

    private async Task<int> RuleCountAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            var rules = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/firewall/rules", ct: ct);
            return rules.ValueKind == JsonValueKind.Array ? rules.GetArrayLength() : 0;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : règles du pare-feu de {Node} illisibles ({Message})", node, ex.Message);
            return 0;
        }
    }

    // ------------------------------------------------------------------ TOTP de root@pam

    /// <summary>The second factor of root opens or closes the whole cluster: infra administrator only, as in Health.</summary>
    private static bool MayChangeRootTotp(AppUser user) => user.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal);

    private static void EnsureRootTotp(AppUser user)
    {
        if (!MayChangeRootTotp(user))
            throw ApiException.Forbidden(Messages.Sante_Fix_Accounts_AdminOnly);
    }

    public async Task<NodeTotpResultDto> AddTotpAsync(string datacenterId, NodeTotpRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureRootTotp(user);
        Validate(request.Name, request.Address);
        if (!NodeSshRules.IsTotpUri(request.Uri) || NodeSshRules.TotpCodeArgument(request.Code?.Trim()) is not { } code)
            throw ApiException.Validation(Messages.Onboard_TotpInvalid);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        // The address (the secret) on standard input only: neither as an argument, nor in the audit, nor in a log.
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.TfaRoot, user, _ => Task.CompletedTask, ct, code, null, request.Uri + "\n",
            F(Messages.Onboard_Audit_Totp, node));
        if (!run.Success || NodeSshRules.AnswerValues(run.Output, "tfa") is not [var id, ..])
            throw ApiException.InvalidState(run.Tail is { Length: > 0 } tail && run.CommandFailed ? $"{run.Error} {tail}" : run.Error ?? Messages.Onboard_TotpInvalid);
        return new NodeTotpResultDto { Id = id };
    }

    public async Task UndoTotpAsync(string datacenterId, NodeTotpUndoRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureRootTotp(user);
        Validate(request.Name, request.Address);
        if (NodeSshRules.TfaIdArgument(request.Id) is not { } id)
            throw ApiException.Validation(Messages.Onboard_TotpInvalid);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.TfaRootRemove, user, _ => Task.CompletedTask, ct, id, null,
            auditDetails: F(Messages.Onboard_Audit_TotpUndo, node));
        if (!run.Success)
            throw ApiException.InvalidState(run.Error ?? "");
    }

    // ------------------------------------------------------------------ accounts, exporter, governor (SSH key)

    public async Task<NodeHostExtrasDto> HostExtrasAsync(string datacenterId, NodeStepRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var reader = clients.CreateReader(datacenter);
        var member = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online && n.Name != node).Select(n => n.Name).Order(StringComparer.Ordinal)
            .FirstOrDefault() ?? throw ApiException.InvalidState(Messages.Onboard_NoMember);
        var (exporter, governor, model) = await MemberExtrasAsync(datacenter, member, user, ct);

        // NTP: set at the Checks; still missing (step skipped), set here as on the model host (a fix: "Cancel" does not undo it).
        var (mine, _, _) = await HostFactsAsync(datacenter, node, null, [], [], user, ct);
        var ntp = mine?.Ntp == true;
        if (mine is { Ntp: false })
        {
            var zone = model?.Time is { } t ? NodeParsers.Text(t, "timezone") : null;
            var here = mine.Time is { } h ? NodeParsers.Text(h, "timezone") : null;
            var servers = model?.NtpServers is { Count: > 0 } list ? list : DefaultNtpServers();
            if (NodeSshRules.NtpArgument(zone is not null && zone != here ? zone : null, servers) is { } argument)
            {
                await RunOrThrowAsync(datacenter, node, NodeSshCommand.Ntp, argument, user,
                    F(Messages.Onboard_Audit_Fix, node, Messages.Onboard_Check_Clock, F(Messages.Onboard_ClockChange, string.Join(", ", servers))), ct);
                ntp = true;
            }
        }

        IReadOnlyList<string> created = [];
        var installed = false;
        string? before = null;
        try
        {
            // A @pam account with a name that the script refuses ("Jean.Dupont") is left aside, without cancelling the creation of all the others.
            if (NodeSshRules.AccountsArgument(NodeSshRules.AcceptedAccounts(await PamUsersAsync(reader, ct))) is { } names)
                created = NodeSshRules.AnswerValues(await RunOrThrowAsync(datacenter, node, NodeSshCommand.Accounts, names, user,
                    F(Messages.Onboard_Audit_Accounts, node, names), ct), "created");
            installed = exporter && NodeSshRules.AnswerValues(await RunOrThrowAsync(datacenter, node, NodeSshCommand.Exporter, null, user,
                F(Messages.Onboard_Audit_Exporter, node), ct), "exporter") is ["installed", ..];
            if (governor is not null)
            {
                var facts = await ssh.RunAsync(datacenter, node, NodeSshCommand.Facts, user, _ => Task.CompletedTask, ct);
                before = facts.Success ? NodeTuningRules.ParseFacts(facts.Output)?.Governor : null;
                if (before == governor)
                    (before, governor) = (null, null);
                else
                    await RunOrThrowAsync(datacenter, node, NodeSshCommand.Governor, governor, user, null, ct);
            }
        }
        catch (ApiException)
        {
            // Refused on the way (governor, exporter): accounts created and exporter installed by this call are removed before the error, the host
            // stays as before (the result, so "Cancel", is not returned). NTP, a fix, stays.
            if (installed)
                await UndoQuietlyAsync(() => RunOrThrowAsync(datacenter, node, NodeSshCommand.ExporterRemove, null, user, F(Messages.Onboard_Audit_ExporterUndo, node),
                    CancellationToken.None), node);
            if (created.Count > 0 && NodeSshRules.AccountsArgument(created) is { } made)
                await UndoQuietlyAsync(() => RunOrThrowAsync(datacenter, node, NodeSshCommand.AccountsRemove, made, user, F(Messages.Onboard_Audit_AccountsUndo, node, made),
                    CancellationToken.None), node);
            throw;
        }

        return new NodeHostExtrasDto { Ntp = ntp, Accounts = created, Exporter = installed, Governor = governor, GovernorBefore = before };
    }

    public async Task UndoHostExtrasAsync(string datacenterId, NodeHostExtrasUndoRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        if (request.Accounts.Count > 0)
        {
            var names = NodeSshRules.AccountsArgument(request.Accounts) ?? throw ApiException.Validation(F(Messages.Onboard_AccountsInvalid, ObjectList.Block(request.Accounts)));
            await RunOrThrowAsync(datacenter, node, NodeSshCommand.AccountsRemove, names, user, F(Messages.Onboard_Audit_AccountsUndo, node, names), ct);
        }

        if (request.Exporter)
            await RunOrThrowAsync(datacenter, node, NodeSshCommand.ExporterRemove, null, user, F(Messages.Onboard_Audit_ExporterUndo, node), ct);
        if (request.GovernorBefore is { Length: > 0 } governor && NodeTuningRules.KnownGovernors.Contains(governor))
            await RunOrThrowAsync(datacenter, node, NodeSshCommand.Governor, governor, user, null, ct);
    }

    /// <summary>
    ///     Removal of what an action refused on the way had set: best effort, a removal that fails in turn is logged (the original error is
    ///     returned).
    /// </summary>
    private async Task UndoQuietlyAsync(Func<Task> undo, string node)
    {
        try
        {
            await undo();
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Nouvel hôte {Node} : retrait après un refus en échec ({Message})", node, ex.Message);
        }
    }

    /// <summary>
    ///     Key command on a host of the cluster, at its address known from the cluster (never that of the request); failure: refused.
    /// </summary>
    private async Task<string> RunOrThrowAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, string? argument, AppUser user, string? details,
        CancellationToken ct)
    {
        var run = await ssh.RunAsync(datacenter, node, command, user, _ => Task.CompletedTask, ct, argument, auditDetails: details);
        if (!run.Success)
            throw ApiException.InvalidState(run.Tail is { Length: > 0 } tail && run.CommandFailed ? $"{run.Error} {tail}" : run.Error ?? "");
        return run.Output;
    }

    /// <summary>
    ///     Prometheus exporter, governor and what the model host says about itself (SSH key, readings); what cannot be read is left aside.
    /// </summary>
    private async Task<(bool Exporter, string? Governor, HostFactsAnswer? Facts)> MemberExtrasAsync(DatacenterRecord datacenter, string member, AppUser user,
        CancellationToken ct)
    {
        var (facts, _, _) = await HostFactsAsync(datacenter, member, null, [], [], user, ct);
        var tuning = await ssh.RunAsync(datacenter, member, NodeSshCommand.Facts, user, _ => Task.CompletedTask, ct);
        var governor = tuning.Success ? NodeTuningRules.ParseFacts(tuning.Output)?.Governor : null;
        return (facts?.Exporter == true, governor is not null && NodeTuningRules.KnownGovernors.Contains(governor) ? governor : null, facts);
    }

    /// <summary>Active @pam accounts of the cluster, except root (a Linux account with the same name on each host).</summary>
    private async Task<IReadOnlyList<string>> PamUsersAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var users = await reader.GetAsync<JsonElement>("access/users", ct: ct);
            return users.ValueKind != JsonValueKind.Array
                ? []
                : users.EnumerateArray().Where(u => NodeParsers.Number(u, "enable") is null or not 0)
                    .Select(u => NodeParsers.Text(u, "userid")).OfType<string>()
                    .Where(id => HostRules.Realm(id) == "pam").Select(id => id[..id.LastIndexOf('@')]).Where(n => n != "root")
                    .Order(StringComparer.Ordinal).ToList();
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : comptes illisibles ({Message})", ex.Message);
            return [];
        }
    }

    /// <summary>OSDs of the new host in the CRUSH tree (read by a member), site and zone of the model host, site of the new host.</summary>
    private async Task<(IReadOnlyList<int> Osds, (string? Site, string? Zone) Model, string? NodeSite)> OsdsOfAsync(ProxmoxClient reader, string member,
        string node, CancellationToken ct)
    {
        try
        {
            var tree = CephOsdTreeParser.Parse(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(member)}/ceph/osd", ct: ct), "");
            var mine = tree.Hosts.FirstOrDefault(h => h.Name == node);
            var model = tree.Hosts.FirstOrDefault(h => h.Name == member);
            return (mine?.Osds.Select(o => o.Id).ToList() ?? [], (model?.Site, model?.Zone), mine?.Site);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nouvel hôte : OSD illisibles ({Message})", ex.Message);
            return ([], (null, null), null);
        }
    }

    // ------------------------------------------------------------------ test HA

    public async Task<JobDto> HaTestAsync(string datacenterId, NodeHaTestRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, node) = await JoinedAsync(datacenterId, request.Name, ct);
        var guest = (await inventory.FindGuestAsync(datacenter.Id, request.VmId, ct)).Guest;
        if (!guest.IsRunning || guest.Node == node)
            throw ApiException.InvalidState(F(Messages.Onboard_HaNotRunning, request.VmId, node));
        await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.NodeHaTest), ct);
        var home = guest.Node;
        var vmId = guest.VmId;
        JobStep Move(string label, string target) => new(label, async (_, token) =>
            (await guests.MigrateAsync(datacenter.Id, vmId, new MigrateRequest { TargetNode = target, Online = true }, user, token)).Upid);
        var title = F(Messages.Onboard_HaTitle, node, guest.Name);
        return await jobs.StartAsync(ToolIds.NodeHaTest, title, datacenter, user,
            [Move(F(Messages.Onboard_HaThere, guest.Name, node), node), Move(F(Messages.Onboard_HaBack, guest.Name, home), home)], 1, AppLinks.Datacenter(datacenter.Id));
    }

    // ------------------------------------------------------------------ commun

    /// <summary>Datacenter and new host, joined to the cluster and online (otherwise refused: these actions go through the cluster API).</summary>
    private async Task<(DatacenterRecord Datacenter, string Node)> JoinedAsync(string datacenterId, string node, CancellationToken ct)
    {
        ValidateName(node);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        inventory.Invalidate(datacenter.Id);
        if (!(await inventory.GetNodesAsync(datacenter, ct)).Any(n => n.Name == node && n.Online))
            throw ApiException.InvalidState(F(Messages.Onboard_NotJoined, node));
        return (datacenter, node);
    }

    /// <summary>Writes through the datacenter write client (arming veto), audited on success as on failure.</summary>
    private async Task WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string node, string details, Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
