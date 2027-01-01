using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: Docker": wilco's Docker key, connection of a host (save, try, install the key,
///     test, forget), bulk actions and changes of stacks or containers, new stack, files, apply, roll back, clean up,
///     copy. Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />: roles, function on the host VM
///     — a Docker host is its VM, member of its object groups —, key limit, rate limit, refusals audited), then the arming as on screen
///     (the service re-reads the datacenter's arming; the action and the stack or containers are named in the request), and calls the same
///     service. Saving, trying or testing a connection, the key and a compose read at an address do not arm, as on screen;
///     forgetting the connection of a production asks a person first.
///     Logs and terminal remain closed to a token (WebSocket relay, [NotByToken]): no tool.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SDockerMcpTools(InfraMcpGate gate, IDockerService docker, ILogger<SDockerMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Vm = "VMID of the Docker host (the VM or LXC that runs Docker).";
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "typed by the user to confirm (never filled in by you).";
    private const string Stack = "Stack name.";
    private const string EnvHelp = ".env content; omit to keep the current one. Never logged, never returned.";
    private const string Bulk = "Container names, as in docker ps (at most 100).";
    private const string PreviewHelp = "previewId of the preview just shown, once the user agreed; omit to get the preview.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ key and connection (no arming, as on screen)

    [McpServerTool(Name = "key_docker", Title = "Create the Docker key of the application", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Create (once) the SSH key the application uses for Docker hosts and return its public key and fingerprint, to add to authorized_keys of a host. Never the private key.")]
    [McpMirror(typeof(DockerController), nameof(DockerController.KeyAsync))]
    public Task<string> KeyDockerAsync(CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var key = await docker.EnsureKeyAsync(gate.User, ct);
            return string.Format(C, Messages.Mcp_SDocker_Key, key.PublicKey, key.KeyFingerprint);
        });

    [McpServerTool(Name = "save_docker_host", Title = "Connect a Docker host", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Connect a VM as Docker host (or change its connection) by SSH with the key of the application, then try it, like Connect on the Docker page. The address must be one of the VM. Access level kept.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.SaveAsync))]
    public Task<string> SaveDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("IP address of the VM.")] [Required] [MaxLength(255)] string address,
        [Description("SSH user.")] [Required] [MaxLength(64)] string user,
        [Description("SSH port (default 22).")] [Range(1, 65535)] int port = 22,
        [Description("Stacks folder (default /opt/stacks).")] [MaxLength(255)] string stacksDir = "/opt/stacks",
        [Description("Host key fingerprint seen by try_docker_host.")] [MaxLength(128)] string? hostKey = null, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, null, null, async dc =>
            InfraMcpRules.LectGeneric(await docker.SaveHostAsync(dc.Id, vmId, HostRequest(address, user, port, stacksDir, hostKey), gate.User, ct),
                InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "try_docker_host", Title = "Try a Docker connection", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Try a Docker connection before saving it (docker version, stacks, host key fingerprint); nothing is kept.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.TryAsync))]
    public Task<string> TryDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("IP address of the VM.")] [Required] [MaxLength(255)] string address,
        [Description("SSH user.")] [Required] [MaxLength(64)] string user,
        [Description("SSH port (default 22).")] [Range(1, 65535)] int port = 22,
        [Description("Stacks folder (default /opt/stacks).")] [MaxLength(255)] string stacksDir = "/opt/stacks", CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, null, null, async dc =>
            InfraMcpRules.Describe(await docker.TryHostAsync(dc.Id, vmId, HostRequest(address, user, port, stacksDir, null), gate.User, ct),
                InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "test_docker_host", Title = "Test a Docker connection", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Test the saved Docker connection of a VM (docker version); keeps the host key the first time.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.TestAsync))]
    public Task<string> TestDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, null, null, async dc =>
            InfraMcpRules.LectGeneric(await docker.TestHostAsync(dc.Id, vmId, gate.User, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "forget_docker_host", Title = "Forget a Docker host", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Forget the Docker connection of a VM and its host key (nothing changes on the VM). Ask the user to type the VM name and pass it as confirmName." +
                 Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ForgetAsync))]
    public Task<string> ForgetDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("The VM name or VMID, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerForget, null, async dc =>
        {
            var host = await docker.ForgetHostAsync(dc.Id, vmId, gate.User, ct);
            return InfraMcpRules.Done(string.Format(C, Messages.Mcp_SDocker_Forgotten, host.VmName));
        }, ct, before: dc => ConfirmVmAsync(dc, vmId, confirmName, ct));

    // ------------------------------------------------------------------ actions (job, armement)

    [McpServerTool(Name = "bulk_docker_host_power", Title = "Start or stop several containers", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Start, stop, restart, kill or force-restart containers of one host in one job. First call: their state and a previewId; call again with it." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.BulkPowerAsync))]
    public Task<string> BulkDockerHostPowerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Start, Stop, Restart, Kill or ForceRestart.")] [Required]
        [AllowedValues(nameof(DockerAction.Start), nameof(DockerAction.Stop), nameof(DockerAction.Restart), nameof(DockerAction.Kill), nameof(DockerAction.ForceRestart))]
        string action,
        [Description(Bulk)] [Required] [MaxLength(TokenArmingRules.MaxObjects)] string[] containers,
        [Description(PreviewHelp)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        BulkAsync(datacenter, vmId, Enum.Parse<DockerAction>(action), containers, previewId, null, TokenArmingRules.DockerBulkPower, true, ct);

    [McpServerTool(Name = "change_docker_host", Title = "Update or remove a stack or container", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Update (pull then up -d) or remove (down, rm -f) one stack or container of a host, in a job. To remove, ask the user to type its name as confirmName." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ChangeAsync))]
    public Task<string> ChangeDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Stack or Container.")] [Required] [AllowedValues(nameof(DockerTargetKind.Stack), nameof(DockerTargetKind.Container))] string kind,
        [Description("Stack or container name.")] [Required] [MaxLength(128)] string name,
        [Description("Update or Remove.")] [Required] [AllowedValues(nameof(DockerAction.Update), nameof(DockerAction.Remove))] string action,
        [Description("Remove only: the name, " + Typed)] [MaxLength(128)] string? confirmName = null,
        [Description("Remove a stack without containers: true deletes its whole folder with the data kept in it. Tell the user first.")] bool? withFolder = null,
        CancellationToken ct = default)
    {
        var (target, wanted) = (Enum.Parse<DockerTargetKind>(kind), Enum.Parse<DockerAction>(action));
        var folder = target == DockerTargetKind.Stack && wanted == DockerAction.Remove && withFolder == true;
        return OnHostAsync(datacenter, vmId, wanted == DockerAction.Remove ? TokenArmingRules.DockerRemove : TokenArmingRules.DockerUpdate,
            InfraMcpRules.DockerArmingName(target, name, folder), async dc => InfraMcpRules.EcrJob(name.Trim(), await docker.RunAsync(dc.Id, vmId,
                new DockerActionRequest { Kind = target, Name = name.Trim(), Action = wanted, Confirm = confirmName?.Trim(), WithFolder = folder }, false, false, gate.User, ct)), ct,
            before: wanted == DockerAction.Remove ? _ => Confirm(confirmName, name.Trim(), nameof(ChangeDockerHostAsync)) : null);
    }

    [McpServerTool(Name = "bulk_docker_host_change", Title = "Update or remove several containers", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Update or remove containers of one host in one job. First call: their state and a previewId; call again with it. Remove: the user types their number." +
                 Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.BulkChangeAsync))]
    public Task<string> BulkDockerHostChangeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Update or Remove.")] [Required] [AllowedValues(nameof(DockerAction.Update), nameof(DockerAction.Remove))] string action,
        [Description(Bulk)] [Required] [MaxLength(TokenArmingRules.MaxObjects)] string[] containers,
        [Description(PreviewHelp)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description("Remove only: the number of containers, " + Typed)] [MaxLength(8)] string? confirmName = null, CancellationToken ct = default) =>
        BulkAsync(datacenter, vmId, Enum.Parse<DockerAction>(action), containers, previewId, confirmName, TokenArmingRules.DockerBulkChange, false, ct);

    [McpServerTool(Name = "create_docker_host_stack", Title = "Create a Docker stack", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Create a new stack on a host: folder, compose.yaml and .env checked, then started in a job (wait_job). Root inside the VM: needs the VM commands function." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.CreateStackAsync))]
    public Task<string> CreateDockerHostStackAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("New stack name: lowercase letters, digits, - and _.")] [Required] [MaxLength(64)] string name,
        [Description("compose.yaml content.")] [Required] [MaxLength(1_048_576)] string compose,
        [Description(".env content (optional). Never logged, never returned.")] [MaxLength(1_048_576)] string? env = null, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerStackCreate, InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, name), async dc =>
            InfraMcpRules.EcrJob(name.Trim(), await docker.CreateStackAsync(dc.Id, vmId, new NewStackRequest { Name = name.Trim(), Compose = compose, Env = env },
                gate.User, ct)), ct);

    [McpServerTool(Name = "compose_docker_host_url", Title = "Read a compose file from a URL", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read a compose.yaml at an http(s) address (git repository, raw link), for create_docker_host_stack; nothing is written.")]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ComposeUrlAsync))]
    public Task<string> ComposeDockerHostUrlAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("http(s) address of the compose file.")] [Required] [MaxLength(2048)] string url,
        [Description("Max lines (default 100, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, null, null, async dc =>
        {
            var read = await docker.FetchComposeAsync(dc.Id, vmId, url.Trim(), ct);
            return InfraMcpRules.Lines(read.Compose.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), l => l, InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "save_docker_host_files", Title = "Save the files of a stack", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Save compose.yaml and .env of a stack after docker compose config (omitted file kept); nothing is restarted. Needs the VM commands function." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.SaveFilesAsync))]
    public Task<string> SaveDockerHostFilesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Stack)] [Required] [MaxLength(64)] string stack,
        [Description("compose.yaml content; omit to keep the current one.")] [MaxLength(1_048_576)] string? compose = null,
        [Description(EnvHelp)] [MaxLength(1_048_576)] string? env = null, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerFiles, InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, stack), async dc =>
        {
            var files = await FilesAsync(dc, vmId, stack.Trim(), compose, env, nameof(SaveDockerHostFilesAsync), ct);
            await docker.SaveFilesAsync(dc.Id, vmId, stack.Trim(), files, gate.User, ct);
            // The .env may carry secrets: never returned, only "done".
            return InfraMcpRules.Done(string.Format(C, Messages.Mcp_SDocker_Files, stack.Trim()));
        }, ct);

    [McpServerTool(Name = "apply_docker_host", Title = "Save and apply a stack", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Save and apply a stack: files checked and saved (omitted file kept), images pulled, services restarted, in a job (wait_job). Needs the VM commands function." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.ApplyAsync))]
    public Task<string> ApplyDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Stack)] [Required] [MaxLength(64)] string stack,
        [Description("compose.yaml content; omit to keep the current one.")] [MaxLength(1_048_576)] string? compose = null,
        [Description(EnvHelp)] [MaxLength(1_048_576)] string? env = null, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerApply, InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, stack), async dc =>
            InfraMcpRules.EcrJob(stack.Trim(), await docker.ApplyAsync(dc.Id, vmId, stack.Trim(), await FilesAsync(dc, vmId, stack.Trim(), compose, env, nameof(ApplyDockerHostAsync), ct),
                gate.User, ct)), ct);

    [McpServerTool(Name = "revert_docker_host", Title = "Revert a stack to its previous images", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Go back to the images of a stack before its last update (see get_docker_stack_previous), services restarted, in a job. " +
                 "Ask the user to type the stack name as confirmName." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.RevertAsync))]
    public Task<string> RevertDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Stack)] [Required] [MaxLength(64)] string stack,
        [Description("The stack name, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerRevert, InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, stack), async dc =>
            InfraMcpRules.EcrJob(stack.Trim(), await docker.RevertAsync(dc.Id, vmId, stack.Trim(), gate.User, ct)), ct,
            before: _ => Confirm(confirmName, stack.Trim(), nameof(RevertDockerHostAsync)));

    [McpServerTool(Name = "clean_docker_host", Title = "Clean a Docker host", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove the untagged images and the build cache of a host (never volumes nor images in use), in a job (wait_job)." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.CleanAsync))]
    public Task<string> CleanDockerHostAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnHostAsync(datacenter, vmId, TokenArmingRules.DockerClean, null, async dc =>
            InfraMcpRules.EcrJob(Messages.Mcp_SDocker_Clean, await docker.CleanAsync(dc.Id, vmId, gate.User, ct)), ct);

    [McpServerTool(Name = "copy_docker_host_stack", Title = "Copy a stack to this host", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Recreate a stack of another host on this one (files, empty volumes, images, start), in a job; the original is untouched. Files are read from the origin." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.CopyStackAsync))]
    public Task<string> CopyDockerHostStackAsync([Description("Destination datacenter: " + Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the destination Docker host.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Origin datacenter (id, name or number).")] [Required] [MaxLength(64)] string fromDatacenter,
        [Description("VMID of the origin Docker host.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int fromVmId,
        [Description("Stack name on the origin host.")] [Required] [MaxLength(64)] string stack,
        [Description("Name on this host (default: the same).")] [MaxLength(64)] string? name = null,
        [Description("Start it once copied (default true).")] bool start = true, CancellationToken ct = default)
    {
        var copy = string.IsNullOrWhiteSpace(name) ? stack.Trim() : name.Trim();
        return OnHostAsync(datacenter, vmId, TokenArmingRules.DockerStackCopy, InfraMcpRules.DockerArmingName(DockerTargetKind.Stack, copy), async dc =>
        {
            // Origin: its files read with the checks of their reading (Configuration function on this VM), never returned to the agent.
            var from = await gate.DatacenterAsync(fromDatacenter, ct, Tool(nameof(CopyDockerHostStackAsync)));
            await gate.CheckAsync(FilesMirror, new McpTarget(from.Id, fromVmId), Tool(nameof(CopyDockerHostStackAsync)), false, ct);
            var files = await docker.GetFilesAsync(from.Id, fromVmId, stack.Trim(), gate.User, ct, whole: true);
            return InfraMcpRules.EcrJob(copy, await docker.CopyStackAsync(dc.Id, vmId, new DockerStackCopyRequest
            {
                FromDatacenterId = from.Id, FromVmId = fromVmId, Stack = stack.Trim(), Name = copy, Compose = files.Compose, Env = files.Env, Start = start
            }, gate.User, ct));
        }, ct);
    }

    // ------------------------------------------------------------------ commun

    private static readonly McpMirrorAttribute FilesMirror = new(typeof(DockerHostController), nameof(DockerHostController.GetFilesAsync));

    /// <summary>
    ///     Action on a host: checks of the mirrored action on the host VM, refusal or preview before any call (<paramref name="before" />: a
    ///     text returned as is, without asking or launching anything), then, for an action armed on screen, the arming (action and object named) and the
    ///     service; a refusal of the service (right, unknown object) is traced.
    /// </summary>
    private Task<string> OnHostAsync(string datacenter, int vmId, string? gesture, string? name, Func<DatacenterDto, Task<string>> act, CancellationToken ct,
        Func<DatacenterDto, Task<string?>>? before = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = Tool(method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(Mirror(method), new McpTarget(dc.Id, vmId), tool, true, ct);
            if (before is not null && await before(dc) is { } early)
                return early;
            if (gesture is null)
                return await RefusedAsAuditedAsync(() => act(dc), method);
            var guest = await RefusedAsAuditedAsync(() => gate.GuestAsync(dc.Id, vmId, ct), method);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, gesture, vmId, name)], () => RefusedAsAuditedAsync(() => act(dc), method), ct);
        });

    /// <summary>
    ///     Bulk action on containers: without <paramref name="previewId" /> (or if it has changed), the preview (containers and state read) and its
    ///     identifier; with the right one, the retyped number to delete, then the arming (action and containers named) and the service.
    /// </summary>
    private Task<string> BulkAsync(string datacenter, int vmId, DockerAction action, string[] containers, string? previewId, string? confirmName, string gesture,
        bool power, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var names = InfraMcpRules.DockerNames(containers);
        return OnHostAsync(datacenter, vmId, gesture, InfraMcpRules.DockerBulkArmingName(action, names), async dc =>
            InfraMcpRules.EcrJob(string.Format(C, Messages.Mcp_SDocker_Bulk, action, names.Count), await docker.RunAsync(dc.Id, vmId,
                new DockerActionRequest { Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = action, Confirm = confirmName?.Trim() },
                power, true, gate.User, ct)), ct, before: async dc =>
        {
            var tool = Tool(method);
            if (names.Count == 0)
                throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Error_Mcp_DockerName);
            var read = await RefusedAsAuditedAsync(() => docker.ReadAsync(dc.Id, vmId, false, ct), method);
            var items = InfraMcpRules.DockerBulkItems(read.Containers, names);
            var id = McpPreviewRules.Id(tool, $"{dc.Id}/{vmId.ToString(CultureInfo.InvariantCulture)}", items, action.ToString(), power);
            // Preview only (first call, or containers changed since): nothing is requested or launched; the arming comes on the second call.
            if (!McpPreviewRules.Check(id, previewId))
                return InfraMcpRules.DockerBulkPreview(action, vmId.ToString(CultureInfo.InvariantCulture), items, id,
                    !string.IsNullOrWhiteSpace(previewId), InfraMcpRules.MaxLimit);
            return action == DockerAction.Remove ? await Confirm(confirmName, names.Count.ToString(CultureInfo.InvariantCulture), method) : null;
        }, method: method);
    }

    /// <summary>Files to save: those given, otherwise those in place (read with the checks of their reading).</summary>
    private async Task<DockerStackFilesRequest> FilesAsync(DatacenterDto dc, int vmId, string stack, string? compose, string? env, string method,
        CancellationToken ct)
    {
        if (compose is not null && env is not null)
            return new DockerStackFilesRequest { Compose = compose, Env = env };
        await gate.CheckAsync(FilesMirror, new McpTarget(dc.Id, vmId), Tool(method), false, ct);
        var current = await docker.GetFilesAsync(dc.Id, vmId, stack, gate.User, ct, whole: true);
        return new DockerStackFilesRequest { Compose = compose ?? current.Compose, Env = env ?? current.Env };
    }

    /// <summary>VM name (or its VMID) retyped by the person: refusal traced before any call if it is not its own.</summary>
    private async Task<string?> ConfirmVmAsync(DatacenterDto dc, int vmId, string confirmName, CancellationToken ct)
    {
        var guest = await RefusedAsAuditedAsync(() => gate.GuestAsync(dc.Id, vmId, ct), nameof(ForgetDockerHostAsync));
        return InfraMcpRules.ConfirmsObject(confirmName, guest.Guest.Name, vmId.ToString(CultureInfo.InvariantCulture))
            ? null
            : throw await gate.RefusedAsync(Tool(nameof(ForgetDockerHostAsync)), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
    }

    /// <summary>Name retyped by the person: refusal traced before any call or arming if it is not that of the object; null otherwise.</summary>
    private async Task<string?> Confirm(string? typed, string name, string method) =>
        InfraMcpRules.ConfirmsObject(typed, name)
            ? null
            : throw await gate.RefusedAsync(McpMirrors.ToolName(GetType(), method), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);

    private async Task<T> RefusedAsAuditedAsync<T>(Func<Task<T>> act, string method)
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

    private static DockerHostRequest HostRequest(string address, string user, int port, string stacksDir, string? hostKey) => new()
    {
        Address = address.Trim(), User = user.Trim(), Port = port, StacksDir = stacksDir.Trim(), HostKey = TextRules.NullIfBlank(hostKey)
    };

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
