using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Services.Scheduling;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Server scripts updated at startup (automatic task checked at deployment, on request,
///     in the docker compose). With <c>WILCO_SCRIPTS_AUTO=true</c>, once after startup: each node or PBS whose key is accepted
///     and whose script is older than wilco goes through the "Update the script" path (<see cref="NodeSshService.UpdateScriptAsync" />),
///     one server at a time, under the system user "wilco (démarrage)"; the connector veto lets it through without arming
///     (<see cref="ArmingExemptions.ScriptsAuto" />), and only this action. Offline, in maintenance, job running or key not accepted:
///     skipped, with its reason (<see cref="ScriptsAutoRules" />). Summary: one audit line read by the admins' bell, one
///     <c>SCRIPTS-AUTO:</c> line in the log (read by the deployment script).
/// </summary>
internal sealed class ScriptsAutoService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    NodeSshService ssh,
    IInventoryService inventory,
    MaintenanceRegistry maintenance,
    IJobRunner jobs,
    IAuditService audit,
    ILogger<ScriptsAutoService> logger)
{
    /// <summary>System user of the update at startup: the only author the connector exemption covers.</summary>
    internal static readonly AppUser User = new(ArmingExemptions.ScriptsAutoPrincipal, $"{AppIdentity.Name} (démarrage)", [], null, null);

    /// <summary>Entity of the summary line (docker compose setting).</summary>
    internal const string SummaryEntity = "scripts-auto";

    /// <summary>One pass: decides, updates one server at a time, audits the summary and writes it to the log; returns the log line.</summary>
    public async Task<string> RunAsync(CancellationToken ct)
    {
        var outcomes = new List<ScriptsAutoOutcome>();
        var skipped = new List<(ScriptsAutoNode Node, ScriptsAutoSkip Reason)>();
        if (await ssh.IsReadyAsync(ct))
        {
            var endpoints = (await datacenters.GetAutomaticAsync(ct)).Concat(await pbsServers.GetAutomaticAsync(ct)).ToList();
            foreach (var endpoint in endpoints)
            {
                foreach (var node in await NodesAsync(endpoint, ct))
                {
                    var (verdict, reason) = ScriptsAutoRules.Decide(node, NodeSshRules.ScriptVersion);
                    if (verdict == ScriptsAutoVerdict.Skip)
                        skipped.Add((node, reason));
                    else if (verdict == ScriptsAutoVerdict.Update)
                        outcomes.Add(await UpdateAsync(endpoint, node, ct));
                }
            }
        }

        var line = ScriptsAutoRules.LogLine(outcomes, skipped);
        logger.LogInformation("{Line}", line);
        if (outcomes.Count + skipped.Count > 0)
            await SummaryAsync(outcomes, skipped);
        return line;
    }

    /// <summary>Servers of a datacenter (inventory nodes) or the PBS, with key, version, state, maintenance and running job.</summary>
    private async Task<IReadOnlyList<ScriptsAutoNode>> NodesAsync(DatacenterRecord endpoint, CancellationToken ct)
    {
        var joined = await ssh.JoinedAsync(endpoint.Id, ct);
        var job = jobs.GetRecent().Any(j => !j.IsFinished && j.DatacenterId == endpoint.Id);
        if (endpoint.Kind == EndpointKind.Pbs)
            return [new ScriptsAutoNode(endpoint.Name, NodeSshRules.PbsNode, joined.ContainsKey(NodeSshRules.PbsNode), joined.GetValueOrDefault(NodeSshRules.PbsNode), true, false, job)];

        IReadOnlyList<NodeSummary> nodes;
        IReadOnlyDictionary<string, string> busy;
        try
        {
            nodes = await inventory.GetNodesAsync(endpoint, ct);
            busy = await maintenance.UnavailableTargetsAsync(endpoint, "", ct, needsKvm: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Datacenter unreadable: its enrolled nodes are skipped as offline, nothing is attempted.
            logger.LogWarning("Scripts au démarrage : {Datacenter} illisible ({Error})", endpoint.Name, ex.Message);
            return [.. joined.Select(j => new ScriptsAutoNode(endpoint.Name, j.Key, true, j.Value, false, false, job))];
        }

        return
        [
            .. nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new ScriptsAutoNode(endpoint.Name, n.Name, joined.ContainsKey(n.Name),
                joined.GetValueOrDefault(n.Name), n.Online, busy.ContainsKey(n.Name), job))
        ];
    }

    /// <summary>
    ///     The "Update the script" path; a refusal before the command (veto, fingerprint) is not audited by it: it is here, as a failure.
    /// </summary>
    private async Task<ScriptsAutoOutcome> UpdateAsync(DatacenterRecord endpoint, ScriptsAutoNode node, CancellationToken ct)
    {
        try
        {
            var result = await ssh.UpdateScriptAsync(endpoint.Id, node.Node, User, ct);
            return new ScriptsAutoOutcome(node.Endpoint, node.Node, result.Success, result.Success ? null : result.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await audit.LogAsync(User, AuditActions.NodeSshScriptAuto, endpoint.Kind == EndpointKind.Pbs ? AuditEntityTypes.PbsServer : AuditEntityTypes.Node,
                node.Node, new AuditContext
                {
                    EntityName = NodeSshService.EntityName(endpoint, node.Node), Datacenter = endpoint, Success = false, Detail = AuditDetail.Verbatim(ex.Message)
                });
            return new ScriptsAutoOutcome(node.Endpoint, node.Node, false, ex.Message);
        }
    }

    /// <summary>Summary line in the audit ("scripts-auto" setting): read by the admins' bell, as a failure if there is one.</summary>
    private async Task SummaryAsync(IReadOnlyList<ScriptsAutoOutcome> outcomes, IReadOnlyList<(ScriptsAutoNode Node, ScriptsAutoSkip Reason)> skipped)
    {
        var failed = outcomes.Where(o => !o.Success).ToList();
        var detail = AuditDetail.Of(nameof(Messages.ScriptsAuto_Summary), outcomes.Count - failed.Count, skipped.Count, failed.Count);
        if (failed.Count > 0)
            detail += AuditDetail.Of(nameof(Messages.Words_Semicolon))
                      + AuditDetail.Of(nameof(Messages.ScriptsAuto_Failed), ObjectList.Block(failed.Select(f => $"{f.Endpoint}/{f.Node} ({f.Error})")));
        if (skipped.Count > 0)
            detail += AuditDetail.Of(nameof(Messages.Words_Semicolon))
                      + AuditDetail.Of(nameof(Messages.ScriptsAuto_Skipped), ObjectList.Block(skipped.Select(s => $"{s.Node.Endpoint}/{s.Node.Node} ({Reason(s.Reason)})")));
        await audit.LogAsync(User, AuditActions.NodeSshScriptAuto, AuditEntityTypes.Setting, SummaryEntity,
            new AuditContext { EntityName = "WILCO_SCRIPTS_AUTO", Success = failed.Count == 0, Detail = detail });
    }

    private static string Reason(ScriptsAutoSkip reason) => reason switch
    {
        ScriptsAutoSkip.NoKey => Messages.ScriptsAuto_Skip_NoKey,
        ScriptsAutoSkip.Reinstall => Messages.ScriptsAuto_Skip_Reinstall,
        ScriptsAutoSkip.Offline => Messages.ScriptsAuto_Skip_Offline,
        ScriptsAutoSkip.Maintenance => Messages.ScriptsAuto_Skip_Maintenance,
        _ => Messages.ScriptsAuto_Skip_Job
    };
}

/// <summary>
///     Runs <see cref="ScriptsAutoService" /> once, after the API startup and the set delay ("Server scripts: wait at
///     startup"), only if the docker compose asks for it (<c>WILCO_SCRIPTS_AUTO=true</c>); otherwise nothing goes out.
/// </summary>
internal sealed class ScriptsAutoScheduler(IServiceProvider services, IOptions<WilcoOptions> options, ISettingsService settings,
    IHostApplicationLifetime lifetime, TimeProvider time, ILogger<ScriptsAutoScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.ScriptsAuto)
            return;
        try
        {
            await lifetime.WaitStartedAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(NoeudsSettings.ScriptsAutoDelaySeconds))), time, stoppingToken);
            await services.GetRequiredService<ScriptsAutoService>().RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
        // Any error: an exception escaping from here would stop the API.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{Prefix} passe interrompue ({Error})", ScriptsAutoRules.LogPrefix, ex.Message);
        }
    }
}
