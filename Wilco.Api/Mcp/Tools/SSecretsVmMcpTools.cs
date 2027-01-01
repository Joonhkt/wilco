using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: VM secrets": cloud-init of a VM (read, saved, image regenerated, generated configuration),
///     team SSH keys, read command proposed by the AI, Docker key installed by the guest agent, latest errors and logs. Each
///     tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />), then the arming as on screen (the VM named) and
///     the same service. A cloud-init password is write-only: never returned ("set" or not), logged or audited; the
///     generated configuration and the logs go through the secret mask.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SSecretsVmMcpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    INewVmService newVms,
    IGuestLockWaiter locks,
    ICloudInitUserDataService userDataFiles,
    IAccessContext access,
    ICloudInitKeyService keys,
    IDatacenterRepository datacenters,
    IAiCommandService ai,
    IGuestCommandService commands,
    IDockerService docker,
    ISettingsService settings,
    ILogsService logs,
    ILogAlertService alerts,
    LoadReportProgressStore progress,
    ILogger<SSecretsVmMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Vm = InfraMcpTools.VmIdHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Limit = "Lines at most (default 100).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ cloud-init of a VM

    [McpServerTool(Name = "get_cloud_init", Title = "Get the cloud-init of a VM", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Cloud-init of a VM: drive, account (password set or not, never read), SSH keys, address of each card, DNS, changes not yet in the image.")]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.GetAsync))]
    public Task<string> GetCloudInitAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, async guest => InfraMcpRules.CloudInit(guest.DisplayName, await guests.GetCloudInitAsync(guest.Datacenter.Id, vmId, ct)), ct);

    [McpServerTool(Name = "get_cloud_init_network", Title = "Free addresses for a cloud-init card", ReadOnly = true, Destructive = false, Idempotent = true,
        OpenWorld = false)]
    [Description("VNet of the bridge of a card and its free addresses, to pick a fixed address for set_cloud_init.")]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.GetNetworkAsync))]
    public Task<string> GetCloudInitNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Bridge or VNet of the card (see get_cloud_init).")] [Required] [MaxLength(64)] string bridge,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, async guest =>
            InfraMcpRules.CloudInitVnet(await newVms.GetCloudInitNetworkAsync(guest.Datacenter.Id, vmId, bridge.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_cloud_init_user_data", Title = "Get the free user-data of a VM", ReadOnly = true, Destructive = false, Idempotent = true,
        OpenWorld = false)]
    [Description("Free user-data file of a VM: file of the application in place, file set by hand, storages that take snippets, size limit. The content is never read.")]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.GetUserDataAsync))]
    public Task<string> GetCloudInitUserDataAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, async guest => InfraMcpRules.CloudInitUserData(await userDataFiles.GetAsync(guest.Datacenter.Id, vmId, ct)), ct);

    [McpServerTool(Name = "get_cloud_init_dump", Title = "Get the generated cloud-init", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Configuration generated by Proxmox (user-data, network-config, meta-data), passwords and other secrets masked.")]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.DumpAsync))]
    public Task<string> GetCloudInitDumpAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, async guest => InfraMcpRules.CloudInitDump(await guests.DumpCloudInitAsync(guest.Datacenter.Id, vmId, ct)), ct);

    [McpServerTool(Name = "set_cloud_init", Title = "Change the cloud-init of a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change the cloud-init of a VM; what is left out is kept. Then regenerate the image (default), reboot if asked. The account, the " +
                 "password, the keys and the free user-data also need the command right." + Arming)]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.SetAsync))]
    public Task<string> SetCloudInitAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Account.")] [MaxLength(64)] string? user = null,
        [Description("New password, typed by the user; empty removes it. Never logged, never returned.")] [MaxLength(256)] string? password = null,
        [Description("Full list of public SSH keys (OpenSSH lines). Omit to keep them.")] [MaxLength(50)] string[]? keys = null,
        [Description("Cards to change: net0=dhcp, net0=none or net0=10.0.0.5/24@10.0.0.1.")] [MaxLength(32)] string[]? nics = null,
        [Description("DNS servers, space separated.")] [MaxLength(255)] string? dns = null,
        [Description("Search domain.")] [MaxLength(255)] string? searchDomain = null,
        [Description("Upgrade the packages at first boot.")] bool? upgrade = null,
        [Description("Regenerate the image now (default true).")] bool regenerate = true,
        [Description("Reboot the VM after (if running).")] bool reboot = false,
        [Description("Free user-data (#cloud-config), run as root at boot; empty removes the file of the application.")] [MaxLength(65536)] string? userData = null,
        [Description("Storage (snippets) of the free user-data; omit for the one in use.")] [MaxLength(64)] string? userDataStorage = null,
        CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, true, async guest =>
        {
            var dc = guest.Datacenter.Id;
            var current = await guests.GetCloudInitAsync(dc, vmId, ct);
            var (request, error) = InfraMcpRules.CloudInitUpdate(current, user, password, keys, nics, dns, searchDomain, upgrade, regenerate, reboot, userData,
                userDataStorage);
            if (request is null)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, error!);
            // What lets somebody into the VM additionally requires "VM command" on it and the "commands" right of the key, like the action.
            if ((userData is not null || CloudInitRules.ChangesAccess(current, request)) && gate.GuestCommandRefusal(access, guest) is { } refusal)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status403Forbidden, refusal.Message);
            await newVms.EnsureCloudInitIpsFreeAsync(dc, vmId, request, ct);
            var me = gate.User;
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.GuestCloudInit, vmId)], async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SSecretsVm_CloudInitOf, guest.DisplayName), await locks.RunAsync(dc, vmId, me, AuditActions.CloudInit,
                    async token =>
                    {
                        var kept = await userDataFiles.ApplyAsync(dc, vmId, request, me, token);
                        var result = await guests.SetCloudInitAsync(dc, vmId, request, me, token);
                        return kept is null ? result : result with { Warning = kept };
                    }, false, ct)), ct);
        }, ct);

    [McpServerTool(Name = "regenerate_cloud_init", Title = "Regenerate the cloud-init image", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Regenerate the cloud-init image of a VM: the saved changes enter it (they apply at next boot)." + Arming)]
    [McpMirror(typeof(CloudInitController), nameof(CloudInitController.RegenerateAsync))]
    public Task<string> RegenerateCloudInitAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, true, guest =>
        {
            var me = gate.User;
            return gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.GuestCloudInitRegen, vmId)], async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SSecretsVm_CloudInitOf, guest.DisplayName), await locks.RunAsync(guest.Datacenter.Id, vmId, me,
                    AuditActions.CloudInit, token => guests.RegenerateCloudInitAsync(guest.Datacenter.Id, vmId, me, token), false, ct)), ct);
        }, ct);

    // ------------------------------------------------------------------ team keys

    [McpServerTool(Name = "list_cloud_init_keys", Title = "List the team SSH keys", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Public SSH keys of the team offered in the cloud-init window: number, name, type, fingerprint, ticked by default or not.")]
    [McpMirror(typeof(CloudInitKeysController), nameof(CloudInitKeysController.GetAllAsync))]
    public Task<string> ListCloudInitKeysAsync([Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            return InfraMcpRules.CloudInitTeamKeys(await keys.GetAllAsync(ct), InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "add_cloud_init_key", Title = "Add a team SSH key", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a public SSH key of the team (one OpenSSH line), offered in the cloud-init window. A private key is refused. Ticked by default needs arming." + Arming)]
    [McpMirror(typeof(CloudInitKeysController), nameof(CloudInitKeysController.AddAsync))]
    public Task<string> AddCloudInitKeyAsync([Description("Public key, one OpenSSH line (type, key, name).")] [Required] [MaxLength(16384)] string line,
        [Description("Ticked by default in the window (default true).")] bool isDefault = true, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            async Task<string> Add()
            {
                var key = await keys.AddAsync(new CloudInitTeamKeyRequest { Line = line.Trim(), Default = isDefault }, gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_SSecretsVm_TeamKeyOf, key.Name), InfraMcpRules.CloudInitTeamKeys([key], 1));
            }

            // Ticked by default, it enters every new VM: a person agrees first. An unreadable line is refused by the service.
            return isDefault && CloudInitRules.ParseKey(line) is { } read
                ? await SensitiveMcpSteps.ArmedOnProductionAsync(gate, datacenters, TokenArmingRules.TeamKeyDefault, TeamKeyName(true, read.Name, read.Fingerprint), Add, ct)
                : await Add();
        });

    [McpServerTool(Name = "set_cloud_init_key_default", Title = "Tick a team key by default", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Tick a team SSH key by default in the cloud-init window, or not." + Arming)]
    [McpMirror(typeof(CloudInitKeysController), nameof(CloudInitKeysController.SetDefaultAsync))]
    public Task<string> SetCloudInitKeyDefaultAsync([Description("Key number (see list_cloud_init_keys).")] [Range(1, long.MaxValue)] long id,
        [Description("Ticked by default.")] bool value, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var current = (await keys.GetAllAsync(ct)).FirstOrDefault(k => k.Id == id)
                          ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Mcp_SSecretsVm_KeyUnknown);
            return await SensitiveMcpSteps.ArmedOnProductionAsync(gate, datacenters, TokenArmingRules.TeamKeyDefault, TeamKeyName(value, current.Name, current.Fingerprint),
                () => Audited(async () =>
                {
                    var key = await keys.SetDefaultAsync(id, value, gate.User, ct);
                    return InfraMcpRules.Done(F(Messages.Mcp_SSecretsVm_TeamKeyOf, key.Name), InfraMcpRules.CloudInitTeamKeys([key], 1));
                }), ct);
        });

    [McpServerTool(Name = "delete_cloud_init_key", Title = "Delete a team SSH key", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a team SSH key (VMs keep it until their cloud-init changes). Ask the user to type the key name as confirmName." + Arming)]
    [McpMirror(typeof(CloudInitKeysController), nameof(CloudInitKeysController.DeleteAsync))]
    public Task<string> DeleteCloudInitKeyAsync([Description("Key number (see list_cloud_init_keys).")] [Range(1, long.MaxValue)] long id,
        [Description("The key name, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(255)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var key = (await keys.GetAllAsync(ct)).FirstOrDefault(k => k.Id == id)
                      ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Mcp_SSecretsVm_KeyUnknown);
            if (!InfraMcpRules.ConfirmsObject(confirmName, key.Name))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            Task<string> Delete() => Audited(async () =>
            {
                await keys.DeleteAsync(id, gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_SSecretsVm_TeamKeyOf, key.Name));
            }, nameof(DeleteCloudInitKeyAsync));

            return key.Default
                ? await SensitiveMcpSteps.ArmedOnProductionAsync(gate, datacenters, TokenArmingRules.TeamKeyDefault, TeamKeyName(false, key.Name, key.Fingerprint), Delete, ct)
                : await Delete();
        });

    /// <summary>Team key named in the approval, with what is asked: "+" ticked by default, "-" no longer.</summary>
    private static string TeamKeyName(bool ticked, string name, string fingerprint) => $"{(ticked ? "+" : "-")} {name} {fingerprint}";

    // ------------------------------------------------------------------ commands in the VM

    [McpServerTool(Name = "run_ai_command", Title = "Run a read command proposed by the AI", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a read-only command the AI proposed in a conversation about this VM (strict allow list, checked again on the node). Output has " +
                 "secrets masked, 64 KB at most." + Arming)]
    [McpMirror(typeof(AiCommandController), nameof(AiCommandController.RunAsync))]
    public Task<string> RunAiCommandAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Number of the AI conversation about this VM.")] [Range(1, long.MaxValue)] long conversationId,
        [Description("The command as proposed, unchanged.")] [Required] [MaxLength(4096)] string command, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, true, guest => gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.GuestAiCommand, vmId)], async () =>
            InfraMcpRules.AiCommandRun(await Audited(() => ai.RunAsync(guest.Datacenter.Id, vmId,
                new AiCommandRequest { ConversationId = conversationId, Command = command }, gate.User, ct))), ct), ct);

    [McpServerTool(Name = "get_guest_command_limits", Title = "Limits of a command in a VM", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Limits applied to a command in a VM, from the settings: command length, duration, output size.")]
    [McpMirror(typeof(GuestCommandController), nameof(GuestCommandController.Limits))]
    public Task<string> GetGuestCommandLimitsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, _ => Task.FromResult(InfraMcpRules.GuestCommandLimits(new GuestCommandLimitsDto
        {
            MaxCommandBytes = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxCommandBytes), 1, GuestCommandRules.MaxCommandBytes),
            MaxSeconds = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxSeconds), 1, GuestCommandRules.MaxSeconds),
            MaxOutputBytes = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes)
        })), ct);

    [McpServerTool(Name = "probe_guest_command_docker_key", Title = "Can the Docker key go through the agent", ReadOnly = true, Destructive = false, Idempotent = true,
        OpenWorld = false)]
    [Description("Can install_guest_command_docker_key work on this VM: agent answers, Linux, node SSH key, address (if given) of this VM; else the reason.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ProbeAgentAsync))]
    public Task<string> ProbeGuestCommandDockerKeyAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("IP address planned for the Docker connection (optional).")] [MaxLength(255)] string? address = null, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, false, async guest => InfraMcpRules.DockerAgentProbe(await docker.ProbeAgentAsync(guest.Datacenter.Id, vmId, address, ct)), ct);

    [McpServerTool(Name = "install_guest_command_docker_key", Title = "Install the Docker key through the agent", Destructive = false, Idempotent = false,
        OpenWorld = false)]
    [Description("Install the Docker key by the QEMU agent, as root in the VM (account created if missing), at the host's level; " +
                 "read_write only on purpose." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.InstallKeyByAgentAsync))]
    public Task<string> InstallGuestCommandDockerKeyAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Linux account that runs Docker in the VM.")] [Required] [MaxLength(32)] string user,
        [Description("read or read_write; omitted: the host's current level.")] [AllowedValues(null, "read", "read_write")] string? level = null,
        [Description("Stacks folder for read-only (omitted: the host's one).")] [MaxLength(255)] string? stacksDir = null, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, true, guest => gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.GuestDockerKey, vmId)], async () =>
            InfraMcpRules.DockerKeyInstalled(guest.DisplayName, await Audited(() => docker.InstallKeyByAgentAsync(guest.Datacenter.Id, vmId,
                new DockerAgentKeyRequest
                {
                    User = user.Trim(), StacksDir = stacksDir?.Trim() ?? "",
                    Step = level switch { "read" => DockerAccessStep.Read, "read_write" => DockerAccessStep.ReadWrite, _ => null }
                }, gate.User, ct))), ct), ct);

    [McpServerTool(Name = "get_guest_errors", Title = "Last errors of a VM journal", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Last errors of the journal of a VM or container (journalctl -p err, or Get-WinEvent on Windows), run in the guest, audited like a " +
                 "command; secrets masked." + Arming)]
    [McpMirror(typeof(GuestErrorsController), nameof(GuestErrorsController.ReadAsync))]
    public Task<string> GetGuestErrorsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        // Read run in the VM with the SSH key: armed and at the "strict" rate limit, like the action.
        OnGuestAsync(datacenter, vmId, true, guest => gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.GuestErrors, vmId)], async () =>
            InfraMcpCommands.Answer(await Audited(() => commands.ReadErrorsAsync(guest.Datacenter.Id, vmId, gate.User, ct))), ct), ct);

    // ------------------------------------------------------------------ journaux

    [McpServerTool(Name = "get_logs", Title = "Read the logs", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read the logs of nodes, VMs and containers of your scope over a period: newest lines first, unreadable sources with the reason; secrets masked.")]
    [McpMirror(typeof(LogsController), nameof(LogsController.ReadAsync))]
    public Task<string> GetLogsAsync([Description("Hours back from now (ignored with from).")] [Range(1, 24 * 31)] int hours = 1,
        [Description("Source ids (as in each line read); omit for all.")] [MaxLength(200)] string[]? sources = null,
        [Description("Levels: Error, Warning, Info; omit for all.")] [MaxLength(3)] string[]? levels = null,
        [Description("Text searched in the messages.")] [MaxLength(200)] string? search = null,
        [Description("Start, ISO date-time.")] DateTimeOffset? from = null,
        [Description("End, ISO date-time.")] DateTimeOffset? to = null,
        [Description("Nodes only.")] bool nodesOnly = false,
        [Description("Read id to follow with get_logs_progress.")] [MaxLength(64)] string? readId = null,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            var wanted = new List<LogLineLevel>();
            foreach (var level in levels ?? [])
                wanted.Add(Enum.TryParse<LogLineLevel>(level, true, out var parsed)
                    ? parsed
                    : throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, string.Format(C, Messages.Mcp_SSecretsVm_BadLevel, level)));
            var read = await logs.ReadAsync(new LogsQuery
            {
                Sources = sources ?? [], Levels = wanted, Hours = hours, Search = TextRules.NullIfBlank(search), From = from, To = to, NodesOnly = nodesOnly,
                ReadId = TextRules.NullIfBlank(readId)
            }, gate.User, ct);
            return InfraMcpRules.Logs(read, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "get_logs_progress", Title = "Progress of a log read", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Steps of the log read started with this readId (connection, each source, analysis); unknown when it is over or never started.")]
    [McpMirror(typeof(LogsController), nameof(LogsController.GetProgress))]
    public Task<string> GetLogsProgressAsync([Description("Read id given to get_logs.")] [Required] [MaxLength(64)] string readId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            return InfraMcpRules.LogsProgress(progress.Snapshot(readId.Trim()));
        });

    [McpServerTool(Name = "get_logs_context", Title = "Context of a log line", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Twenty lines before and after a log line, from the same source; secrets masked.")]
    [McpMirror(typeof(LogsController), nameof(LogsController.ContextAsync))]
    public Task<string> GetLogsContextAsync([Description("Source id of the line.")] [Required] [MaxLength(200)] string source,
        [Description("Time of the line, ISO date-time.")] DateTimeOffset at,
        [Description("Message of the line.")] [Required] [MaxLength(4096)] string message,
        [Description("Hours of the read the line comes from.")] [Range(1, 24 * 31)] int hours = 1,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            var lines = await logs.ContextAsync(new LogContextRequest { SourceId = source.Trim(), At = at, Message = message, Hours = hours }, gate.User, ct);
            return InfraMcpRules.LogLines(lines, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "get_logs_alerts", Title = "List the log alerts", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Pattern alerts of the logs: number, pattern, threshold, severity, enabled, recent firings.")]
    [McpMirror(typeof(LogsController), nameof(LogsController.AlertsAsync))]
    public Task<string> GetLogsAlertsAsync([Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), false, ct);
            return InfraMcpRules.LogAlerts(await alerts.ListAsync(ct), InfraMcpRules.Limit(limit));
        });

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Checks of the mirrored action on the VM (roles, function and scope, key limit, rate limit of a write; refusals audited), VM re-read
    ///     (404 outside the scope), then the tool.
    /// </summary>
    private Task<string> OnGuestAsync(string datacenter, int vmId, bool writes, Func<GuestContext, Task<string>> act, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = Tool(method);
            var dc = await gate.DatacenterAsync(datacenter, ct, writes ? tool : null);
            await gate.CheckAsync(Mirror(method), new McpTarget(dc.Id, vmId), tool, writes, ct);
            return await act(await gate.GuestAsync(dc.Id, vmId, ct));
        });

    /// <summary>Refusal of the service (right, unknown object): traced under "MCP outil"; a locked VM is left to the arming.</summary>
    private async Task<T> Audited<T>(Func<Task<T>> act, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(Tool(method), ex.StatusCode, ex.Message);
        }
    }

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
