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
///     MCP tools "Sensitive: partners": registry partners (creation, modification, clients attached or removed,
///     deletion) and "Tidy the machines" of a client. In the database only, nothing towards Proxmox: without arming, like the screen. Each tool
///     takes over the checks of its action (client registry on all, rate limit, refusals audited); deletion requires the retyped code.
/// </summary>
[McpServerToolType]
// Reading the inventory also opens the class; the roles of each tool are those of its action, refused and traced
// by the gate (InfraMcpGate.CheckAsync) instead of a silent refusal from the SDK.
[Authorize(Roles = $"{UserRoles.ReadInventory},{UserRoles.ManageClientsRegistry}")]
internal sealed class SClients2McpTools(InfraMcpGate gate, IPartnersService partners, ILogger<SClients2McpTools> logger)
{
    private const string PartnerHelp = "Partner code (see list_partners).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [McpServerTool(Name = "create_partner", Title = "Add a partner", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a partner to the clients registry (code shaped like a client code, used by no client nor partner), with the datacenter and pool of its own servers.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.CreateAsync))]
    public Task<string> CreatePartnerAsync([Description("Partner code.")] [Required] [MaxLength(64)] string code,
        [Description("Partner name.")] [Required] [MaxLength(200)] string name,
        [Description("Datacenter of its own servers (id).")] [MaxLength(64)] string? datacenterId = null,
        [Description("Pool of its own servers.")] [MaxLength(64)] string? pool = null, CancellationToken ct = default) =>
        RunAsync(async () => Saved(await partners.CreateAsync(new PartnerUpsertRequest
        {
            Code = code.Trim(), Name = name.Trim(), DatacenterId = TextRules.NullIfBlank(datacenterId), Pool = TextRules.NullIfBlank(pool)
        }, gate.User, ct)), ct);

    [McpServerTool(Name = "update_partner", Title = "Edit a partner", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Edit a partner: name, datacenter and pool of its own servers (omitted values are kept); the code never changes.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.UpdateAsync))]
    public Task<string> UpdatePartnerAsync([Description(PartnerHelp)] [Required] [MaxLength(64)] string code,
        [Description("New name.")] [MaxLength(200)] string? name = null,
        [Description("Datacenter of its own servers (id; empty: none).")] [MaxLength(64)] string? datacenterId = null,
        [Description("Pool of its own servers (empty: none).")] [MaxLength(64)] string? pool = null, CancellationToken ct = default) =>
        RunAsync(async () =>
        {
            var current = (await partners.GetDetailAsync(code.Trim(), ct)).Partner;
            return Saved(await partners.UpdateAsync(current.Code, new PartnerUpsertRequest
            {
                Code = current.Code, Name = name?.Trim() ?? current.Name,
                DatacenterId = datacenterId is null ? current.DatacenterId : TextRules.NullIfBlank(datacenterId),
                Pool = pool is null ? current.Pool : TextRules.NullIfBlank(pool)
            }, gate.User, ct));
        }, ct);

    [McpServerTool(Name = "attach_partner", Title = "Attach clients to a partner", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Attach clients to a partner; a client of another partner leaves it (one partner at a time).")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.AttachAsync))]
    public Task<string> AttachPartnerAsync([Description(PartnerHelp)] [Required] [MaxLength(64)] string code,
        [Description("Client codes to attach.")] [Required] [MaxLength(200)] string[] clients, CancellationToken ct = default) =>
        RunAsync(async () => Saved(await partners.AttachAsync(code.Trim(),
            new PartnerAttachRequest { Clients = [.. clients.Select(c => c.Trim()).Where(c => c.Length > 0)] }, gate.User, ct)), ct);

    [McpServerTool(Name = "detach_partner", Title = "Detach a client from a partner", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Detach a client from a partner: its servers do not change, it stays in the registry.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.DetachAsync))]
    public Task<string> DetachPartnerAsync([Description(PartnerHelp)] [Required] [MaxLength(64)] string code,
        [Description("Client code to detach.")] [Required] [MaxLength(64)] string client, CancellationToken ct = default) =>
        RunAsync(async () => Saved(await partners.DetachAsync(code.Trim(), client.Trim(), gate.User, ct)), ct);

    [McpServerTool(Name = "delete_partner", Title = "Delete a partner", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a partner with no client attached nor directory group linked. Ask the user to type the partner code and pass it as confirmName.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.DeleteAsync))]
    public Task<string> DeletePartnerAsync([Description(PartnerHelp)] [Required] [MaxLength(64)] string code,
        [Description("The partner code, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        RunAsync(async () =>
        {
            if (!InfraMcpRules.ConfirmsObject(confirmName, code.Trim()))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            await partners.DeleteAsync(code.Trim(), confirmName.Trim(), gate.User, ct);
            return InfraMcpRules.Done(string.Format(C, Messages.Mcp_SClients_Partner, code.Trim()));
        }, ct);

    [McpServerTool(Name = "set_partner_servers", Title = "Sort the machines of a client", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Sort the machines of a client: environment and role of each, in the app only (nothing on Proxmox). One 'VMID=environment/role' per entry, '-' for none.")]
    [McpMirror(typeof(PartnersController), nameof(PartnersController.SetServersAsync))]
    public Task<string> SetPartnerServersAsync([Description("Client code.")] [Required] [MaxLength(64)] string code,
        [Description("Machines, e.g. 101=Production/Database, 102=Test/-.")] [Required] [MaxLength(500)] string[] servers, CancellationToken ct = default) =>
        RunAsync(async () =>
        {
            var items = InfraMcpRules.ServerClasses(servers, out var problem)
                        ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, problem!);
            var saved = await partners.SetServerClassesAsync(code.Trim(), new ServerClassesRequest { Items = items }, gate.User, ct);
            return InfraMcpRules.Done(string.Format(C, Messages.Mcp_SClients_Client, code.Trim()), InfraMcpRules.ClientsText(saved, InfraMcpRules.MaxLimit));
        }, ct);

    /// <summary>
    ///     Checks of the mirrored action (client registry on all, rate limit, refusals audited), then the service; a 403/404 refusal from the service
    ///     (unknown partner or client) is traced under "MCP outil".
    /// </summary>
    private Task<string> RunAsync(Func<Task<string>> act, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), Tool(method), true, ct);
            try
            {
                return await act();
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await gate.RefusedAsync(Tool(method), ex.StatusCode, ex.Message);
            }
        });

    private static string Saved(PartnerDto partner) =>
        InfraMcpRules.Done(string.Format(C, Messages.Mcp_SClients_Partner, partner.Name), InfraMcpRules.ClientsText(partner, InfraMcpRules.MaxLimit));

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
