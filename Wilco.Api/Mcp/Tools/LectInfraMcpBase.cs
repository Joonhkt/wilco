using System.Runtime.CompilerServices;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     Call of a read tool of the MCP tools "Reads: Infrastructure": the same pass through the gate as the reads of
///     <see cref="InfraMcpTools" /> (server open, roles, function, token), then the reading of the service of the mirrored action. An action at
///     the "strict" or "bulk" rate limit keeps that rate limit, as in the API.
/// </summary>
internal abstract class LectInfraMcpBase(InfraMcpGate gate, ILogger logger)
{
    protected InfraMcpGate Gate => gate;

    protected ILogger Logger => logger;

    protected Task<string> ReadAsync(Func<Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckAsync(new McpTarget(""), method, ct);
            return await read();
        });

    /// <summary>
    ///     Read on a PBS server (<paramref name="id" />) and, if needed, one of its datastores (<paramref name="store" />): checked on
    ///     them, as in the API (PBS function given on the server, its datastore or its datacenter, not only on all).
    /// </summary>
    protected Task<string> ReadPbsAsync(string id, Func<string, Task<string>> read, CancellationToken ct, string? store = null,
        [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var serverId = id.Trim();
            await CheckAsync(new McpTarget(serverId, Store: store?.Trim()), method, ct);
            return await read(serverId);
        });

    /// <summary>
    ///     Read on a datacenter. <paramref name="node" />: the node read; an action checked on a node is then checked on it, as in the API
    ///     (member of an object group: its node only), otherwise on the whole datacenter. <paramref name="tool" />: the tool of the Tools
    ///     route, for a key restricted to one tool.
    /// </summary>
    protected Task<string> ReadDatacenterAsync(string datacenter, Func<string, Task<string>> read, CancellationToken ct, string? node = null,
        string? tool = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await CheckAsync(new McpTarget(dc.Id, Node: node, Tool: tool), method, ct);
            return await read(dc.Id);
        });

    protected Task<string> ReadGuestAsync(string datacenter, int vmId, Func<string, Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await CheckAsync(new McpTarget(dc.Id, vmId), method, ct);
            return await read(dc.Id);
        });

    private Task CheckAsync(McpTarget target, string method, CancellationToken ct)
    {
        var mirror = McpMirrors.Of(GetType(), method);
        return gate.CheckAsync(mirror, target, McpMirrors.ToolName(GetType(), method), mirror.RateLimit is "strict" or "bulk", ct);
    }
}
