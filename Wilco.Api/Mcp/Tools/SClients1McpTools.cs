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
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: clients and portal": big buttons, verification, catalog operations, stopping a task,
///     destruction, power of a VM, deployment of a client and its resumption; catalog, registry, detected clients, a client's network
///     (<c>.Registre</c> file). Each tool takes over the checks of its action (<see cref="McpMirrorAttribute" />), then the screen's
///     service with the scope of the token's person. Arming exactly like the screen: the service says whether it is needed (refusal
///     DATACENTER_LOCKED), then the request targets the client (page) or the datacenter (resumption, network), and the tool called again acts under
///     that approval only. Retyped code or name checked before any call; a typed value is never returned nor traced.
/// </summary>
[McpServerToolType]
// Reading the inventory also opens the class; the roles of each tool are those of its action, refused and traced
// by the gate (InfraMcpGate.CheckAsync) instead of a silent refusal from the SDK.
[Authorize(Roles = $"{UserRoles.ReadInventory},{UserRoles.UseClients},{UserRoles.DeployClients},{UserRoles.ManageClientsCatalog},{UserRoles.ManageClientsRegistry},{UserRoles.ManageRights}")]
internal sealed partial class SClients1McpTools(
    InfraMcpGate gate,
    IClientActionsService actions,
    IClientChecksService checks,
    IClientOperationsService operations,
    IClientsService clients,
    IClientCatalog catalog,
    IClientRegistry registry,
    IClientEnvironmentService environments,
    IClientNetworkDeployService network,
    IClientPortalAccounts portal,
    IDatacenterRepository datacenters,
    IAccessContext access,
    ILogger<SClients1McpTools> logger)
{
    private const string CodeHelp = "Client code (see get_client_visible).";
    private const string Arming = InfraMcpGestures.Arming;
    private const string TypedCode = "The client code, typed by the user to confirm (never filled in by you).";
    private const string ValuesHelp = "Parameters, one 'name=value' per entry; secret ones are never logged nor returned.";
    private const string Preview = "previewId of the preview just shown, once the user agreed. Omit to get the preview.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    private EffectiveAccessDto Access => access.Required();

    // ------------------------------------------------------------------ client page

    [McpServerTool(Name = "run_client_action", Title = "Run a big button of a client", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Big button of a client page: relaunch its services or VPN, restart, shut down, stop or start all its VMs. Cutting the whole client asks for the code typed by the user." + Arming)]
    [McpMirror(typeof(ClientActionsController), nameof(ClientActionsController.RunAsync))]
    public Task<string> RunClientActionAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Button.")] [Required] [AllowedValues("RelaunchServices", "RelaunchVpn", "RestartAll", "ShutdownAll", "StopAll", "StartAll")] string action,
        [Description(TypedCode + " Only for the buttons that cut the client.")] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var kind = InfraMcpRules.ClientActions[action];
            if (ClientOperationRules.RequiresRetype(ClientOperatorRules.Confirmation(kind)))
                await ConfirmAsync(confirmName, client.Code);
            return await ArmedAsync(client, ClientOperatorRules.IsLevel2(kind) ? TokenArmingRules.ClientSequence : TokenArmingRules.ClientRelaunch, action,
                async () => Answer(client, await actions.RunAsync(client.Code, kind, confirmName?.Trim(), gate.User, Access, ct)), ct);
        }, ct);

    [McpServerTool(Name = "check_client_check", Title = "Run the check of a client", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Run the check of a client (VPN and firewall rules templates, or one of them), then read it again." + Arming)]
    [McpMirror(typeof(ClientChecksController), nameof(ClientChecksController.CheckAsync))]
    public Task<string> CheckClientCheckAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("What to check.")] [AllowedValues(nameof(ClientCheckScope.All), nameof(ClientCheckScope.Vpn), nameof(ClientCheckScope.Firewall))]
        string scope = nameof(ClientCheckScope.All), CancellationToken ct = default) =>
        OnClientAsync(code, client => ArmedAsync(client, TokenArmingRules.ClientCheck, scope,
            async () => Answer(client, await checks.CheckAsync(client.Code, Enum.Parse<ClientCheckScope>(scope), gate.User, Access, ct)), ct), ct);

    [McpServerTool(Name = "launch_client_operation", Title = "Run a catalog operation on a client", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Run a catalog operation on a client (Semaphore task with its environment). Some ask for the code typed by the user; parameters as in list_client_operations." + Arming)]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.LaunchAsync))]
    public Task<string> LaunchClientOperationAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Operation id, as listed by list_client_operations.")] [Range(1, int.MaxValue)] int operationId,
        [Description(ValuesHelp)] [MaxLength(50)] string[]? values = null,
        [Description(TypedCode + " Only when the operation asks for it.")] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var parsed = InfraMcpRules.ParseClientValues(values, out var problem);
            if (problem is not null)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem);
            var operation = await catalog.FindAsync(operationId, ct);
            if (operation is not null && ClientOperationRules.RequiresRetype(operation.Confirmation))
                await ConfirmAsync(confirmName, client.Code);
            return await ArmedAsync(client, TokenArmingRules.ClientRun, operation?.Label ?? operationId.ToString(CultureInfo.InvariantCulture),
                async () => Answer(client, await operations.LaunchAsync(client.Code, operationId,
                    new ClientOperationLaunchRequest { Values = parsed, ConfirmCode = confirmName?.Trim() }, gate.User, Access, ct)), ct);
        }, ct);

    [McpServerTool(Name = "stop_client_operation_run", Title = "Stop a task of a client", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Ask Semaphore to stop a task started on a client (the right that allowed it is required). Stopping a destruction or a deployment needs arming." + Arming)]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.StopRunAsync))]
    public Task<string> StopClientOperationRunAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Run number, as listed by list_client_operations.")] [Range(1, long.MaxValue)] long runId, CancellationToken ct = default) =>
        OnClientAsync(code, client => ArmedAsync(client, TokenArmingRules.ClientRunStop, "run " + runId.ToString(CultureInfo.InvariantCulture),
            async () => Answer(client, await operations.StopRunAsync(client.Code, runId, gate.User, Access, ct)), ct), ct);

    [McpServerTool(Name = "destroy_client_operation", Title = "Destroy the environment of a client", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Destroy the environment of a client (catalog Destruction operation). Ask the user to type the client code and pass it as confirmName; a reason is required." + Arming)]
    [McpMirror(typeof(ClientOperationsController), nameof(ClientOperationsController.DestroyAsync))]
    public Task<string> DestroyClientOperationAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description("Why the client is destroyed (kept in the audit).")] [Required] [MaxLength(500)] string reason,
        [Description(TypedCode)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            await ConfirmAsync(confirmName, client.Code);
            return await ArmedAsync(client, TokenArmingRules.ClientDestroy, client.Code, async () => Answer(client,
                await operations.DestroyAsync(client.Code, new ClientDestroyRequest { ConfirmCode = confirmName.Trim(), Reason = reason.Trim() }, gate.User, Access, ct)), ct);
        }, ct);

    [McpServerTool(Name = "power_client", Title = "Start, restart or shut down a VM of a client", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Start, restart or cleanly shut down a VM of the pool of a client, like its page." + Arming)]
    [McpMirror(typeof(ClientsController), nameof(ClientsController.PowerAsync))]
    public Task<string> PowerClientAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Action.")] [Required] [AllowedValues(nameof(PowerAction.Start), nameof(PowerAction.Reboot), nameof(PowerAction.Shutdown))] string action,
        CancellationToken ct = default) =>
        OnClientAsync(code, client =>
        {
            var power = Enum.Parse<PowerAction>(action);
            var gesture = power switch
            {
                PowerAction.Start => TokenArmingRules.ClientStart,
                PowerAction.Reboot => TokenArmingRules.ClientReboot,
                _ => TokenArmingRules.ClientShutdown
            };
            return ArmedAsync(client, gesture, vmId.ToString(CultureInfo.InvariantCulture),
                async () => Answer(client, await clients.PowerAsync(client.Code, vmId, power, gate.User, Access, ct)), ct);
        }, ct);

    // ------------------------------------------------------------------ deployment wizard

    [McpServerTool(Name = "deploy_client_deploy", Title = "Deploy a new client", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Deploy a new client: Semaphore environment, inactive sheet, deployment task. First call: the plan and its previewId; call again with it once the user agreed (and the code typed when asked)." + Arming)]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.DeployAsync))]
    public Task<string> DeployClientDeployAsync([Description("Code of the new client.")] [Required] [MaxLength(64)] string code,
        [Description("Company name of the new client.")] [Required] [MaxLength(200)] string name,
        [Description(ValuesHelp)] [MaxLength(50)] string[]? values = null,
        [Description("The new client code, typed by the user when the plan asks for it (never filled in by you).")] [MaxLength(64)] string? confirmName = null,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct);
            var parsed = InfraMcpRules.ParseClientValues(values, out var problem);
            if (problem is not null)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem);
            var request = new ClientDeployRequest { Code = code.Trim(), Name = name.Trim(), Values = parsed, ConfirmCode = confirmName?.Trim() };
            var plan = await RefusingAsync(() => operations.PlanDeployAsync(request, Access, ct), every: true);
            var text = InfraMcpRules.ClientsText(plan, InfraMcpRules.MaxLimit);
            var id = InfraMcpRules.ClientPreviewId(Tool(), plan.Datacenter?.Id ?? "", text, parsed.Keys);
            if (!McpPreviewRules.Check(id, previewId))
                return InfraMcpRules.ClientPreview(text, id, request.Code, previewId is not null);
            if (confirmName is not null && !ConfirmNameRules.Matches(confirmName, request.Code))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            async Task<string> Deploy()
            {
                McpPreviewRules.StartCurrent();
                var result = await RefusingAsync(() => operations.DeployAsync(request with { ShownPlan = plan.VariablesJson }, gate.User, Access, ct), every: true, method: nameof(DeployClientDeployAsync));
                return Answer(result.Client, result);
            }

            // Semaphore creates the VMs with its own account: nothing would stop it afterwards, a person agrees to this plan first.
            return plan.Datacenter is { } target
                ? await ArmedAsync(null, TokenArmingRules.ClientDeploy, $"{request.Code} {id}", Deploy, ct, datacenterId: target.Id)
                : await Deploy();
        });

    [McpServerTool(Name = "retry_client_deploy", Title = "Retry a failed client deployment", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Retry a failed client deployment with its Semaphore environment and these parameters (see get_client_deploy_recovery); same confirmations as the first launch." + Arming)]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.RetryAsync))]
    public Task<string> RetryClientDeployAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(ValuesHelp)] [MaxLength(50)] string[]? values = null,
        [Description(TypedCode + " Only when the deployment asks for it.")] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            var parsed = InfraMcpRules.ParseClientValues(values, out var problem);
            if (problem is not null)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem);
            if (confirmName is not null)
                await ConfirmAsync(confirmName, client.Code);
            return await ArmedAsync(client, TokenArmingRules.ClientDeployRetry, client.Code, async () =>
            {
                var result = await operations.RetryDeployAsync(client.Code, new ClientDeployRetryRequest { Values = parsed, ConfirmCode = confirmName?.Trim() }, gate.User,
                    Access, ct);
                return Answer(result.Client, result);
            }, ct);
        }, ct);

    [McpServerTool(Name = "abandon_client_deploy", Title = "Abandon a failed client deployment", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Abandon a failed client deployment: its Semaphore environment is deleted, the sheet and its tasks removed, the code free again. Ask the user to type the client code (confirmName).")]
    [McpMirror(typeof(ClientsDeployController), nameof(ClientsDeployController.AbandonAsync))]
    public Task<string> AbandonClientDeployAsync([Description(CodeHelp)] [Required] [MaxLength(64)] string code,
        [Description(TypedCode)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OnClientAsync(code, async client =>
        {
            await ConfirmAsync(confirmName, client.Code);
            // Like the screen: nothing towards Proxmox (pool already present: refused, "Détruire un client"), the service does not arm this action.
            return Answer(client, await RefusingAsync(() => operations.AbandonDeployAsync(client.Code, new ClientDeployAbandonRequest { ConfirmCode = confirmName.Trim() },
                gate.User, Access, ct)));
        }, ct);

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Checks of the mirrored action (roles, function, key limit, rate limit, refusals audited), then the client: unknown, or outside the
    ///     person's scope (<paramref name="visible" />): refusal traced (404), like the API.
    /// </summary>
    private Task<string> OnClientAsync(string code, Func<ClientDto, Task<string>> act, CancellationToken ct, bool visible = true, bool writes = true,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(ct, method, writes);
            var wanted = code.Trim();
            ClientDto? client;
            try
            {
                // Scope checked like the page (VMs read): a client outside the scope answers like a made-up code.
                client = visible ? await clients.FindSeenAsync(wanted, Access, ct) : await registry.FindAsync(wanted, ct);
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                client = null;
            }

            return await act(client
                             ?? throw await gate.RefusedAsync(Tool(method), StatusCodes.Status404NotFound, string.Format(C, Messages.Clients_Error_NotFound, wanted)));
        });

    private Task CheckAsync(CancellationToken ct, [CallerMemberName] string method = "", bool writes = true) =>
        gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), Tool(method), writes, ct);

    /// <summary>
    ///     Action that may require arming, as on screen: the service decides (it refuses DATACENTER_LOCKED only when the screen requires
    ///     arming, after its own checks); the request targets the client (<paramref name="client" />) or the datacenter, object named.
    ///     Approval already given: the tool acts under it only. A 403/404 refusal from the service is traced under "MCP outil".
    /// </summary>
    private async Task<string> ArmedAsync(ClientDto? client, string gesture, string name, Func<Task<string>> act, CancellationToken ct,
        string? datacenterId = null, [CallerMemberName] string method = "")
    {
        var id = client?.DatacenterId ?? datacenterId ?? "";
        var record = await datacenters.GetAsync(id, ct)
                     ?? throw await gate.RefusedAsync(Tool(method), StatusCodes.Status404NotFound, string.Format(C, Messages.Error_Datacenter_NotFound, id));
        var kind = client is null ? TokenArmingTarget.Datacenter : TokenArmingTarget.Client;
        var named = TokenArmingRules.ObjectName(name);
        return await gate.RunArmedAsync([new McpGesture(record, gesture, null, named, Kind: kind, TargetId: client?.Code)], () => RefusingAsync(act, method: method), ct,
            armFirst: client is null);
    }

    /// <summary>Code or name retyped by the person: refusal traced (400) before any call or arming if it is not that of the object.</summary>
    private async Task ConfirmAsync(string? typed, string expected, [CallerMemberName] string method = "")
    {
        if (!InfraMcpRules.ConfirmsObject(typed, expected))
            throw await gate.RefusedAsync(Tool(method), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
    }

    /// <summary>
    ///     Refusal of the service (right, client outside the scope, unknown object) traced under "MCP outil"; a locked datacenter is left to the arming.
    ///     <paramref name="every" />: every refusal (wizard not ready, collision), the action having no target before the service (deployment).
    /// </summary>
    private async Task<T> RefusingAsync<T>(Func<Task<T>> act, bool every = false, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when ((every ? ex.StatusCode is >= 400 and < 500 : ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
                                      && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(Tool(method), ex.StatusCode, ex.Message);
        }
    }

    /// <summary>Response of an action: "Client X : fait." then what the service returns, one line per fact (secret names never returned).</summary>
    private static string Answer(ClientDto client, object? result) =>
        InfraMcpRules.Done(string.Format(C, Messages.Mcp_SClients_Client, client.Name), InfraMcpRules.ClientsText(result, InfraMcpRules.MaxLimit));

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
