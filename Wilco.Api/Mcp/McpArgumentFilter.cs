using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Middleware;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Arguments of a tool call checked before the tool (developer profile): a missing required parameter or an unknown
///     argument ("text" instead of "search") returns an error that names it, with the tool's parameters, instead of the SDK's "An error occurred"
///     or an argument silently ignored. An unreadable value (type) returns the same list. A required one set to null counts as
///     missing, a value outside the schema's list (enum) is refused with that list (the SDK checks neither).
///     Responses in the language of the token's person (My account, otherwise that of Settings), like their mails: Claude does not send the
///     UI language.
/// </summary>
internal static class McpArgumentFilter
{
    private const string SdkGenericError = "An error occurred invoking";

    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, ct) =>
        {
            if (context.MatchedPrimitive is not McpServerTool tool)
            {
                try
                {
                    return await next(context, ct);
                }
                catch (McpProtocolException ex) when (ex.ErrorCode == McpErrorCode.InvalidParams)
                {
                    // Unknown tool: a fault of the client, not of the server (the SDK logged it as an Error "unhandled exception").
                    context.Services?.GetService<ILoggerFactory>()?.CreateLogger(nameof(McpArgumentFilter))
                        .LogWarning("Appel MCP d'un outil inconnu : {Message}", ex.Message);
                    return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] };
                }
            }
            // Set right here: a culture set in a called asynchronous method would not come back to the caller.
            if (await LanguageAsync(context.Services, ct) is { } culture)
            {
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = culture;
            }

            var name = tool.ProtocolTool.Name;
            var (parameters, required, allowed, ranges) = Schema(tool.ProtocolTool.InputSchema);
            var arguments = context.Params?.Arguments ?? new Dictionary<string, JsonElement>();
            var nulls = arguments.Where(a => a.Value.ValueKind == JsonValueKind.Null).Select(a => a.Key);
            var values = arguments.Where(a => a.Value.ValueKind == JsonValueKind.String).ToDictionary(a => a.Key, a => a.Value.GetString() ?? "", StringComparer.Ordinal);
            var numbers = arguments.Where(a => a.Value.ValueKind == JsonValueKind.Number && a.Value.TryGetDouble(out _))
                .ToDictionary(a => a.Key, a => a.Value.GetDouble(), StringComparer.Ordinal);
            // An action refused because of its parameters leaves a trace, like any refusal of an action.
            var writes = tool.ProtocolTool.Annotations?.ReadOnlyHint != true;
            var invalid = F(Messages.Error_Mcp_ArgumentInvalid, name, InfraMcpRules.Parameters(parameters, required));
            // A null element in a list ("features: [null]") is never a value: refused before the tool, traced for an action.
            if (arguments.Values.Any(InfraMcpRules.HasNullItem))
                return await RefusedAsync(context.Services, writes, name, arguments, invalid);
            if (InfraMcpRules.ArgumentProblem(name, parameters, required, arguments.Keys, nulls, values, allowed, numbers, ranges) is { } problem)
                return await RefusedAsync(context.Services, writes, name, arguments, problem);
            // List value in another case ("start") brought back to that of the schema before the tool (Enum.Parse, equalities).
            if (context.Params?.Arguments is { } given)
                foreach (var (key, value) in values)
                    if (allowed.TryGetValue(key, out var list) && InfraMcpRules.AllowedSpelling(list, value) is { } spelled && spelled != value)
                        given[key] = JsonSerializer.SerializeToElement(spelled);
            // Single-use previewId: replayed, refused and traced; refused action (nothing is done), the preview remains usable.
            var preview = McpPreviewRules.BeginCall(context.Services?.GetService<ICurrentUserAccessor>()?.Current.TokenId?.ToString(CultureInfo.InvariantCulture));
            try
            {
                var result = await next(context, ct);
                if (preview.Replayed is not null)
                    return await ReplayedAsync(context.Services, name);
                if (result.IsError == true)
                    preview.Release();
                return result is { IsError: true, Content: [TextContentBlock { Text: var text }] } && text.StartsWith(SdkGenericError, StringComparison.Ordinal)
                    ? await RefusedAsync(context.Services, writes, name, arguments, invalid)
                    : result;
            }
            catch (McpPreviewReplayException)
            {
                return await ReplayedAsync(context.Services, name);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException)
            {
                // Reading of the arguments by the SDK (type or format): the tools themselves return their errors as McpException.
                preview.Release();
                return await RefusedAsync(context.Services, writes, name, arguments, invalid);
            }
            catch (McpException ex) when (ex is not McpProtocolException)
            {
                // Replay thrown in a tool that turns every error into "Erreur inattendue": the clear refusal all the same.
                if (preview.Replayed is not null)
                    return await ReplayedAsync(context.Services, name);
                preview.Release();
                // An action that the service refuses (403, or 404 outside the scope) without having gone through the gate's trace
                // leaves the same "access denied" trace as a refused API write; a name retyped wrong or a refused value too.
                if (writes && UntracedRefusal(ex) is { } refusal)
                    await (refusal.Code is ApiErrorCodes.ConfirmationRequired or ApiErrorCodes.ValidationError or ApiErrorCodes.SettingChanged or ApiErrorCodes.SettingUnknown
                        ? TraceParameterAsync(context.Services, name, arguments, refusal.Message)
                        : TraceAsync(context.Services, name, refusal.StatusCode, refusal.Message));
                // Error of a tool (VM not found, refusal…): its message alone, in the person's language; otherwise the SDK prefixed it
                // with "An error occurred invoking 'outil': ".
                return Error(await OwnTextAsync(context.Services, arguments, ex.Message, ct));
            }
        };

    /// <summary>
    ///     Error of a tool on a partially seen datacenter ("Proxmox a répondu : …") without the nodes outside their scope
    ///     nor their addresses, like the API (<see cref="Exceptions.GlobalExceptionHandler" />); without a datacenter in the arguments: as is.
    /// </summary>
    /// <summary>Tool arguments that carry a typed node name.</summary>
    private static readonly string[] NodeArguments = ["node", "targetNode"];

    private static async Task<string> OwnTextAsync(IServiceProvider? services, IDictionary<string, JsonElement> arguments, string message, CancellationToken ct)
    {
        if (services?.GetService<IMaintenanceViews>() is not { } views || services.GetService<IAccessContext>()?.Current is not { } caller
            || services.GetService<Data.IDatacenterRepository>() is not { } repository
            || !arguments.TryGetValue("datacenter", out var given) || given.ValueKind != JsonValueKind.String || given.GetString() is not { Length: > 0 } wanted)
            return message;
        if (DatacenterOf(await repository.GetAllAsync(CancellationToken.None), wanted) is not { } datacenter)
            return message;
        var mine = arguments.TryGetValue("vmId", out var vm) && vm.ValueKind == JsonValueKind.Number && vm.TryGetInt32(out var id) ? new HashSet<int> { id } : null;
        // Typed node (foreign or nonexistent) masked the same way, otherwise the difference says that it exists.
        var asked = NodeArguments.Select(k => arguments.TryGetValue(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)
            .OfType<string>().ToList();
        var mask = await views.OwnTextMaskAsync(datacenter.Id, caller.Grants, mine, ct, GuestMask.AskedIn(message, asked));
        return mask is null || mask.IsEmpty ? message : mask.Text(message);
    }

    /// <summary>Datacenter given to the tool, found the way the gate finds it (identifier, name, number, URL name): its error is masked the same way.</summary>
    internal static Data.DatacenterRecord? DatacenterOf(IReadOnlyList<Data.DatacenterRecord> all, string wanted) =>
        InfraMcpRules.FindDatacenter(all, d => (d.Id, d.Name, d.Number), wanted);

    /// <summary>
    ///     Refusal of a service (403, 404) returned as is by <see cref="McpCalls.RunAsync" />: the gate (<see cref="InfraMcpGate.RefusedAsync" />)
    ///     and the arming never have it as their cause; null for any other error.
    /// </summary>
    internal static ApiException? UntracedRefusal(McpException error) =>
        error.InnerException is ApiException refusal && refusal.Code != ApiErrorCodes.DatacenterLocked
        && (refusal.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
            || refusal.Code is ApiErrorCodes.ConfirmationRequired or ApiErrorCodes.ValidationError or ApiErrorCodes.SettingChanged or ApiErrorCodes.SettingUnknown)
            ? refusal
            : null;

    /// <summary>Refused parameter: traced for an action (not for a read), then returned to Claude.</summary>
    private static async Task<CallToolResult> RefusedAsync(IServiceProvider? services, bool writes, string tool, IDictionary<string, JsonElement> arguments,
        string message)
    {
        if (writes)
            await TraceParameterAsync(services, tool, arguments, message);
        return Error(message);
    }

    /// <summary>"Paramètre refusé", not "Access denied"; the targeted VM and the reason in the detail.</summary>
    private static async Task TraceParameterAsync(IServiceProvider? services, string tool, IDictionary<string, JsonElement> arguments, string message)
    {
        if (services?.GetService<IAuditService>() is not { } audit || services.GetService<ICurrentUserAccessor>() is not { } users)
            return;
        var datacenter = arguments.TryGetValue("datacenter", out var dc) && dc.ValueKind == JsonValueKind.String ? dc.GetString() : null;
        int? vmId = arguments.TryGetValue("vmId", out var vm) && vm.ValueKind == JsonValueKind.Number && vm.TryGetInt32(out var id) ? id : null;
        await audit.LogAsync(users.Current, AuditActions.ParameterRefused, AuditEntityTypes.Security, $"MCP {tool}",
            new AuditContext { Success = false, Detail = InfraMcpRules.RefusalDetail(datacenter, vmId, message) });
    }

    private static async Task TraceAsync(IServiceProvider? services, string tool, int status, string message)
    {
        if (services?.GetService<IAuditService>() is not { } audit || services.GetService<ICurrentUserAccessor>() is not { } users)
            return;
        // The refusal already traced during this request (FunctionFilter, service) is not traced a second time.
        if (services.GetService<IHttpContextAccessor>()?.HttpContext?.Items.ContainsKey(SecurityAuditMiddleware.AuditedKey) == true)
            return;
        await audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Security, $"MCP {tool}",
            new AuditContext { Success = false, Detail = string.Create(CultureInfo.InvariantCulture, $"HTTP {status} — {message}") });
    }

    /// <summary>previewId already applied, replayed: nothing is done, refusal traced (access denied, 409) and a new preview to request.</summary>
    private static async Task<CallToolResult> ReplayedAsync(IServiceProvider? services, string tool)
    {
        await TraceAsync(services, tool, StatusCodes.Status409Conflict, Messages.Error_Mcp_PreviewUsed);
        return Error(Messages.Error_Mcp_PreviewUsed);
    }

    /// <summary>Language of the token's person for the rest of the call (texts, dates, numbers); null without services.</summary>
    private static async Task<CultureInfo?> LanguageAsync(IServiceProvider? services, CancellationToken ct) =>
        services?.GetService<ILanguageService>() is { } languages && services.GetService<ICurrentUserAccessor>() is { } users
            ? Languages.CultureOf((await languages.GetAsync(users.Current, ct)).Effective)
            : null;

    /// <summary>
    ///     Parameters of the tool's input schema (in order), those that are required, the allowed values (enum) and the bounds
    ///     (minimum, maximum: the tool's [Range]) of each one.
    /// </summary>
    private static (IReadOnlyList<string> Parameters, IReadOnlyCollection<string> Required, IReadOnlyDictionary<string, IReadOnlyList<string>> Allowed,
        IReadOnlyDictionary<string, (double? Min, double? Max)> Ranges) Schema(JsonElement schema)
    {
        var properties = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var found) && found.ValueKind == JsonValueKind.Object
            ? found.EnumerateObject().ToList()
            : [];
        var required = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(r => r.GetString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        var allowed = properties
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array)
            .ToDictionary(p => p.Name, IReadOnlyList<string> (p) => [.. p.Value.GetProperty("enum").EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)], StringComparer.Ordinal);
        static double? Bound(JsonElement property, string name) =>
            property.TryGetProperty(name, out var bound) && bound.ValueKind == JsonValueKind.Number ? bound.GetDouble() : null;
        var ranges = properties
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && (Bound(p.Value, "minimum") is not null || Bound(p.Value, "maximum") is not null))
            .ToDictionary(p => p.Name, p => (Bound(p.Value, "minimum"), Bound(p.Value, "maximum")), StringComparer.Ordinal);
        return ([.. properties.Select(p => p.Name)], required, allowed, ranges);
    }

    private static CallToolResult Error(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };
}
