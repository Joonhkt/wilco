using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     Writes on a VM by the MCP tools: the path of the mirrored API action, in the same order as the screen.
///     Gate first (server open, roles, function and scope on the VM, key limit, rate limit of the action; refusals audited), VM re-read
///     (404 outside the scope), checks specific to the action before arming (retyped name, storage, network, ISO, pool: a refusal does not cause arming
///     for nothing), arming as in the UI (test or armed datacenter: acts; production: the request link), then the service of
///     the action under the VM lock: audit under the number of the action, veto of ProxmoxClient.SendAsync.
/// </summary>
internal abstract class EcrVmMcpBase(InfraMcpGate gate, IGuestLockWaiter locks, ILogger logger)
{
    protected const string Dc = InfraMcpTools.DatacenterHelp;
    protected const string Vm = InfraMcpTools.VmIdHelp;
    protected const string Arming = InfraMcpGestures.Arming;
    protected const string Typed = "The VM name (any case) or its VMID, typed by the user to confirm (never filled in by you).";

    protected static CultureInfo C => CultureInfo.CurrentCulture;

    protected InfraMcpGate Gate => gate;

    protected ILogger Logger => logger;

    /// <summary>
    ///     Action on a VM that returns an operation (Proxmox task): under the VM lock, like the controller's <c>QueuedAsync</c> (without a waiting
    ///     queue: a busy VM is refused with what it is running).
    /// </summary>
    protected Task<string> OperationAsync(string datacenter, int vmId, string gesture, string auditAction,
        Func<GuestContext, AppUser, CancellationToken, Task<OperationResult>> act, Func<GuestContext, string> what, CancellationToken ct,
        Func<GuestContext, Task>? before = null, string? refusal = null, [CallerMemberName] string method = "") =>
        OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, gesture, vmId)], async guest =>
                InfraMcpRules.Operation(what(guest), await locks.RunAsync(guest.Datacenter.Id, vmId, gate.User, auditAction,
                    token => act(guest, gate.User, token), false, ct)),
            ct, before, refusal, method);

    /// <summary>
    ///     Checks of the mirrored action on this VM (refusals audited); then refusal known in advance (<paramref name="refusal" />: key retyped
    ///     wrong, move badly written) before re-reading the VM; VM re-read, checks before arming (<paramref name="before" />), arming of the
    ///     actions, then the action. The gate goes first: an action on a datacenter outside the scope leaves its trace even if badly filled in.
    /// </summary>
    protected Task<string> OnGuestAsync(string datacenter, int vmId, Func<GuestContext, IReadOnlyList<McpGesture>> gestures, Func<GuestContext, Task<string>> act,
        CancellationToken ct, Func<GuestContext, Task>? before = null, string? refusal = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id, vmId), tool, true, ct);
            if (refusal is not null)
                throw McpCalls.NotConfirmed(refusal);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            if (before is not null)
                await before(guest);
            return await gate.RunArmedAsync(gestures(guest), () => act(guest), ct);
        });

    /// <summary>Name retyped by the person: refusal without doing anything if it is neither that of the VM nor its number (same rule as on screen).</summary>
    protected static Task Confirm(GuestContext guest, string? typed) =>
        InfraMcpRules.Confirms(guest.Guest.Name, guest.Guest.VmId, typed) ? Task.CompletedTask : throw McpCalls.NotConfirmed(Messages.Error_Mcp_NotConfirmed);

    /// <summary>Key retyped by the person (disk, card): the refusal to return before any call if it does not match, null otherwise.</summary>
    protected static string? KeyRefusal(string key, string? typed) =>
        InfraMcpRules.ConfirmsKey(key, typed) ? null : string.Format(C, Messages.Error_Mcp_EcrVm_KeyNotConfirmed, key.Trim());

    protected static string Format(string format, GuestContext guest, string? detail = null) => string.Format(C, format, guest.DisplayName, detail);
}
