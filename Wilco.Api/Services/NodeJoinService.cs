using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface INodeJoinService
{
    /// <summary>Checks of the addition (cluster, then new node through the SSH key, read-only); nothing is modified.</summary>
    Task<NodeJoinPreviewDto> PreviewAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>Checks redone, then a job: pvecm add on the new node, wait for its arrival in the cluster; armed, audited.</summary>
    Task<JobDto> JoinAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Resumes an addition stopped after joining the cluster: same job, same number, the subtasks that follow pvecm add (wait for the
    ///     arrival, rest), never the join redone. A join that did not succeed cannot be resumed (the password is not kept).
    /// </summary>
    Task<JobDto> ResumeAsync(string datacenterId, string jobId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     New host that the "Add a node" wizard may read or prepare through the SSH key before the addition: neither a member of this cluster
    ///     (name or address), nor a known address outside it (node of another datacenter, PBS); null if it may, otherwise the reason.
    /// </summary>
    Task<string?> NewHostRefusalAsync(string datacenterId, string name, string address, string? link1, CancellationToken ct);
}

/// <summary>
///     Add a node to the cluster: Proxmox has no API endpoint to do it from the cluster, "pvecm add" is run on the new node.
///     The application SSH key (installed on the new node by its installation command, fingerprint kept at the first connection)
///     first reads the node ("join-facts": version, VMs, cluster, network), then runs "join": pvecm add to a cluster member, its
///     certificate fingerprint given (read by GET /cluster/config/join), the root password on standard input, never kept. Arming
///     veto and audit (success and failure) by <see cref="NodeSshService" />; the job is audited by the <see cref="IJobRunner" />.
/// </summary>
internal sealed class NodeJoinService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IAccessContext access,
    IJobRunner jobs,
    MaintenanceRegistry maintenances,
    IAuditService audit,
    ISettingsService settings,
    JobWaiter waiter,
    ILogger<NodeJoinService> logger) : INodeJoinService
{
    /// <summary>One launch at a time: two clicks never launch two additions.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    /// <summary>Addresses of a member in the node list of /cluster/config/join: API, Corosync links.</summary>
    private static readonly string[] _AddressFields = ["pve_addr", "ring0_addr", "ring1_addr"];

    public async Task<NodeJoinPreviewDto> PreviewAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name) && string.IsNullOrWhiteSpace(request.Address))
        {
            // Opening the window: the cluster alone (Corosync links, entry member), to show the address of the second link by default.
            var target = await inventory.GetDatacenterAsync(datacenterId, ct);
            var (entry, count, cluster, _) = await JoinInfoAsync(clients.CreateReader(target), ct);
            return new NodeJoinPreviewDto
            {
                Datacenter = target.ToRef(), ClusterName = cluster, Links = count, Member = entry?.Name, Blocked = Messages.NodeJoin_FillIn
            };
        }

        if (NodeJoinRules.Validate(request) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (preview, _) = await SurveyAsync(datacenter, request, user, ct);
        return preview;
    }

    public async Task<JobDto> JoinAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (NodeJoinRules.Validate(request) is { } invalid)
            throw ApiException.Validation(invalid);
        if (string.IsNullOrEmpty(request.Password))
            throw ApiException.Validation(Messages.NodeJoin_PasswordMissing);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var title = F(Messages.NodeJoin_Title, request.Name);
        await _Launch.WaitAsync(ct);
        try
        {
            using var reserved = maintenances.Reserve(datacenter);
            if (Running(datacenter.Id) is { } running)
                throw ApiException.Conflict(F(Messages.ClusterPower_Busy, running.Title), JobRules.PagePath(running.Id));
            var (preview, join) = await SurveyAsync(datacenter, request, user, ct);
            if (preview.Blocked is { } blocked)
                throw ApiException.InvalidState(blocked);
            await EnsureAcceptedAsync(datacenter, request, ct);
            // Second link only if the cluster has two: pvecm add refuses a link that the cluster does not have.
            var argument = join is null ? null : NodeJoinRules.JoinArgument(join.Address, join.Fingerprint, request.Address, preview.Links > 1 ? request.Link1 : null);
            if (argument is null)
                throw ApiException.InvalidState(Messages.NodeJoin_JoinInfoUnreadable);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(ToolIds.NodeAdd), ct);
            // Compared by the person for this addition: what is written on the new node from now on may go.
            await ssh.ConfirmHostAsync(datacenter.Id, request.Name, request.HostKey!, user, ct);

            var name = request.Name;
            var (address, password) = (request.Address, request.Password);
            var phases = Phases(datacenter, name, async (context, token) =>
            {
                // Forgotten then tried again since the launch, the node may show another key.
                await EnsureAcceptedAsync(datacenter, request, token);
                // Password on standard input only: neither in the command, nor in the audit, nor in the output.
                var run = await ssh.RunAsync(datacenter, name, NodeSshCommand.Join, user, lines => context.AppendOutputAsync(lines), token, argument, address,
                    password + "\n");
                if (!run.Success)
                    throw ApiException.InvalidState(F(Messages.NodeJoin_Failed, name, run.Error));
                await context.ReportAsync(F(Messages.NodeJoin_Joined, name, join!.Name));
                return null;
            });

            // Resume data: the node alone (never the password); the resume never redoes the join.
            var resume = JsonSerializer.Serialize(new NodeJoinResumeData(name, address));
            var job = await jobs.StartPhasesAsync(ToolIds.NodeAdd, title, datacenter, user, phases, AppLinks.Datacenter(datacenter.Id), resume);
            logger.LogInformation("Ajout de {Node} ({Address}) au cluster {Datacenter} lancé par {User}", name, address, datacenter.Name, user.Email);
            return job;
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict or StatusCodes.Status403Forbidden)
        {
            await audit.LogAsync(user, AuditActions.NodeAdd, AuditEntityTypes.Node, request.Name, new AuditContext
            {
                EntityName = request.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeJoin_Refused), title, request.Address, ex.Message)
            });
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>The root password only leaves for the host key that the person compared; the connector refuses any other than the one kept.</summary>
    private async Task EnsureAcceptedAsync(DatacenterRecord datacenter, NodeJoinRequest request, CancellationToken ct)
    {
        if (NodeJoinRules.HostKeyRefusal(request.Name, await ssh.HostKeyAsync(datacenter.Id, request.Name, ct), request.HostKey) is { } refusal)
            throw ApiException.InvalidState(refusal);
    }

    public async Task<JobDto> ResumeAsync(string datacenterId, string jobId, AppUser user, CancellationToken ct)
    {
        var stored = await jobs.GetAsync(jobId, ct);
        if (stored is null || stored.DatacenterId != datacenterId)
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var data = stored.Tool == ToolIds.NodeAdd && JobResume.CanResume(stored) ? ReadResume(stored.ResumeData) : null;
        if (data is null)
            throw ApiException.InvalidState(JobResume.RanToEnd(stored) ? Messages.Jobs_Resume_RanToEnd : Messages.Maintenance_Resume_NotResumable);
        // Cluster join (1st subtask) not successful: the password is not kept, "Add a node" runs it again.
        if (JobResume.FirstToRedo(stored) is not > 0)
            throw ApiException.InvalidState(F(Messages.NodeJoin_Resume_JoinNotDone, data.Name));
        await _Launch.WaitAsync(ct);
        try
        {
            using var reserved = maintenances.Reserve(datacenter);
            if (Running(datacenter.Id) is { } running)
                throw ApiException.Conflict(F(Messages.ClusterPower_Busy, running.Title), JobRules.PagePath(running.Id));
            var job = await jobs.ResumePhasesAsync(stored, datacenter, user,
                Phases(datacenter, data.Name, (_, _) => throw ApiException.InvalidState(F(Messages.NodeJoin_Resume_JoinNotDone, data.Name))),
                rebuild: () => Phases(datacenter, data.Name, (_, _) => throw ApiException.InvalidState(F(Messages.NodeJoin_Resume_JoinNotDone, data.Name))));
            logger.LogInformation("Ajout de {Node} au cluster {Datacenter} repris par {User} après l'entrée", data.Name, datacenter.Name, user.Email);
            return job;
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status409Conflict)
        {
            await audit.LogAsync(user, AuditActions.MaintenanceResume, AuditEntityTypes.Job, stored.Id, new AuditContext
            {
                EntityName = stored.Title, Datacenter = datacenter, OperationNumber = stored.OperationNumber, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_ResumeRefused), ToolIds.NodeAdd, stored.Title, ex.Message)
            });
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>
    ///     Subtasks of the addition, the same at launch and at resume (the resume compares their names): cluster join (pvecm add), wait
    ///     for the node to arrive online, rest of the wizard.
    /// </summary>
    private List<JobPhase> Phases(DatacenterRecord datacenter, string name, Func<JobStepContext, CancellationToken, Task<string?>> join)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.NodeReturnMinutes));
        return
        [
            JobPhase.Of(F(Messages.NodeJoin_Step_Join, name), [new JobStep(F(Messages.NodeJoin_Step_Join, name), join)], description: Messages.NodeJoin_Plan_Join),
            JobPhase.Of(F(Messages.NodeJoin_Step_Wait, name), [new JobStep(F(Messages.NodeJoin_Step_Wait, name), async (context, token) =>
            {
                await waiter.WaitAsync(context, limit, F(Messages.NodeJoin_WaitTimeout, name, (int)limit.TotalMinutes), async t =>
                {
                    inventory.Invalidate(datacenter.Id);
                    var nodes = await inventory.GetNodesAsync(datacenter, t);
                    var arrived = nodes.Any(n => n.Name == name && n.Online);
                    return (arrived, arrived ? F(Messages.NodeJoin_Arrived, name, nodes.Count) : F(Messages.NodeJoin_Waiting, name));
                }, token);
                return null;
            }) { MaxDuration = limit * 2 }], description: Messages.NodeJoin_Plan_Wait),
            JobPhase.Of(Messages.NodeJoin_Step_Next, [new JobStep(Messages.NodeJoin_Step_Next, async (context, _) =>
            {
                await context.ReportAsync(F(Messages.NodeJoin_Next, name));
                return null;
            })])
        ];
    }

    /// <summary>Resume data of an addition; null if absent or unreadable.</summary>
    private static NodeJoinResumeData? ReadResume(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<NodeJoinResumeData>(json) is { Name.Length: > 0 } data ? data : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What is needed to resume an addition after the join: the node (name, address), never the password.</summary>
    private sealed record NodeJoinResumeData(string Name, string Address);

    public async Task<string?> NewHostRefusalAsync(string datacenterId, string name, string address, string? link1, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        if (nodes.Any(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
            return F(Messages.NodeJoin_NameTaken, name);
        var (_, _, _, addresses) = await JoinInfoAsync(clients.CreateReader(datacenter), ct);
        IReadOnlyList<(string Name, string Address)> members = [.. addresses, .. nodes.Where(n => n.Ip is not null).Select(n => (n.Name, n.Ip!))];
        if (members.FirstOrDefault(m => m.Address == address || m.Address == link1) is { Name: not null } member)
            return F(Messages.NodeJoin_AddressTaken, member.Address, member.Name);
        var survey = new NodeJoinSurvey { Name = name, Address = address, Link1 = link1, Elsewhere = await ElsewhereAsync(datacenter, ct) };
        return NodeJoinRules.Elsewhere(survey) is { } other ? F(Messages.NodeJoin_AddressElsewhere, other.Address) : null;
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>
    ///     Cluster read again (nodes, quorum, version, join information), then the new node through the SSH key if the request allows it.
    /// </summary>
    private async Task<(NodeJoinPreviewDto Preview, JoinMember? Member)> SurveyAsync(DatacenterRecord datacenter, NodeJoinRequest request, AppUser user,
        CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var quorate = await QuorateAsync(reader, ct);
        var (member, links, clusterName, addresses) = await JoinInfoAsync(reader, ct);
        var version = await VersionAsync(reader, ct);
        var hasKey = await ssh.IsReadyAsync(ct);
        // Member addresses (API, Corosync links): a node already a member is refused without reading the SSH key.
        IReadOnlyList<(string Name, string Address)> members =
            [.. addresses, .. nodes.Where(n => n.Ip is not null).Select(n => (n.Name, n.Ip!))];
        var elsewhere = await ElsewhereAsync(datacenter, ct);
        var taken = nodes.Any(n => string.Equals(n.Name, request.Name, StringComparison.OrdinalIgnoreCase))
                    || members.Any(m => m.Address == request.Address || m.Address == request.Link1)
                    || NodeJoinRules.Elsewhere(new NodeJoinSurvey { Name = request.Name, Address = request.Address, Link1 = request.Link1, Elsewhere = elsewhere }) is not null;

        string? sshError = null;
        NodeJoinFacts? facts = null;
        if (hasKey && !taken && member is not null)
        {
            var run = await ssh.RunAsync(datacenter, request.Name, NodeSshCommand.JoinFacts, user, _ => Task.CompletedTask, ct, member.Ring0, request.Address);
            if (!run.Success)
                sshError = run.Error;
            else if ((facts = NodeJoinRules.ParseFacts(run.Output)) is null)
                sshError = Messages.NodeJoin_FactsUnreadable;
        }

        var checks = NodeJoinRules.Checks(new NodeJoinSurvey
        {
            Name = request.Name, Address = request.Address, Link1 = request.Link1, Nodes = [.. nodes.Select(n => (n.Name, n.Online))], Addresses = members,
            Quorate = quorate,
            Links = links, ClusterVersion = version, HasKey = hasKey, SshError = sshError, Facts = facts, Member = member?.Name, Elsewhere = elsewhere
        });
        var install = checks.Any(c => c is { Code: "ssh", Status: MaintenanceCheckStatus.Blocking }) && hasKey
            ? (await ssh.GetStatusAsync(ct)).InstallCommand
            : null;
        var running = Running(datacenter.Id);
        return (new NodeJoinPreviewDto
        {
            Datacenter = datacenter.ToRef(), ClusterName = clusterName, Links = links, Member = member?.Name, Checks = checks,
            Blocked = running is not null ? F(Messages.ClusterPower_Busy, running.Title) : NodeJoinRules.Blocked(checks),
            InstallCommand = install, ActiveJobId = running is { Tool: ToolIds.NodeAdd } ? running.Id : null, Version = facts?.PveVersion,
            // Kept by the reading above, or before it.
            HostKey = facts is null ? null : await ssh.HostKeyAsync(datacenter.Id, request.Name, ct)
        }, member);
    }

    /// <summary>
    ///     Known addresses outside this cluster: API and backup addresses of the other datacenters and the PBS, nodes kept by the SSH key
    ///     elsewhere, nodes of the other datacenters (inventory, without rights filter: a maintainer of a single datacenter must not be able to
    ///     target a node they do not see). An unreadable datacenter is skipped.
    /// </summary>
    private async Task<IReadOnlyList<(string Owner, string Address)>> ElsewhereAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var known = new List<(string Owner, string Address)>();
        var others = (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id).ToList();
        var pbs = await pbsServers.GetAllAsync(ct);
        foreach (var endpoint in others.Concat(pbs))
        {
            var owner = endpoint.Kind == EndpointKind.Pbs ? F(Messages.NodeJoin_OwnerPbs, endpoint.Name) : F(Messages.NodeJoin_OwnerEndpoint, endpoint.Name);
            known.AddRange(endpoint.FallbackUrls.Prepend(endpoint.ApiUrl).Select(NodeJoinRules.HostOf).OfType<string>().Select(h => (owner, h)));
        }

        foreach (var host in (await ssh.GetStatusAsync(ct)).Hosts.Where(h => h.DatacenterId != datacenter.Id))
            known.Add((host.Kind == EndpointKind.Pbs ? F(Messages.NodeJoin_OwnerPbs, host.DatacenterName) : F(Messages.NodeJoin_OwnerNode, host.Node, host.DatacenterName),
                host.Address));

        using (access.Unrestricted())
        {
            foreach (var other in others)
            {
                try
                {
                    known.AddRange((await inventory.GetNodesAsync(other, ct)).Where(n => n.Ip is not null).Select(n => (F(Messages.NodeJoin_OwnerNode, n.Name, other.Name), n.Ip!)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogInformation("Ajout d'un nœud : nœuds de {Datacenter} illisibles ({Error}), seules ses adresses connues sont comparées", other.Name, ex.Message);
                }
            }
        }

        return known;
    }

    private JobDto? Running(string datacenterId) =>
        maintenances.ActiveCluster(datacenterId)
        ?? maintenances.ActiveIn(datacenterId).Values.FirstOrDefault()
        ?? jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenterId && !j.IsFinished
                                                && ClusterNodeOpsRules.Conflicts(j.Tool))
        // Ceph operation in progress (Restart Ceph, OSD, pool…): the addition changes the CRUSH map, launch and resume wait for its end.
        ?? CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenterId);

    private async Task<bool?> QuorateAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var status = await reader.GetAsync<JsonElement>("cluster/status", ct: ct);
            if (status.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var entry in status.EnumerateArray())
            {
                if (entry.TryGetProperty("type", out var type) && PveJson.Text(type) == "cluster")
                    return entry.TryGetProperty("quorate", out var q) && PveJson.Text(q) == "1";
            }

            return null;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Ajout d'un nœud : quorum illisible ({Message})", ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     GET /cluster/config/join: member suggested by Proxmox ("preferred_node": address of its API, fingerprint of its certificate, address
    ///     of its first link), number of links, cluster name; null if unreadable (rights, single node).
    /// </summary>
    private async Task<(JoinMember? Member, int Links, string? ClusterName, IReadOnlyList<(string Name, string Address)> Addresses)> JoinInfoAsync(
        ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var info = await reader.GetAsync<JsonElement>("cluster/config/join", ct: ct);
            var preferred = info.TryGetProperty("preferred_node", out var p) ? PveJson.Text(p) : null;
            var list = info.TryGetProperty("nodelist", out var nodelist) ? nodelist : default;
            var links = Math.Max(1, CorosyncRules.LinkCount(list));
            var name = info.TryGetProperty("totem", out var totem) && totem.TryGetProperty("cluster_name", out var c) ? PveJson.Text(c) : null;
            JoinMember? member = null;
            var addresses = new List<(string Name, string Address)>();
            if (list.ValueKind == JsonValueKind.Array)
            {
                foreach (var node in list.EnumerateArray())
                {
                    string? Field(string field) => node.TryGetProperty(field, out var v) ? PveJson.Text(v) : null;
                    if (Field("name") is not { } nodeName)
                        continue;
                    addresses.AddRange(_AddressFields.Select(Field).OfType<string>().Select(a => (nodeName, a)));
                    if (member is null && (preferred is null || nodeName == preferred) && Field("pve_addr") is { } api && Field("pve_fp") is { } fp)
                        // Link 0 given by a name (old clusters): "join-facts" only accepts an IPv4, the API address replaces it.
                        member = new JoinMember(nodeName, api, fp, Field("ring0_addr") is { } ring0 && NodeJoinRules.IsIpv4(ring0) ? ring0 : api);
                }
            }

            return (member, links, name, addresses);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Ajout d'un nœud : informations d'ajout illisibles ({Message})", ex.Message);
            return (null, 1, null, []);
        }
    }

    private async Task<string?> VersionAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var version = await reader.GetAsync<JsonElement>("version", ct: ct);
            return version.TryGetProperty("version", out var v) ? PveJson.Text(v) : null;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Ajout d'un nœud : version illisible ({Message})", ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Cluster member through which the new node enters: name, address of its API, fingerprint of its certificate, address of link 0.
    /// </summary>
    private sealed record JoinMember(string Name, string Address, string Fingerprint, string Ring0);
}
