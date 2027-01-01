using Wilco.Contrats;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services.Consoles;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Update of a node, a maintenance step: through a Semaphore template (Ansible) set in Settings, or through the Proxmox
///     console, exactly like its "Upgrade" button (termproxy cmd=upgrade, that is pveupgrade). The console goes through the same
///     mechanism as the VM console: the session (port, single-use ticket) is opened by a POST subject to the arming veto, then
///     the Proxmox vncwebsocket WebSocket is opened by the zone connector, with the datacenter token and TLS policy
///     (<see cref="IProxmoxClientFactory.OpenSessionSocketAsync" />). The full output is kept in the step; any unexpected
///     question, error or prolonged silence stops the session and turns the step into a manual action, with the output as evidence.
/// </summary>
internal sealed class NodeUpgradeRunner(
    IProxmoxClientFactory clients,
    IAuditService audit,
    ISettingsService settings,
    IServiceProvider services,
    TimeProvider time,
    ILogger<NodeUpgradeRunner> logger)
{
    private const string ManualCommand = "apt update && apt full-upgrade";

    /// <summary>Reason why the update through Semaphore is not offered, or null if it is.</summary>
    public async Task<string?> SemaphoreAvailabilityAsync(CancellationToken ct)
    {
        if (settings.GetInteger(MaintenanceSettings.SemaphoreProject) <= 0 || settings.GetInteger(MaintenanceSettings.SemaphoreTemplate) <= 0)
            return Messages.Maintenance_Mode_SemaphoreNotSet;
        if (services.GetService<ISemaphoreClient>() is not { } client)
            return Messages.Maintenance_Mode_SemaphoreMissing;
        try
        {
            return await client.IsConfiguredAsync(ct) ? null : Messages.Maintenance_Mode_SemaphoreDisabled;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Semaphore illisible pour la maintenance : {Message}", ex.Message);
            return F(Messages.Maintenance_Mode_SemaphoreUnavailable, ex.Message);
        }
    }

    /// <summary>
    ///     Launches the Semaphore update template (node name in the set variable), then follows the task and copies its log
    ///     into the step output until it ends; a failure, a stop or the timeout turn into a manual action.
    /// </summary>
    public async Task<string?> SemaphoreAsync(DatacenterRecord datacenter, string node, AppUser user, JobStepContext context, CancellationToken ct)
    {
        var client = services.GetService<ISemaphoreClient>() ?? throw ApiException.ConnectorNotConfigured(Messages.Maintenance_Mode_SemaphoreMissing);
        var project = (int)settings.GetInteger(MaintenanceSettings.SemaphoreProject);
        var template = (int)settings.GetInteger(MaintenanceSettings.SemaphoreTemplate);
        var variable = settings.GetText(MaintenanceSettings.SemaphoreNodeVariable).Trim();
        var extraVars = JsonSerializer.Serialize(new Dictionary<string, string> { [variable] = node });

        var details = F(Messages.Maintenance_Audit_Semaphore, project, template, variable, node);
        SemaphoreTaskDto task;
        try
        {
            // Semaphore is not Proxmox: nothing else judges this launch, and the maintenance may have waited for hours since its own checks.
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.NodeUpgrade, AuditEntityTypes.Node), ct);
            task = await client.StartTaskAsync(project, template, null, extraVars, ct);
            await audit.LogAsync(user, AuditActions.NodeUpgrade, AuditEntityTypes.Node, node, new AuditContext
            {
                EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Verbatim(details) + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Task_Number), task.Id)
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any refusal or error from the connector is audited, whatever its form.
            await audit.LogAsync(user, AuditActions.NodeUpgrade, AuditEntityTypes.Node, node, new AuditContext
            {
                EntityName = node, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(details, ex.Message)
            });
            // The update may be running on the node: a person looks, the step is neither launched again nor skipped.
            if (ex is SemaphoreLaunchUnknownException)
            {
                throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Semaphore_Unknown, node, ex.Message), ManualCommand,
                    CanSkip: false));
            }

            throw;
        }

        await context.ReportAsync(F(Messages.Maintenance_Semaphore_Started, task.Id, task.TemplateName ?? template.ToString(CultureInfo.InvariantCulture)));
        var deadline = time.GetUtcNow() + TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.UpgradeMinutes));
        var lines = new List<string>();
        var shown = task.Status;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
            try
            {
                task = await client.GetTaskAsync(project, task.Id, ct);
                var output = task.IsFinished
                    ? (await client.GetWholeOutputAsync(project, task, time, ct)).Lines
                    : await client.GetTaskOutputAsync(project, task.Id, ct);
                if (output.Count > lines.Count)
                {
                    var fresh = output.Skip(lines.Count).Select(o => o.Output).ToList();
                    lines.AddRange(fresh);
                    await context.AppendOutputAsync(fresh);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Semaphore temporarily unreachable: the task continues on its side, the follow-up resumes at the next round.
                await context.ReportAsync(F(Messages.Maintenance_Semaphore_Unreachable, task.Id, ex.Message));
            }

            switch (task.Status)
            {
                case SemaphoreTaskStatus.Success:
                    await context.ReportAsync(F(Messages.Maintenance_Semaphore_Succeeded, task.Id));
                    return null;
                case SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped:
                    throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Semaphore_Failed, task.Id, task.Status, node),
                        ManualCommand, Tail(lines), CanSkip: false));
            }

            if (time.GetUtcNow() >= deadline)
            {
                throw new JobManualActionRequiredException(new JobManualAction(
                    F(Messages.Maintenance_Semaphore_Timeout, task.Id, settings.GetInteger(MaintenanceSettings.UpgradeMinutes), node), ManualCommand, Tail(lines),
                    CanSkip: false));
            }

            if (task.Status != shown)
            {
                shown = task.Status;
                await context.ReportAsync(F(Messages.Maintenance_Semaphore_Status, task.Id, task.Status));
            }
        }
    }

    /// <summary>
    ///     Update through the Proxmox console: POST /nodes/{node}/termproxy (cmd=upgrade) under the arming veto (audited), then the terminal
    ///     session through vncwebsocket. Proxmox requires Sys.Console on /nodes/{node} (a 403 refusal turns the step into a manual action and says
    ///     so)
    ///     and only runs pveupgrade for root@pam in session: for an API token, even from root@pam, it opens /bin/login instead, without
    ///     error. The wizard therefore never offers this mode (<see cref="Entities.Services.MaintenancePlanner.ConsoleUpgradeAllowed" />); only the
    ///     fake
    ///     Proxmox, more permissive, plays it for a root@pam token, for the session tests.
    /// </summary>
    public async Task<string?> ConsoleAsync(DatacenterRecord datacenter, string node, AppUser user, JobStepContext context, CancellationToken ct)
    {
        var writer = clients.CreateWriter(datacenter, user);
        var auditContext = new AuditContext { EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Maintenance_Audit_Console)) };
        PveVncProxy session;
        try
        {
            session = await writer.PostDataAsync<PveVncProxy>($"nodes/{node}/termproxy", new Dictionary<string, string?> { ["cmd"] = "upgrade" }, ct);
            await audit.LogAsync(user, AuditActions.NodeUpgrade, AuditEntityTypes.Node, node, auditContext with { Upid = session.Upid });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NodeUpgrade, AuditEntityTypes.Node, node,
                auditContext.Failed(ex.Message));
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 })
                throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Console_Refused, datacenter.Name, node, ex.Message),
                    ManualCommand));
            throw;
        }

        WebSocket socket;
        try
        {
            socket = await clients.OpenSessionSocketAsync(datacenter, user, NatureFlux.Shell, TerminalTarget(node, session), ct);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or AuthenticationException or InvalidOperationException)
        {
            logger.LogWarning("Maintenance de {Node} sur {Datacenter} : terminal Proxmox injoignable ({Message})", node, datacenter.Name, ex.Message);
            throw new JobManualActionRequiredException(new JobManualAction(F(Messages.Maintenance_Console_ConnectFailed, node, ex.Message), ManualCommand));
        }

        using (socket)
            return await RunSessionAsync(socket, node, session, context, ct);
    }

    /// <summary>nodes/{noeud}/vncwebsocket?port=…&amp;vncticket=…: the termproxy session, relative to the entry node's API.</summary>
    internal static string TerminalTarget(string node, PveVncProxy session) =>
        $"nodes/{node}/vncwebsocket?port={session.Port.ToString(CultureInfo.InvariantCulture)}&vncticket={Uri.EscapeDataString(session.Ticket)}";

    /// <summary>
    ///     Terminal session: authentication, then reading of the output as it comes (kept in the step), apt confirmation, end
    ///     on "starting shell". Unexpected question, error, prolonged silence or maximum duration: session closed, manual action.
    /// </summary>
    internal Task<string?> RunSessionAsync(WebSocket socket, string node, PveVncProxy session, JobStepContext context, CancellationToken ct)
    {
        var parser = new UpgradeConsoleParser();
        var silence = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.ConsoleSilenceSeconds));
        return TermProxySession.RunAsync(socket, session, parser, new TermProxyScript
        {
            Silence = silence,
            Deadline = time.GetUtcNow() + TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.UpgradeMinutes)),
            SilenceText = () => F(Messages.Maintenance_Console_Silence, node, (int)silence.TotalSeconds),
            TimeoutText = () => F(Messages.Maintenance_Console_Timeout, node, settings.GetInteger(MaintenanceSettings.UpgradeMinutes)),
            AuthRefusedText = answer => F(Messages.Maintenance_Console_AuthRefused, node, answer),
            ConfirmedText = () => F(Messages.Maintenance_Console_Confirmed, node),
            FailedText = reason => F(Messages.Maintenance_Console_Failed, node, reason),
            QuestionText = reason => F(Messages.Maintenance_Console_Question, node, reason),
            // pveupgrade has started a shell: it is exited, the session closes.
            ExitOnSuccess = true,
            LinesRead = ProgressReader(context),
            SucceededText = () => parser.UpToDate ? F(Messages.Maintenance_Console_UpToDate, node)
                : parser.KernelUpdated ? F(Messages.Maintenance_Console_DoneKernel, node)
                : F(Messages.Maintenance_Console_Done, node),
            ClosedText = () => F(Messages.Maintenance_Console_Closed, node),
            Manual = (instruction, output) => new JobManualActionRequiredException(new JobManualAction(instruction, ManualCommand, output, CanSkip: false)),
            // Connection cut (node, network): like a closed session, manual action with the output received.
            ConnectionLost = ex => logger.LogWarning("Maintenance de {Node} : terminal coupé pendant la mise à jour ({Message})", node, ex.Message)
        }, context, time, ct);
    }

    /// <summary>
    ///     Reader of the package progress (<see cref="AptProgressParser" />) to plug into the output of an update already received (Proxmox
    ///     console,
    ///     SSH key: no extra call): the state is broadcast on the step (<see cref="JobStepContext.NodeUpgradeAsync" />) when it changes. Never
    ///     blocks
    ///     or fails the update: a display error is ignored.
    /// </summary>
    public static Func<IReadOnlyList<string>, Task> ProgressReader(JobStepContext context)
    {
        var parser = new AptProgressParser();
        return async lines =>
        {
            try
            {
                var changed = false;
                foreach (var line in lines)
                    changed |= parser.Feed(line);
                if (changed)
                    await context.NodeUpgradeAsync(parser.Snapshot());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Displaying the progress never blocks the update.
            }
        };
    }

    private static string? Tail(IReadOnlyList<string> lines) => lines.Count == 0 ? null : string.Join('\n', lines.TakeLast(TermProxySession.ContextLines));
}
