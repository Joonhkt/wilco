using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Free-form command in a VM or a container through the MCP server: the most dangerous tool, tightly framed. Checks of the mirrored
///     action (Infra admin, "VM console" on the VM, token with the "commands" right explicitly ticked), arming, then the service (limits
///     from the settings, audit of the command and of its output).
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class InfraMcpCommands(InfraMcpGate gate, IGuestCommandService commands, IDockerService docker, ISettingsService settings,
    ILogger<InfraMcpCommands> logger)
{
    [McpServerTool(Name = "run_guest_command", Title = "Run a command in a VM or LXC container", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Run a shell command as root in a running VM (guest agent) or container, never on a node. Limits from the settings; audited with its output, secrets not masked. Needs the 'commands' right." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(GuestCommandController), nameof(GuestCommandController.RunAsync))]
    public Task<string> RunGuestCommandAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("The command, run as is by the shell of the VM or container.")] [Required] [MaxLength(GuestCommandRules.MaxCommandBytes)] string command,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            RefuseUnderPasskey();
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            await RefuseInvalidAsync(command);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.Command, vmId, Content: command)], async () =>
                Answer(await commands.RunAsync(dc.Id, vmId, new GuestCommandRequest { Command = command }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "run_docker_command", Title = "Run a command in a Docker container", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Run a shell command in a running Docker container of a Docker host (docker exec over SSH). Same limits and audit as run_guest_command; secrets not masked. Needs the 'commands' right." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(DockerCommandController), nameof(DockerCommandController.ExecAsync))]
    public Task<string> RunDockerCommandAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the Docker host (the VM or LXC that runs Docker).")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Container name, as in docker ps.")] [Required] [MaxLength(128)] string container,
        [Description("The command, run as is by sh -c in the container.")] [Required] [MaxLength(GuestCommandRules.MaxCommandBytes)] string command,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            RefuseUnderPasskey();
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            await RefuseInvalidAsync(command, container.Trim());
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.Command, vmId, container.Trim(), Content: command)], async () =>
                Answer(await docker.ExecAsync(dc.Id, vmId, container.Trim(), command, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "docker_logs", Title = "Read the logs of a Docker container", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Last lines of the logs of a Docker container (docker logs --tail, 2>&1). Logs can hold secrets: audited, needs the 'commands' right. Output size from the settings.")]
    [McpMirror(typeof(DockerCommandController), nameof(DockerCommandController.LogsAsync))]
    public Task<string> DockerLogsAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the Docker host (the VM or LXC that runs Docker).")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Container name, as in docker ps.")] [Required] [MaxLength(128)] string container,
        [Description("Number of last lines; omit for the setting 'lines of logs' (at most ten times it).")] [Range(1, 100000)] int? lines = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            return await docker.LogsAsync(dc.Id, vmId, container.Trim(), lines, gate.User, ct);
        });

    /// <summary>
    ///     Under "Production arming by passkey", every free-form command (VM, container, Docker) is signed in the UI: never
    ///     by an automation; same refusal for all.
    /// </summary>
    private void RefuseUnderPasskey()
    {
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
            throw ApiException.Forbidden(Messages.Mcp_Command_SignInUi);
    }

    /// <summary>Command or container name that the service would refuse: said before asking for an approval, nobody approves what cannot run.</summary>
    private async Task RefuseInvalidAsync(string command, string? container = null, [CallerMemberName] string method = "")
    {
        var name = container is null ? null : DockerValidator.Name(DockerTargetKind.Container, container);
        if ((name ?? GuestCommandRules.Problem(command, settings.GetInteger(GuestCommandSettings.MaxCommandBytes))) is { } problem)
            throw await gate.RefusedAsync(Tool(method), StatusCodes.Status400BadRequest, problem);
    }

    /// <summary>Tool response: exit code, duration, truncation, timeout, then the output.</summary>
    internal static string Answer(GuestCommandResultDto result) =>
        F(Messages.Mcp_Command_Result, result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?",
            result.Seconds.ToString(CultureInfo.InvariantCulture),
            (result.TimedOut ? Messages.Mcp_Command_TimedOut : "") + (result.Truncated ? Messages.GuestCommand_Truncated : ""), result.Output);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
