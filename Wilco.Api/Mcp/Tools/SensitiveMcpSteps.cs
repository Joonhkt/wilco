using Entities.Models;
using Entities.Services;
using ModelContextProtocol;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     Common steps of the sensitive actions (storage, Ceph) on a datacenter: checks of the mirrored action (rights,
///     function on the whole datacenter, key limit, rate limit, refusals audited), refusal before any call (retyped name, invalid value) traced
///     under "MCP outil", then arming as on screen (action and object named in the request, or the link to click) and the screen's service,
///     a refusal of which (right, unknown object) is traced the same way.
/// </summary>
internal static class SensitiveMcpSteps
{
    /// <summary>
    ///     Datacenter visible to the person and checks of the action mirrored by the tool (method <paramref name="method" /> of <paramref name="tools" />);
    ///     <paramref name="node" />: the action checked on a node is checked on this one, as in the API.
    /// </summary>
    public static async Task<DatacenterDto> CheckedAsync(InfraMcpGate gate, Type tools, string method, string datacenter, CancellationToken ct, string? node = null)
    {
        var tool = McpMirrors.ToolName(tools, method);
        var dc = await gate.DatacenterAsync(datacenter, ct, tool);
        await gate.CheckAsync(McpMirrors.Of(tools, method), new McpTarget(dc.Id, Node: node), tool, true, ct);
        return dc;
    }

    /// <summary>Refusal before any call (name retyped wrong, invalid value): traced under "MCP outil" (HTTP 400), nothing is requested or done.</summary>
    public static Task<McpException> RefusedAsync(InfraMcpGate gate, Type tools, string method, string message) =>
        gate.RefusedAsync(McpMirrors.ToolName(tools, method), StatusCodes.Status400BadRequest, message);

    /// <summary>
    ///     Armed action on the datacenter (object named in the request), then the service; a 403/404 refusal from the service is traced.
    ///     <paramref name="armFirst" /> false: action exempt from arming on screen (veto's allow list), the request only happens if the veto refuses.
    /// </summary>
    public static async Task<string> ArmedAsync(InfraMcpGate gate, IInventoryService inventory, Type tools, string method, DatacenterDto dc, string gesture,
        string name, Func<Task<string>> act, CancellationToken ct, bool armFirst = true)
    {
        var record = await inventory.GetDatacenterAsync(dc.Id, ct);
        return await gate.RunArmedAsync([new McpGesture(record, gesture, null, TokenArmingRules.ObjectName(name))], async () =>
        {
            try
            {
                return await act();
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
            {
                throw await gate.RefusedAsync(McpMirrors.ToolName(tools, method), ex.StatusCode, ex.Message);
            }
        }, ct, armFirst);
    }

    /// <summary>
    ///     Action on what every datacenter shares (maintenance key, team keys): the approval is asked on the first production datacenter; without
    ///     production, it is done as is.
    /// </summary>
    public static async Task<string> ArmedOnProductionAsync(InfraMcpGate gate, IDatacenterRepository datacenters, string gesture, string name, Func<Task<string>> act,
        CancellationToken ct) =>
        (await datacenters.GetAllAsync(ct)).FirstOrDefault(d => d.Protection == DatacenterProtection.Production) is { } production
            ? await gate.RunArmedAsync([new McpGesture(production, gesture, null, InfraMcpRules.ArmingName(name))], act, ct)
            : await act();

    /// <summary>Write without arming (database only, or read): a 403/404 refusal from the service is traced under "MCP outil", like the others.</summary>
    public static async Task<string> RefusingAsync(InfraMcpGate gate, Type tools, string method, Func<Task<string>> act)
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(McpMirrors.ToolName(tools, method), ex.StatusCode, ex.Message);
        }
    }
}
