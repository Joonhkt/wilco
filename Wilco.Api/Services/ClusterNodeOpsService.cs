using System.Diagnostics;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IClusterNodeOpsService
{
    /// <summary>Renew the certificates: for each node, ACME, self-signed (SSH key) or skipped (reason), with its expiry.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="node">A single node (node page): the preview and "Blocked" are only about it; null: all.</param>
    Task<ClusterNodeOpsPreviewDto> PreviewCertificatesAsync(string datacenterId, CancellationToken ct, string? node = null);

    /// <summary>Launches the certificate renewal: one job, one node after the other, expiry before and after.</summary>
    Task<JobDto> StartCertificatesAsync(string datacenterId, AppUser user, CancellationToken ct, string? node = null);

    /// <summary>SSH script then subscription banner: for each node, what will be done or why it is skipped.</summary>
    Task<ClusterNodeOpsPreviewDto> PreviewScriptsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Launches the update of the SSH script and the removal of the banner (checked functions, both without a request) on the checked nodes (all
    ///     reached nodes without a request): one job, one node after the other.
    /// </summary>
    Task<JobDto> StartScriptsAsync(string datacenterId, NodeScriptsRequest? request, AppUser user, CancellationToken ct);

    /// <summary>Same thing for a PBS server reached by the key (its single "localhost" line).</summary>
    Task<JobDto> StartPbsScriptsAsync(string serverId, NodeScriptsRequest? request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Script of each reached host that the person sees (datacenters read in full, PBS): version read at the last contact, online,
    ///     banner removed by the application. Nothing is read again on the hosts.
    /// </summary>
    Task<NodeSshScriptHostsDto> ScriptHostsAsync(string? datacenterId, CancellationToken ct);
}

/// <summary>
///     Actions on all nodes of a datacenter (datacenter page, Administration › All nodes), as jobs of one sub-task per node,
///     one after the other. Certificates: ACME ordered through the API (armed client, task tracked), self-signed regenerated through the SSH key
///     ("updatecerts"), then the new certificate awaited on the node's interface, expiry before → after. SSH script and banner:
///     "self-update" then "nag-remove" on the reached nodes (pinned fingerprint). Skipped nodes: their reason in the job. Audit of
///     writes on success and failure, refused launch audited.
/// </summary>
internal sealed class ClusterNodeOpsService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    NodeSshService ssh,
    INodeTuningService tuning,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IAccessContext access,
    IDbContextFactory<WilcoDbContext> contexts,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    JobWaiter waiter,
    ISettingsService settings,
    TimeProvider time,
    INodeShellService shells,
    ILogger<ClusterNodeOpsService> logger) : IClusterNodeOpsService
{
    /// <summary>One launch at a time: two clicks never launch two jobs.</summary>
    private static readonly SemaphoreSlim _Launch = new(1, 1);

    private static string E(string value) => Uri.EscapeDataString(value);

    // ------------------------------------------------------------------ certificats

    public async Task<ClusterNodeOpsPreviewDto> PreviewCertificatesAsync(string datacenterId, CancellationToken ct, string? node = null) =>
        (await CertificatePlanAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct, node)).Preview;

    public async Task<JobDto> StartCertificatesAsync(string datacenterId, AppUser user, CancellationToken ct, string? node = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await LaunchAsync(datacenter, user, ToolIds.ClusterCertificates, F(Messages.ClusterOps_Certificates_Title, node ?? datacenter.Name), async () =>
        {
            var (preview, all) = await CertificatePlanAsync(datacenter, ct, node);
            // A single node: the others are neither renewed nor listed.
            var plans = all.Where(p => node is null || p.Facts.Node == node).ToList();
            return (preview, () => plans.Select(p => p.Renewal switch
                {
                    CertificateRenewal.None => JobPhase.Of(p.Facts.Node, [Skipped(p.Facts.Node, p.Text, warn: true)], blocking: false),
                    CertificateRenewal.Valid => JobPhase.Of(p.Facts.Node, [Skipped(p.Facts.Node, p.Text, warn: false)], blocking: false),
                    _ => JobPhase.Of(p.Facts.Node, CertificateSteps(datacenter, user, p), description: p.Text)
                }).ToList(),
                string.Join(", ", plans.Select(p => $"{p.Facts.Node} ({p.Renewal})")));
        }, ct);
    }

    private async Task<(ClusterNodeOpsPreviewDto Preview, IReadOnlyList<CertificatePlan> Plans)> CertificatePlanAsync(DatacenterRecord datacenter, CancellationToken ct, string? onlyNode = null)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        var reader = clients.CreateReader(datacenter);
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = await ssh.JoinedAsync(datacenter.Id, ct);
        var facts = await Task.WhenAll(nodes.Select(n => FactsAsync(reader, n.Name, n.Online, ct)));
        var renewBefore = time.GetUtcNow().AddDays(Math.Max(1, settings.GetInteger(MaintenanceSettings.CertificateRenewDays)));
        var plans = facts.Select(f =>
        {
            var (renewal, text) = ClusterNodeOpsRules.Certificate(f, datacenter.TlsFingerprint, hasKey && joined.ContainsKey(f.Node), renewBefore);
            return new CertificatePlan(f, renewal, text);
        }).ToList();
        // A single node: the preview and "Blocked" are only about it; a node absent from the datacenter is refused (not an empty list).
        if (onlyNode is not null)
        {
            plans = [.. plans.Where(p => p.Facts.Node == onlyNode)];
            if (plans.Count == 0)
                throw ApiException.NotFound(F(Messages.ActionPlanner_Validation_UnknownNode, onlyNode));
        }

        var preview = new ClusterNodeOpsPreviewDto
        {
            Datacenter = datacenter.ToRef(),
            Nodes = plans.Select(p => new ClusterNodeOpDto
            {
                Node = p.Facts.Node, Plan = Renews(p) ? p.Text : null, Skip = Renews(p) ? null : p.Text, ExpiresAt = p.Facts.Served?.NotAfter
            }).ToList(),
            // Nothing to renew: the real reason (all valid for more than N days, otherwise what prevents the first node).
            Blocked = plans.Any(Renews) ? null
                : plans.All(p => p.Renewal == CertificateRenewal.Valid)
                    ? F(Messages.ClusterOps_CertificatesValid, Math.Max(1, settings.GetInteger(MaintenanceSettings.CertificateRenewDays)))
                    : plans.FirstOrDefault(p => p.Renewal != CertificateRenewal.Valid)?.Text ?? Messages.ClusterOps_NothingToDo
        };
        return (WithRunning(preview), plans);
    }

    private static bool Renews(CertificatePlan plan) => plan.Renewal is CertificateRenewal.Acme or CertificateRenewal.SelfSigned;

    private async Task<CertificateNodeFacts> FactsAsync(ProxmoxClient reader, string node, bool online, CancellationToken ct)
    {
        if (!online)
            return new CertificateNodeFacts(node, false, false, null, null);
        try
        {
            var configTask = reader.GetAsync<JsonElement>($"nodes/{E(node)}/config", ct: ct);
            var servedTask = ServedAsync(reader, node, ct);
            await Task.WhenAll(configTask, servedTask);
            return new CertificateNodeFacts(node, true, AcmeConfigured(configTask.Result), servedTask.Result, null);
        }
        catch (ApiException ex)
        {
            return new CertificateNodeFacts(node, true, false, null, ex.Message);
        }
    }

    /// <summary>ACME configured on the node (GET /nodes/{nœud}/config): an "acmedomainN" domain, or "acme" with its domains (old format).</summary>
    internal static bool AcmeConfigured(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.EnumerateObject().Any(p =>
            p.Name.StartsWith("acmedomain", StringComparison.Ordinal)
            || (p.Name == "acme" && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Contains("domains=", StringComparison.Ordinal)));

    private async Task<NodeCertificateDto?> ServedAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        var json = await reader.GetAsync<JsonElement>($"nodes/{E(node)}/certificates/info", ct: ct);
        return NodeParsers.Certificates(json, time.GetUtcNow(), settings).FirstOrDefault(c => c.Served);
    }

    /// <summary>
    ///     Steps of a node: the renewal (precondition: on failure, nothing else), then the check, which waits for the interface to present
    ///     another certificate and states the expiry before → after.
    /// </summary>
    private IReadOnlyList<JobStep> CertificateSteps(DatacenterRecord datacenter, AppUser user, CertificatePlan plan)
    {
        var node = plan.Facts.Node;
        var before = plan.Facts.Served;
        var renew = new JobStep(F(Messages.ClusterOps_Step_Renew, node), async (context, token) =>
        {
            await context.ReportAsync(plan.Text);
            if (plan.Renewal == CertificateRenewal.SelfSigned)
            {
                var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.UpdateCerts, user, lines => context.AppendOutputAsync(lines), token);
                if (!run.Success)
                    throw ApiException.InvalidState(F(Messages.ClusterOps_SshFailed, node, run.Error));
                return null;
            }

            // ACME certificate already presented: renewed without "force" (only those under 30 days are offered); otherwise, first one ordered.
            var renewing = before?.Filename == ClusterNodeOpsRules.CustomCertificate;
            return await AcmeAsync(datacenter, user, node, renewing, token);
        }) { Guard = true };

        var check = new JobStep(F(Messages.ClusterOps_Step_Check, node), async (context, token) =>
        {
            var reader = clients.CreateReader(datacenter);
            NodeCertificateDto? after = null;
            await waiter.WaitAsync(context, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(MaintenanceSettings.CertificateRenewMinutes))),
                F(Messages.ClusterOps_CertTimeout, node), async probe =>
                {
                    after = await ServedAsync(reader, node, probe);
                    var changed = after is not null && (!ClusterNodeOpsRules.SameFingerprint(after.Fingerprint, before?.Fingerprint) || after.NotAfter > before?.NotAfter);
                    return (changed, changed ? "" : Messages.ClusterOps_CertWaiting);
                }, token, reportDone: false);
            await context.ReportAsync(ClusterNodeOpsRules.Expiry(before?.NotAfter, after?.NotAfter));
            return null;
        }) { Closing = true };
        return [renew, check];
    }

    /// <summary>ACME by the armed client (arming veto), audited on success as on failure; the task is tracked and the job waits for it to end.</summary>
    private async Task<string?> AcmeAsync(DatacenterRecord datacenter, AppUser user, string node, bool renewing, CancellationToken ct)
    {
        var details = renewing ? "certificat ACME renouvelé (PUT)" : "certificat ACME commandé (POST)";
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var writer = clients.CreateWriter(datacenter, user);
            var path = $"nodes/{E(node)}/certificates/acme/certificate";
            var upid = renewing ? await writer.PutAsync(path, null, ct) : await writer.PostAsync(path, null, ct);
            await audit.LogAsync(user, AuditActions.NodeCertificate, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, $"{node} : {details}", user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NodeCertificate, AuditEntityTypes.Node, node,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    // ------------------------------------------------------------------ SSH script and banner

    public async Task<ClusterNodeOpsPreviewDto> PreviewScriptsAsync(string datacenterId, CancellationToken ct) =>
        (await ScriptPlanAsync(await inventory.GetDatacenterAsync(datacenterId, ct), null, ct)).Preview;

    public async Task<JobDto> StartScriptsAsync(string datacenterId, NodeScriptsRequest? request, AppUser user, CancellationToken ct) =>
        await StartScriptsAsync(await inventory.GetDatacenterAsync(datacenterId, ct), request, user, ct);

    public async Task<JobDto> StartPbsScriptsAsync(string serverId, NodeScriptsRequest? request, AppUser user, CancellationToken ct)
    {
        var server = await ssh.GetEndpointAsync(serverId, ct);
        if (server.Kind != EndpointKind.Pbs)
            throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, serverId));
        return await StartScriptsAsync(server, request, user, ct);
    }

    private async Task<JobDto> StartScriptsAsync(DatacenterRecord endpoint, NodeScriptsRequest? request, AppUser user, CancellationToken ct)
    {
        var (script, banner) = (request?.UpdateScript ?? true, request?.RemoveNag ?? true);
        var title = F(script && banner ? Messages.ClusterOps_Scripts_Title : script ? Messages.ClusterOps_Script_Title : Messages.ClusterOps_Nag_Title,
            endpoint.Name);
        return await LaunchAsync(endpoint, user, ToolIds.ClusterNodeScripts, title, async () =>
        {
            var (preview, plans) = await ScriptPlanAsync(endpoint, request, ct);
            return (preview, () => plans.Select(p => p.Run
                    ? JobPhase.Of(p.Node, ScriptSteps(endpoint, user, p.Node, p.Version, script, banner), blocking: false, description: p.Text)
                    : JobPhase.Of(p.Node, [Skipped(p.Node, p.Text, warn: !p.UpToDate)], blocking: false))
                .ToList(), string.Join(", ", plans.Where(p => p.Run).Select(p => p.Node)));
        }, ct);
    }

    /// <summary>
    ///     Plan of each node (or of the PBS): without a request, all nodes, script and banner; with one, the checked nodes and checked functions
    ///     (nothing checked: refusal). The banner of a node with an up-to-date script is read again ("facts") only if it is to be removed.
    /// </summary>
    private async Task<(ClusterNodeOpsPreviewDto Preview, IReadOnlyList<ScriptPlan> Plans)> ScriptPlanAsync(DatacenterRecord endpoint,
        NodeScriptsRequest? request, CancellationToken ct)
    {
        var (script, banner) = (request?.UpdateScript ?? true, request?.RemoveNag ?? true);
        IReadOnlyList<(string Name, bool Online)> nodes;
        if (endpoint.Kind == EndpointKind.Pbs)
            nodes = [(NodeSshRules.PbsNode, true)];
        else
        {
            inventory.Invalidate(endpoint.Id);
            nodes = (await inventory.GetNodesAsync(endpoint, ct)).Select(n => (n.Name, n.Online))
                .Where(n => request is not { Nodes.Count: > 0 } || request.Nodes.Contains(n.Name, StringComparer.Ordinal))
                .OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        }

        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = await ssh.JoinedAsync(endpoint.Id, ct);
        var plans = await Task.WhenAll(nodes.Select(async n =>
        {
            var isJoined = joined.TryGetValue(n.Name, out var version);
            var nag = SubscriptionNagState.Unknown;
            if (banner && hasKey && n.Online && isJoined && NodeSshRules.ScriptState(version) is NodeSshScriptState.Current or NodeSshScriptState.Newer)
                (version, nag) = await NagAsync(endpoint, n.Name, version, ct);
            var (run, text) = ClusterNodeOpsRules.Script(n.Online, isJoined, version, nag, script, banner);
            return new ScriptPlan(n.Name, run, text, !run && n.Online && isJoined && NodeSshRules.ScriptState(version) != NodeSshScriptState.Reinstall,
                version);
        }));
        var preview = new ClusterNodeOpsPreviewDto
        {
            Datacenter = endpoint.ToRef(),
            Nodes = plans.Select(p => new ClusterNodeOpDto { Node = p.Node, Plan = p.Run ? p.Text : null, Skip = p.Run ? null : p.Text }).ToList(),
            Blocked = !hasKey ? Messages.NodeSsh_NoKey
                : !script && !banner ? Messages.ClusterOps_NoFunction
                : plans.Any(p => p.Run) ? null
                // Asked for one node: what prevents it, "nothing to do" only when it is up to date.
                : request is { Nodes.Count: 1 } && plans is [{ UpToDate: false } only] ? only.Text
                : Messages.ClusterOps_NothingToDo
        };
        return (WithRunning(preview), plans);
    }

    public async Task<NodeSshScriptHostsDto> ScriptHostsAsync(string? datacenterId, CancellationToken ct)
    {
        var status = await ssh.GetStatusAsync(ct);
        var read = access.Scope(Capabilities.Infrastructure);
        var seesPbs = access.Scope(Capabilities.Pbs).IsEverything;
        var scoped = !string.IsNullOrEmpty(datacenterId);
        // A datacenter (or a PBS) requested: that one only (neither the others, nor the PBS of a datacenter, nor the datacenters of a PBS). Member
        // node: the datacenter of its nodes, its nodes only further down.
        var endpoints = (await datacenters.GetAllAsync(ct))
            .Where(d => (read.CoversDatacenter(d.Id) || status.Hosts.Any(h => h.DatacenterId == d.Id && read.CoversNode(d.Id, h.Node))) && (!scoped || d.Id == datacenterId))
            .Concat((await pbsServers.GetAllAsync(ct)).Where(p => seesPbs && (!scoped || p.Id == datacenterId)))
            .ToDictionary(d => d.Id, StringComparer.Ordinal);
        HashSet<(string, string)> nagRemoved;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            nagRemoved = (await db.NodePreferences.AsNoTracking().Where(p => p.RemoveSubscriptionNag).Select(p => new { p.DatacenterId, p.Node }).ToListAsync(ct))
                .Select(p => (p.DatacenterId, p.Node)).ToHashSet();
        }

        // Online: the datacenter's inventory (kept in cache); if unreadable, its nodes become offline. A PBS counts as online.
        var online = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var dc in endpoints.Values.Where(e => e.Kind == EndpointKind.Pve && status.Hosts.Any(h => h.DatacenterId == e.Id)))
        {
            try
            {
                online[dc.Id] = (await inventory.GetNodesAsync(dc, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Script SSH : nœuds de {Datacenter} illisibles ({Error})", dc.Name, ex.Message);
                online[dc.Id] = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        var hosts = status.Hosts.Where(h => endpoints.TryGetValue(h.DatacenterId, out var e) && (e.Kind == EndpointKind.Pbs || read.CoversNode(h.DatacenterId, h.Node))).ToList();
        // The command (maintenance script, authorized_keys line) only to whoever can paste the script again on a returned host, like
        // the screen: node maintenance on the whole datacenter, or PBS actions on "all"; a datacenter outside the scope is not returned.
        var maintain = access.Scope(Capabilities.NodesMaintenance);
        var operatePbs = access.Scope(Capabilities.PbsOperate).IsEverything;
        var mayInstall = endpoints.Values.Any(e => e.Kind == EndpointKind.Pbs ? operatePbs : maintain.CoversDatacenter(e.Id));
        return new NodeSshScriptHostsDto
        {
            HasKey = status.HasKey || status.RemoteKeyEndpoints is not null, ScriptVersion = status.ScriptVersion,
            // The install command (long) only if there is a script to paste again, or if the requested datacenter has no reached host.
            InstallCommand = mayInstall && NodeSshScriptRules.ShowInstallCommand(
                hosts.Any(h => h.ScriptState == NodeSshScriptState.Reinstall || (endpoints[h.DatacenterId].Kind == EndpointKind.Pve && shells.PtyRefused(h.DatacenterId, h.Node))),
                scoped, hosts.Count)
                ? status.InstallCommand
                : null,
            Hosts = hosts
                .Select(h => (Host: h, Endpoint: endpoints[h.DatacenterId]))
                .OrderBy(x => x.Endpoint.Kind).ThenBy(x => x.Endpoint.Name, StringComparer.CurrentCulture).ThenBy(x => x.Host.Node, StringComparer.Ordinal)
                .Select(x => new NodeSshScriptHostDto
                {
                    EndpointId = x.Endpoint.Id, EndpointName = x.Endpoint.Name, Kind = x.Endpoint.Kind, Protection = x.Endpoint.Protection,
                    Node = x.Host.Node, Label = NodeSshService.EntityName(x.Endpoint, x.Host.Node),
                    Online = x.Endpoint.Kind == EndpointKind.Pbs || (online.TryGetValue(x.Endpoint.Id, out var up) && up.Contains(x.Host.Node)),
                    ScriptVersion = x.Host.ScriptVersion, ScriptState = x.Host.ScriptState,
                    NagRemoved = nagRemoved.Contains((x.Endpoint.Id, x.Host.Node)),
                    PtyRefused = x.Endpoint.Kind == EndpointKind.Pve && shells.PtyRefused(x.Endpoint.Id, x.Host.Node)
                }).ToList()
        };
    }

    /// <summary>
    ///     Script version and banner of a node with an up-to-date script, read by "facts" (reading, without audit): an already up-to-date node is not
    ///     offered. Failed reading: unknown state, the node remains to be done.
    /// </summary>
    private async Task<(int? Version, SubscriptionNagState Nag)> NagAsync(DatacenterRecord datacenter, string node, int? version, CancellationToken ct)
    {
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.Facts, AppUser.System, _ => Task.CompletedTask, ct);
        var facts = run.Success ? NodeTuningRules.ParseFacts(run.Output) : null;
        return (facts?.Version ?? version, facts?.Nag ?? SubscriptionNagState.Unknown);
    }

    /// <summary>
    ///     Script updated if checked and behind (precondition: on failure, the banner is not attempted), then banner removed if it is
    ///     checked, and remembered for after the updates. Script up to date or newer: no "self-update", which would bring a newer
    ///     script back to that of the application; unknown version: read first ("check"), the script is only replaced if it is older.
    /// </summary>
    private IReadOnlyList<JobStep> ScriptSteps(DatacenterRecord endpoint, AppUser user, string node, int? version, bool updateScript, bool removeNag)
    {
        var steps = new List<JobStep>(2);
        if (updateScript && NodeSshRules.ScriptState(version) is NodeSshScriptState.SelfUpdate or NodeSshScriptState.Unknown)
            steps.Add(new JobStep(F(Messages.ClusterOps_Step_Script, node), async (context, token) =>
            {
                if (NodeSshRules.ScriptState(version) == NodeSshScriptState.Unknown)
                {
                    var check = await ssh.TestAsync(endpoint.Id, node, user, token);
                    if (!check.Success)
                        throw ApiException.InvalidState(check.Message);
                    if (NodeSshRules.ScriptState((await ssh.JoinedAsync(endpoint.Id, token)).GetValueOrDefault(node)) is NodeSshScriptState.Current
                        or NodeSshScriptState.Newer)
                    {
                        await context.ReportAsync(check.Message);
                        return null;
                    }
                }

                var result = await ssh.UpdateScriptAsync(endpoint.Id, node, user, token);
                if (!result.Success)
                    throw ApiException.InvalidState(result.Message);
                await context.ReportAsync(result.Message);
                return null;
            }) { Guard = true });
        if (removeNag)
            steps.Add(new JobStep(F(Messages.ClusterOps_Step_Nag, node), async (context, token) =>
            {
                await tuning.RemoveNagAsync(endpoint.Kind, endpoint.Id, node, user, token);
                await context.ReportAsync(F(Messages.ClusterOps_NagRemoved, NodeSshService.EntityName(endpoint, node)));
                return null;
            }));
        return steps;
    }

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Launch, one at a time (two clicks never launch two jobs): preview recomputed, refusal if it blocks (nothing to do, no key,
    ///     cluster operation in progress), arming checked, then the job. Every refusal is audited.
    /// </summary>
    private async Task<JobDto> LaunchAsync(DatacenterRecord datacenter, AppUser user, string tool, string title,
        Func<Task<(ClusterNodeOpsPreviewDto Preview, Func<List<JobPhase>> Phases, string Nodes)>> plan, CancellationToken ct)
    {
        await _Launch.WaitAsync(ct);
        try
        {
            var (preview, phases, nodes) = await plan();
            if (preview.Blocked is { } blocked)
                throw ApiException.InvalidState(blocked);
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForTool(tool, datacenter.Kind), ct);
            var job = await jobs.StartPhasesAsync(tool, title, datacenter, user, phases(), Origin(datacenter));
            logger.LogInformation("{Title} lancé par {User} : {Nodes}", title, user.Email, nodes);
            return job;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_RefusedM), tool, title, ex.Message)
            });
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    /// <summary>Skipped node: a step that says why, as a warning unless it is already up to date (nothing to do).</summary>
    private static JobStep Skipped(string node, string reason, bool warn) => new(F(Messages.ClusterOps_Step_Skipped, node), async (context, _) =>
    {
        await context.ReportAsync(reason);
        if (warn)
            context.Warn(reason);
        return null;
    });

    /// <summary>
    ///     A cluster operation in progress on this datacenter (<see cref="ClusterNodeOpsRules.Conflicts" />: full shutdown, maintenance,
    ///     adding or removing a node, the other "All nodes" action) blocks the launch; its link is returned.
    /// </summary>
    private ClusterNodeOpsPreviewDto WithRunning(ClusterNodeOpsPreviewDto preview)
    {
        var running = jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == preview.Datacenter.Id && !j.IsFinished && ClusterNodeOpsRules.Conflicts(j.Tool));
        return running is null ? preview : preview with { Blocked = F(Messages.ClusterOps_Running, running.Title), ActiveJobId = running.Id };
    }

    private static string Origin(DatacenterRecord datacenter) => ClusterNodeOpsRules.Origin(datacenter.Id, datacenter.Kind);

    private sealed record CertificatePlan(CertificateNodeFacts Facts, CertificateRenewal Renewal, string Text);

    private sealed record ScriptPlan(string Node, bool Run, string Text, bool UpToDate, int? Version);
}
