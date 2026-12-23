using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp;

/// <summary>
///     Application templates through the MCP server: list them and run one on a VM, nothing else (no creating, modifying, or reading a
///     line, a file or a secret). "Applications" right of the key explicitly ticked, arming per template (action named by its key); under
///     "Production arming by passkey", refused: the job is signed in the UI.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.InstallApp)]
internal sealed class InfraMcpApps(InfraMcpGate gate, IAppTemplateService templates, IJobRunner jobs, ISettingsService settings, TimeProvider time,
    ILogger<InfraMcpApps> logger)
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    [McpServerTool(Name = "list_app_templates", Title = "List the app templates", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("App templates the key may install: key, name, source kind, parameters, secrets by name; never their command lines. Needs the 'apps' right.")]
    [McpMirror(typeof(AppTemplatesController), nameof(AppTemplatesController.LaunchableAsync))]
    public Task<string> ListAppTemplatesAsync(CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            var list = await templates.LaunchableAsync(gate.User, ct);
            return list.Count == 0 ? Messages.Mcp_Apps_None : JsonSerializer.Serialize(list, _Json);
        });

    [McpServerTool(Name = "install_app_template", Title = "Install an app in a VM from a template", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Install an app in a running Linux VM from a template: job Checks, Source, Install, Cleanup by the guest agent. Needs the 'apps' right." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(AppTemplatesController), nameof(AppTemplatesController.InstallAsync))]
    public Task<string> InstallAppTemplateAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Template key, as in list_app_templates.")] [Required] [MaxLength(40)] string template,
        [Description("Parameter values by name (defaults otherwise), e.g. {\"version\": \"2.4.1\"}.")] Dictionary<string, string>? parameters = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
                throw ApiException.Forbidden(Messages.Mcp_Apps_SignInUi);
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            var key = template.Trim();
            var job = await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.AppInstall, vmId, key)], () =>
                templates.InstallAsync(dc.Id, vmId, new AppInstallRequest { DatacenterId = dc.Id, VmId = vmId, Template = key, Parameters = parameters }, gate.User, ct), ct);
            var cap = settings.GetInteger(ApiTokenSettings.McpWaitSeconds);
            JobDto? last = job;
            await McpWait.UntilDoneAsync(async () =>
            {
                last = await jobs.GetAsync(job.Id, ct) ?? last;
                return last.State is JobState.Running or JobState.Pending;
            }, time, TimeSpan.FromSeconds(cap), TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ApiTokenSettings.McpPollSeconds))), ct);
            return Answer(last);
        });

    /// <summary>Response: number, state, then one line per step (state, message); the output is read with get_job.</summary>
    private static string Answer(JobDto job)
    {
        var text = new StringBuilder();
        text.Append(job.OperationNumber ?? job.Id).Append(" · ").Append(job.Title).Append(" · ").Append(job.State).AppendLine();
        foreach (var step in job.Steps)
            text.Append("- ").Append(step.Label).Append(" : ").Append(step.State).Append(step.Message is { Length: > 0 } m ? " — " + m : "").AppendLine();
        return text.ToString();
    }

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
