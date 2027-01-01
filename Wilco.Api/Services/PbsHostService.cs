using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Actions on the PBS server itself: restart, shut down, update its packages, test the connection.</summary>
public interface IPbsHostService
{
    /// <summary>Restarts or shuts down the server (POST /nodes/localhost/status) under its arming; audited (success and failure).</summary>
    Task PowerAsync(string serverId, PbsPowerCommand command, AppUser user, CancellationToken ct);

    /// <summary>Updates the server packages through the SSH key ("upgrade" of the script): a job, under the server arming.</summary>
    Task<JobDto> UpgradeAsync(string serverId, AppUser user, CancellationToken ct);

    /// <summary>Reaches the server with its token (GET /version, read); returns the version, audited (success and failure).</summary>
    Task<string> TestAsync(string serverId, AppUser user, CancellationToken ct);
}

/// <summary>
///     PBS server: power through the armed client (arming veto of <see cref="IProxmoxClientFactory.CreateWriter" />), packages through the
///     SSH key (<see cref="NodeSshService" />, arming and audit included). Same codes as a host, PBS object (3112, 3113, 3181, 3193).
/// </summary>
internal sealed class PbsHostService(NodeSshService ssh, IProxmoxClientFactory clients, IAuditService audit, IJobRunner jobs, PbsModules modules) : IPbsHostService
{
    public async Task PowerAsync(string serverId, PbsPowerCommand command, AppUser user, CancellationToken ct)
    {
        if (!Enum.IsDefined(command))
            throw ApiException.Validation(Messages.Pbs_Validation_PowerCommand);
        var server = await ServerAsync(serverId, ct);
        var (action, word) = command == PbsPowerCommand.Reboot ? (AuditActions.NodeReboot, "reboot") : (AuditActions.NodeShutdown, "shutdown");
        var context = new AuditContext { EntityName = server.Name, Datacenter = server, Details = word };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await modules.WriteAsync(user, server, new PbsOrder.Asked("server.power", new { action = word }), () => clients.CreateWriter(server, user)
                .PostAsync($"nodes/{NodeSshRules.PbsNode}/status", new Dictionary<string, string?> { ["command"] = word }, ct), ct);
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
        {
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    public async Task<JobDto> UpgradeAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        await clients.EnsureArmedAsync(server, user, OperationCodes.ForTool(ToolIds.PbsUpgrade), ct);
        var step = new JobStep(F(Messages.PbsHost_Upgrade_Step, server.Name), async (context, token) =>
        {
            var run = await ssh.RunAsync(server, NodeSshRules.PbsNode, NodeSshCommand.Upgrade, user, lines => context.AppendOutputAsync(lines), token);
            return run.Success ? null : throw ApiException.InvalidState(run.Error ?? server.Name);
        });
        return await jobs.StartAsync(ToolIds.PbsUpgrade, F(Messages.PbsHost_Upgrade_Title, server.Name), server, user, [step], 1,
            $"/pbs/{Uri.EscapeDataString(server.Id)}");
    }

    public async Task<string> TestAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        var context = new AuditContext { EntityName = server.Name, Datacenter = server };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var version = (await clients.CreateReader(server).GetAsync<PveVersion>("version", ct: ct)).Version ?? "";
            await audit.LogAsync(user, AuditActions.TestConnection, AuditEntityTypes.PbsServer, server.Id,
                context with { Duration = stopwatch.Elapsed, Details = version });
            return version;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.TestConnection, AuditEntityTypes.PbsServer, server.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    private async Task<DatacenterRecord> ServerAsync(string serverId, CancellationToken ct)
    {
        var server = await ssh.GetEndpointAsync(serverId, ct);
        return server.Kind == EndpointKind.Pbs ? server : throw ApiException.NotFound(F(Messages.Error_Pbs_NotFound, serverId));
    }
}
