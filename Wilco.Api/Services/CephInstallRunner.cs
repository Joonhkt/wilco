using Wilco.Contrats;
using System.Net.WebSockets;
using System.Security.Authentication;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services.Consoles;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Installation of Ceph on a node, a step of "Configure Ceph", like the Proxmox Ceph wizard: POST /nodes/{node}/termproxy
///     (cmd=ceph_install, repository from the Settings) under the arming veto (audited), then the terminal over vncwebsocket, exactly like
///     a node update (<see cref="NodeUpgradeRunner" />). Proxmox only runs pveceph install for root@pam in session: with an API token
///     it opens /bin/login, seen here as a question. Any stop (refusal, prompt, error, silence, duration) turns the step into a manual action
///     with the command to run; the action is detected as done by itself as soon as Ceph answers as installed on the node.
/// </summary>
internal sealed class CephInstallRunner(
    IProxmoxClientFactory clients,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<CephInstallRunner> logger)
{
    public async Task<string?> InstallAsync(DatacenterRecord datacenter, string node, AppUser user, JobStepContext context, CancellationToken ct)
    {
        if (await IsInstalledAsync(datacenter, node, ct))
        {
            await context.ReportAsync(F(Messages.CephSetup_AlreadyInstalled, node));
            return null;
        }

        var repository = settings.GetText(CephSettings.Repository).Trim();
        var writer = clients.CreateWriter(datacenter, user);
        var auditContext = new AuditContext { EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.CephSetup_Audit_Install), repository) };
        PveVncProxy session;
        try
        {
            session = await writer.PostDataAsync<PveVncProxy>($"nodes/{node}/termproxy", new Dictionary<string, string?>
            {
                ["cmd"] = "ceph_install", ["cmd-opts"] = $"--repository\0{repository}"
            }, ct);
            await audit.LogAsync(user, AuditActions.CephSetup, AuditEntityTypes.Node, node, auditContext with { Upid = session.Upid });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.CephSetup, AuditEntityTypes.Node, node,
                auditContext.Failed(ex.Message));
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 or 501 })
                throw Manual(datacenter, node, F(Messages.CephSetup_Console_Refused, node, ex.Message), null);
            throw;
        }

        WebSocket socket;
        try
        {
            socket = await clients.OpenSessionSocketAsync(datacenter, user, NatureFlux.Shell, NodeUpgradeRunner.TerminalTarget(node, session), ct);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or AuthenticationException or InvalidOperationException)
        {
            logger.LogWarning("Ceph sur {Node} de {Datacenter} : terminal Proxmox injoignable ({Message})", node, datacenter.Name, ex.Message);
            throw Manual(datacenter, node, F(Messages.CephSetup_Console_ConnectFailed, node, ex.Message), null);
        }

        using (socket)
            return await RunSessionAsync(socket, datacenter, node, session, context, ct);
    }

    /// <summary>Ceph installed on the node: its status answers, or only says that it is not yet initialized or configured.</summary>
    internal async Task<bool> IsInstalledAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        CephSetupRules.HasPackages(await CephReader.NodeStateAsync(clients.CreateReader(datacenter), node, ct));

    /// <summary>Manual action: the command to run, detected as done by itself as soon as Ceph is installed on the node.</summary>
    private JobManualActionRequiredException Manual(DatacenterRecord datacenter, string node, string instruction, string? output) =>
        new(new JobManualAction(instruction, $"pveceph install --repository {settings.GetText(CephSettings.Repository).Trim()}", output, CanSkip: false)
        {
            Detect = token => IsInstalledAsync(datacenter, node, token)
        });

    /// <summary>Terminal session: authentication, output kept in the step, apt confirmation, ends on "installed ceph … successfully".</summary>
    internal Task<string?> RunSessionAsync(WebSocket socket, DatacenterRecord datacenter, string node, PveVncProxy session, JobStepContext context,
        CancellationToken ct)
    {
        var parser = new CephInstallConsoleParser();
        var silence = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.ConsoleSilenceSeconds));
        var minutes = settings.GetInteger(CephSettings.InstallMinutes);
        return TermProxySession.RunAsync(socket, session, parser, new TermProxyScript
        {
            Silence = silence,
            Deadline = time.GetUtcNow() + TimeSpan.FromMinutes(minutes),
            SilenceText = () => F(Messages.CephSetup_Console_Silence, node, (int)silence.TotalSeconds),
            TimeoutText = () => F(Messages.CephSetup_Console_Timeout, node, minutes),
            AuthRefusedText = answer => F(Messages.CephSetup_Console_Refused, node, answer),
            ConfirmedText = () => F(Messages.CephSetup_Console_Confirmed, node),
            FailedText = reason => F(Messages.CephSetup_Console_Failed, node, reason),
            QuestionText = reason => parser.LoginPrompt ? F(Messages.CephSetup_Console_Login, node) : F(Messages.CephSetup_Console_Question, node, reason),
            SucceededText = () => F(Messages.CephSetup_Installed, node),
            ClosedText = () => F(Messages.CephSetup_Console_Closed, node),
            SucceededWhenClosed = () => parser.Installed,
            Manual = (instruction, output) => Manual(datacenter, node, instruction, output),
            ConnectionLost = ex => logger.LogWarning("Ceph sur {Node} : terminal coupé pendant l'installation ({Message})", node, ex.Message)
        }, context, time, ct);
    }
}
