using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp;

/// <summary>
///     Audit that cannot be written: a tool that acts is refused before acting, with the message of the API (the tools call the services
///     without going through its filters).
/// </summary>
internal static class McpAuditFilter
{
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is McpServerTool tool && context.Services is { } services && McpToolVisibility.NeedsAudit(tool.ProtocolTool.Name))
            {
                try
                {
                    await services.GetRequiredService<IAuditService>().EnsureWritableAsync(ct);
                }
                catch (ApiException ex)
                {
                    return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
                }
            }

            return await next(context, ct);
        };
}
