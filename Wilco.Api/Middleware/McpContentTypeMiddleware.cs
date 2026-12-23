using System.Text.Json;
using Entities.Resources;

namespace Wilco.Api.Middleware;

/// <summary>
///     "POST /mcp" without a JSON body (missing or other content type): 415 response in JSON-RPC format instead of the exception of the
///     MCP kit which ended up as a 500. Placed AFTER authorization (Program.cs): a missing token remains a 401, saying nothing about the key.
/// </summary>
internal sealed class McpContentTypeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (HttpMethods.IsPost(context.Request.Method)
            && context.Request.Path.StartsWithSegments(Mcp.LaboMcpExtensions.Path, StringComparison.OrdinalIgnoreCase)
            && !context.Request.HasJsonContentType())
        {
            context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = default(string), error = new { code = -32600, message = Messages.Mcp_Error_ContentType } }));
            return;
        }

        await next(context);
    }
}
