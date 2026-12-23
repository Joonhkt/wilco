using System.Reflection;
using ModelContextProtocol.Server;

namespace Wilco.Api.Mcp;

/// <summary>
///     Tool classes of the MCP server, discovered on their own: every <c>[McpServerToolType]</c> class of the assembly, a module's one
///     included, is registered by <see cref="LaboMcpExtensions" />, filtered by <see cref="McpToolVisibility" /> and checked by the guard
///     tests (mirror of an API action, one line per tool in the help).
/// </summary>
internal static class McpToolClasses
{
    /// <summary>Infrastructure (and module) tools: each one mirrors an API action (<see cref="McpMirrorAttribute" />).</summary>
    public static IReadOnlyList<Type> Infra { get; } =
    [
        .. typeof(McpToolClasses).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null && t != typeof(LaboMcpTools))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
    ];

    /// <summary>All the tools served by /mcp: the infrastructure ones, then the Lab ones (guarded by the roles of their class).</summary>
    public static IReadOnlyList<Type> All { get; } = [.. Infra, typeof(LaboMcpTools)];
}
