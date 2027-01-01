using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: storage, jobs": silent PBS (power on through the card, restart the service, declare the card),
///     interrupt a job, stop a Proxmox task. Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />),
///     its rate limit and its audited refusals, then the arming as on screen (PBS or datacenter named in the request), and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrStockageJobsMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IPbsServerRepository servers,
    IPbsMuteService mute,
    IJobRunner jobs,
    IInfraScope scope,
    IAuditService audit,
    ITaskQueryService tasks,
    IArmingService arming,
    IEndpointResolver endpoints,
    ILogger<EcrStockageJobsMcpTools> logger)
{
    private const string PbsHelp = "PBS server id or name (see list_pbs).";
    private const int Shown = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ PBS muet

    [McpServerTool(Name = "power_pbs_mute_on", Title = "Power on a silent PBS", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Power on a PBS server that is off through its management card (Health > silent PBS, Power on). Refused without a card or when it is not off." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(PbsMuteController), nameof(PbsMuteController.PowerOnAsync))]
    public Task<string> PowerPbsMuteOnAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        PbsGestureAsync(id, TokenArmingRules.PbsMutePowerOn, async server =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrStockageJobs_PbsPowerOn, server.Name),
                InfraMcpRules.Describe(await mute.PowerOnAsync(server.Id, gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "restart_pbs_mute_service", Title = "Restart the PBS service", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Restart proxmox-backup and proxmox-backup-proxy on a PBS server through the maintenance SSH key (Health > silent PBS)." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(PbsMuteController), nameof(PbsMuteController.RestartServiceAsync))]
    public Task<string> RestartPbsMuteServiceAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        PbsGestureAsync(id, TokenArmingRules.PbsMuteRestart, async server =>
        {
            await mute.RestartServiceAsync(server.Id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrStockageJobs_PbsRestart, server.Name));
        }, ct);

    [McpServerTool(Name = "save_pbs_mute_card", Title = "Declare the management card of a PBS", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Declare the management card (iDRAC, iLO, Redfish, IPMI) of a PBS server: address, account, password. Password kept when omitted. " +
                 "Never logged, never returned.")]
    [McpMirror(typeof(PbsMuteController), nameof(PbsMuteController.SaveCardAsync))]
    public Task<string> SavePbsMuteCardAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Card kind.")] [Required] [AllowedValues(nameof(ManagementCardKind.Idrac), nameof(ManagementCardKind.Ilo), nameof(ManagementCardKind.Redfish),
            nameof(ManagementCardKind.Ipmi))] string kind,
        [Description("Card address (host name or IP, optional :port).")] [Required] [MaxLength(255)] string address,
        [Description("Card account.")] [Required] [MaxLength(128)] string username,
        [Description("Card password. Omit to keep the saved one. Never logged, never returned.")] [MaxLength(256)] string? password = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await PbsAsync(id, ct);
            var saved = await RefusedAsAuditedAsync(() => mute.SaveCardAsync(server.Id, new ManagementCardRequest
            {
                Kind = Enum.Parse<ManagementCardKind>(kind), Address = address.Trim(), Username = username.Trim(), Password = password
            }, gate.User, ct));
            return InfraMcpRules.Done(F(Messages.Mcp_EcrStockageJobs_PbsCard, server.Name), InfraMcpRules.Describe(saved, Shown));
        });

    // ------------------------------------------------------------------ jobs and tasks

    [McpServerTool(Name = "cancel_job", Title = "Stop a job", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Stop a job of the app (see list_jobs): no new step starts, running steps finish. Allowed with the Stop function on its whole datacenter, " +
                 "or to the person who started it." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(JobsController), nameof(JobsController.CancelAsync))]
    public Task<string> CancelJobAsync([Description("Job id (see list_jobs or get_job).")] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            // Like the API, except that an unknown job is refused with a trace (the API answers "false"): every refused MCP action is seen in the audit.
            var job = jobs.Get(id.Trim()) ?? await jobs.GetAsync(id.Trim(), ct)
                      ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Jobs_NotFound);
            try
            {
                scope.EnsureJob(Capabilities.TasksStop, job);
            }
            catch (ApiException ex)
            {
                await audit.LogAsync(gate.User, AuditActions.AccessDenied, AuditEntityTypes.Job, job.Id,
                    new AuditContext { EntityName = job.Title, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_JobStopRefused), ex.Message) });
                throw;
            }

            async Task<string> Stop() => await jobs.CancelAsync(job.Id, gate.User)
                ? F(Messages.Mcp_EcrStockageJobs_JobCancel, job.Title)
                : F(Messages.Mcp_EcrStockageJobs_JobOver, job.Title);

            // Like the API: a finished job, or one of the key that still carries its arming, does not ask anything.
            if (job.IsFinished || await endpoints.FindAsync(job.DatacenterId, ct) is not { } record || arming.JobArmedUntil(job.Id, gate.User.ArmingId, record) is not null)
                return await Stop();
            return await gate.RunArmedAsync([
                new McpGesture(record, TokenArmingRules.JobCancel, null, InfraMcpRules.ArmingName($"{job.Title} {job.Id}"),
                    Kind: record.Kind == EndpointKind.Pbs ? TokenArmingTarget.Pbs : TokenArmingTarget.Datacenter)
            ], Stop, ct);
        });

    [McpServerTool(Name = "stop_task", Title = "Stop a Proxmox task", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Stop a running Proxmox task (UPID from list_tasks or get_task_tracked), like Stop in the Tasks list. Refused when it is already over." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(TasksController), nameof(TasksController.StopAsync))]
    public Task<string> StopTaskAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Task UPID (UPID:node:...).")] [Required] [MaxLength(TokenArmingRules.MaxObjectName)] string upid, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var task = upid.Trim();
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.TaskStop, null, TokenArmingRules.ObjectName(task))], () =>
                RefusedAsAuditedAsync(async () =>
                    InfraMcpRules.Operation(F(Messages.Mcp_EcrStockageJobs_Task, task), await tasks.StopAsync(dc.Id, task, gate.User, ct))), ct);
        });

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Action on a PBS server: checks of the mirrored action (rights, function, rate limit, refusals audited), server re-read (unknown: refusal
    ///     traced), then the arming of the PBS as on screen (server named in the request, or the link to click) and the screen's service.
    /// </summary>
    private Task<string> PbsGestureAsync(string id, string gesture, Func<DatacenterRecord, Task<string>> act, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await PbsAsync(id, ct, method);
            return await gate.RunArmedAsync([new McpGesture(server, gesture, null, TokenArmingRules.ObjectName(server.Name), Kind: TokenArmingTarget.Pbs)],
                () => RefusedAsAuditedAsync(() => act(server), method), ct);
        });

    /// <summary>Checks of the mirrored action, then the PBS server by its identifier or its name; unknown: refusal traced (404).</summary>
    private async Task<DatacenterRecord> PbsAsync(string id, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var tool = McpMirrors.ToolName(GetType(), method);
        await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
        var wanted = id.Trim();
        return await servers.GetAsync(wanted, ct) is { Kind: EndpointKind.Pbs } byId
            ? byId
            : (await servers.GetAllAsync(ct)).FirstOrDefault(s => s.Kind == EndpointKind.Pbs && string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase))
              ?? throw await gate.RefusedAsync(tool, StatusCodes.Status404NotFound, F(Messages.Error_Pbs_NotFound, wanted));
    }

    /// <summary>
    ///     Refusal of the service (right, unknown object): traced under "MCP outil" like the refusals of the check, then returned to the agent; a locked
    ///     datacenter is left to the arming (<see cref="InfraMcpGate.RunArmedAsync{T}" /> makes the request for it).
    /// </summary>
    private async Task<T> RefusedAsAuditedAsync<T>(Func<Task<T>> act, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(McpMirrors.ToolName(GetType(), method), ex.StatusCode, ex.Message);
        }
    }

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
