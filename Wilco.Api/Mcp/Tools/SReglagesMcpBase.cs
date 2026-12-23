using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Settings and integrations": the gate (server open, roles, function, key limit, rate limit of
///     the action: refusals audited) then the screen's service; a name retyped wrong and a refusal of the service (right, unknown object) are traced
///     "MCP outil" like those of the gate. Nothing there talks to Proxmox: no arming, as on screen.
/// </summary>
internal abstract class SReglagesMcpBase(InfraMcpGate gate, ILogger logger)
{
    protected const string Typed = "The exact name asked, typed by the user to confirm (never filled in by you).";
    protected const string LimitHelp = "Max lines (default 100, at most 500).";

    protected InfraMcpGate Gate => gate;

    /// <summary>Read: rate limit of the action ("strict" counted as a write, like the reads of the other tool groups).</summary>
    protected Task<string> ReadAsync(Func<Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        RunAsync(read, null, method, false, ct);

    /// <summary>Write: <paramref name="confirmed" /> (retyped name) checked after the gate and before any call to the service.</summary>
    protected Task<string> WriteAsync(Func<Task<string>> act, CancellationToken ct, Func<bool>? confirmed = null, [CallerMemberName] string method = "") =>
        RunAsync(act, confirmed, method, true, ct);

    private Task<string> RunAsync(Func<Task<string>> act, Func<bool>? confirmed, string method, bool writes, CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var mirror = McpMirrors.Of(GetType(), method);
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(mirror, new McpTarget(""), tool, writes || mirror.RateLimit is "strict" or "bulk", ct);
            try
            {
                if (confirmed is not null && !confirmed())
                    throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
                return await act();
            }
            // Unknown setting key: parameter refusal, traced "Paramètre refusé" by the filter, not "Access denied".
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.SettingUnknown)
            {
                throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }
        });

    protected static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
