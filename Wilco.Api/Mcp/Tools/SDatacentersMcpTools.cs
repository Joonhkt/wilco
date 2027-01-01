using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: datacenters": add, modify, color, remove and test a datacenter, check the
///     rights of its token, test the application's address. Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />: "manage datacenters" role, function, key limit, rate limit, refusals audited) and calls the same
///     service. The Proxmox token secret is write-only: never returned (HasTokenSecret), never logged or audited. Taking a production out of
///     production, changing its connection or removing it asks a person (arming link); the rest only writes in wilco (or reads Proxmox).
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed partial class SDatacentersMcpTools(
    InfraMcpGate gate,
    IDatacenterService datacenters,
    ITokenRightsService rights,
    IPublicAddressService publicAddress,
    ILogger<SDatacentersMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Typed = "typed by the user to confirm (never filled in by you).";
    private const string Shown = "Production (armed before any change) or Test.";
    private const int Limit = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [GeneratedRegex("^TechnicalDetails$")]
    private static partial Regex Technical();

    [McpServerTool(Name = "create_datacenter", Title = "Add a datacenter", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add a Proxmox datacenter to the app, like Infrastructure > Add: the connection is tested before saving. The token secret is written only, never shown back.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.CreateAsync))]
    public Task<string> CreateDatacenterAsync([Description("Name shown in the app.")] [Required] [MaxLength(64)] string name,
        [Description("API address, e.g. https://pve1:8006.")] [Required] [MaxLength(255)] string apiUrl,
        [Description("API token id, e.g. wilco@pve!app.")] [Required] [MaxLength(128)] string apiAccount,
        [Description("Token secret, typed by the user. Never logged, never returned.")] [Required] [MaxLength(256)] string tokenSecret,
        [Description(Shown)] [AllowedValues(nameof(DatacenterProtection.Production), nameof(DatacenterProtection.Test))]
        string protection = nameof(DatacenterProtection.Production),
        [Description("Check the TLS certificate.")] bool verifyTls = true,
        [Description("Pinned certificate fingerprint (SHA-256), when not publicly trusted.")] [MaxLength(128)] string? tlsFingerprint = null,
        [Description("Description.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var created = await RefusedAsAuditedAsync(() => datacenters.CreateAsync(new DatacenterUpsertRequest
            {
                Name = name.Trim(), ApiUrl = apiUrl.Trim(), TokenId = apiAccount.Trim(), TokenSecret = tokenSecret, Protection = Enum.Parse<DatacenterProtection>(protection),
                VerifyTls = verifyTls, TlsFingerprint = TextRules.NullIfBlank(tlsFingerprint), Description = description?.Trim() ?? ""
            }, gate.User, ct));
            return InfraMcpRules.Done(F(Messages.Mcp_SDatacenters_Datacenter, created.Name), InfraMcpRules.DatacenterSheet(created));
        });

    [McpServerTool(Name = "update_datacenter", Title = "Edit a datacenter", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Edit a datacenter (omitted values are kept; a changed connection is tested first). Out of production, or a new connection of a production one, needs arming." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.UpdateAsync))]
    public Task<string> UpdateDatacenterAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("New name.")] [MaxLength(64)] string? name = null,
        [Description("New API address.")] [MaxLength(255)] string? apiUrl = null,
        [Description("New API token id.")] [MaxLength(128)] string? apiAccount = null,
        [Description("New token secret; omit to keep the saved one. Never logged, never returned.")] [MaxLength(256)] string? tokenSecret = null,
        [Description(Shown)] [AllowedValues(nameof(DatacenterProtection.Production), nameof(DatacenterProtection.Test))] string? protection = null,
        [Description("Check the TLS certificate.")] bool? verifyTls = null,
        [Description("Pinned certificate fingerprint (SHA-256); empty to remove it.")] [MaxLength(128)] string? tlsFingerprint = null,
        [Description("Description.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(datacenter, ct);
            var current = await RefusedAsAuditedAsync(() => datacenters.GetAsync(dc.Id, gate.User, ct));
            var request = InfraMcpRules.DatacenterUpdate(current, name, description, apiUrl, apiAccount, tokenSecret,
                protection is null ? null : Enum.Parse<DatacenterProtection>(protection), verifyTls, tlsFingerprint);
            async Task<string> Save()
            {
                var saved = await datacenters.UpdateAsync(dc.Id, request, gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_SDatacenters_Datacenter, saved.Name), InfraMcpRules.DatacenterSheet(saved));
            }

            // A production taken out of production or whose connection changes: a person agrees first; any other change is saved.
            var record = await RefusedAsAuditedAsync(() => datacenters.GetRecordAsync(dc.Id, ct));
            List<McpGesture> gestures = [];
            if (current.Protection == DatacenterProtection.Production && request.Protection != DatacenterProtection.Production)
                gestures.Add(new McpGesture(record, TokenArmingRules.DatacenterEdit, null, TokenArmingRules.ObjectName(current.Name)));
            if (InfraMcpRules.ConnectionChange(current, request) is { } change)
                gestures.Add(new McpGesture(record, TokenArmingRules.DatacenterConnection, null, change));
            return await gate.RunArmedAsync(gestures, () => RefusedAsAuditedAsync(Save), ct);
        });

    [McpServerTool(Name = "set_datacenter_color", Title = "Set the color of a datacenter", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the color of a datacenter (planner, tabs), one of the palette: #7C5CFA, #0EA5A4, #EC4899, #0891B2, #A16207, #64748B, #4F46E5, #BE185D.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.SetColorAsync))]
    public Task<string> SetDatacenterColorAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Color of the palette, e.g. #0EA5A4.")] [Required] [MaxLength(16)] string color, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(datacenter, ct);
            var saved = await RefusedAsAuditedAsync(() => datacenters.SetColorAsync(dc.Id, color.Trim(), gate.User, ct));
            return InfraMcpRules.Done(F(Messages.Mcp_SDatacenters_Color, saved.Name, saved.Color));
        });

    [McpServerTool(Name = "delete_datacenter", Title = "Remove a datacenter", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a datacenter from the app (nothing changes in Proxmox); refused while the lab uses it. Ask the user to type the datacenter name as confirmName." +
                 InfraMcpGestures.Arming)]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.DeleteAsync))]
    public Task<string> DeleteDatacenterAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("The datacenter name, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(datacenter, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, dc.Name))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            var record = await RefusedAsAuditedAsync(() => datacenters.GetRecordAsync(dc.Id, ct));
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.DatacenterDelete, null, TokenArmingRules.ObjectName(dc.Name))],
                () => RefusedAsAuditedAsync(async () =>
                {
                    await datacenters.DeleteAsync(dc.Id, gate.User, ct);
                    return F(Messages.Mcp_SDatacenters_Deleted, dc.Name);
                }), ct);
        });

    [McpServerTool(Name = "test_datacenter", Title = "Test a datacenter connection", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Test a Proxmox connection without saving it (version, nodes, certificate). With a saved datacenter and no secret, its saved secret is used, toward the same address only.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.TestAsync))]
    public Task<string> TestDatacenterAsync([Description("API address, e.g. https://pve1:8006.")] [Required] [MaxLength(255)] string apiUrl,
        [Description("API token id.")] [Required] [MaxLength(128)] string apiAccount,
        [Description("Token secret; omit with datacenter to use the saved one. Never logged, never returned.")] [MaxLength(256)] string? tokenSecret = null,
        [Description("Saved datacenter whose secret to reuse (" + Dc + ")")] [MaxLength(64)] string? datacenter = null,
        [Description("Check the TLS certificate.")] bool verifyTls = true,
        [Description("Pinned certificate fingerprint (SHA-256).")] [MaxLength(128)] string? tlsFingerprint = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var saved = string.IsNullOrWhiteSpace(datacenter) ? null : await gate.DatacenterAsync(datacenter, ct, Tool());
            var result = await RefusedAsAuditedAsync(() => datacenters.TestConnectionAsync(new ConnectionTestRequest
            {
                DatacenterId = saved?.Id, Settings = InfraMcpRules.DatacenterTest(saved, apiUrl, apiAccount, tokenSecret, verifyTls, tlsFingerprint)
            }, gate.User, ct));
            // Technical detail of the failure (raw response) never returned to the agent, like the test of a PBS.
            return InfraMcpRules.Describe(result, Limit, hidden: Technical());
        });

    [McpServerTool(Name = "start_datacenter_token_rights", Title = "Check the rights of a datacenter token", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Start the check of a datacenter's Proxmox token rights (read only); returns the expected functions and the run id to follow with get_datacenter_token_rights_progress.")]
    [McpMirror(typeof(DatacentersController), nameof(DatacentersController.StartTokenRightsAsync))]
    public Task<string> StartDatacenterTokenRightsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(datacenter, ct);
            return InfraMcpRules.Describe(await RefusedAsAuditedAsync(() => rights.StartAsync(dc.Id, gate.User, ct)), Limit);
        });

    [McpServerTool(Name = "test_public_address", Title = "Test an address of the application", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Call an address from the server ({address}/health/instance): reachable, and is it this application? Nothing is changed (changing it stays on the screen).")]
    [McpMirror(typeof(PublicAddressController), nameof(PublicAddressController.TestAsync))]
    public Task<string> TestPublicAddressAsync([Description("Address to test, e.g. https://wilco.example.com.")] [Required] [MaxLength(2048)] string url,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            return InfraMcpRules.Describe(await RefusedAsAuditedAsync(() => publicAddress.TestAsync(url.Trim(), ct)), Limit);
        });

    // ------------------------------------------------------------------ commun

    /// <summary>Datacenter visible to the person, then the checks of the mirrored action (refusals traced under "MCP outil").</summary>
    private async Task<DatacenterDto> CheckedAsync(string datacenter, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var tool = Tool(method);
        var dc = await gate.DatacenterAsync(datacenter, ct, tool);
        await gate.CheckAsync(Mirror(method), new McpTarget(dc.Id), tool, true, ct);
        return dc;
    }

    /// <summary>Refusal of the service (right, unknown object): traced under "MCP outil", then returned; a locked datacenter is left to the arming.</summary>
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
