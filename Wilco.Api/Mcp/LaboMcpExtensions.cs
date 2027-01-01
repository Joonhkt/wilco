using System.Text.Encodings.Web;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp;

/// <summary>
///     wilco's MCP server, on "/mcp" (HTTP "streamable" transport; session for "initialize" clients, sessionless in 2026-07-28): reserved for calls authenticated by a personal
///     token of a person who has the lab, reads the infrastructure or uses the clients, at the rate limit of modifications. Lab tools (<see cref="LaboMcpTools" />)
///     and infrastructure tools (<see cref="InfraMcpTools" />, <see cref="InfraMcpGestures" />), each shown to whoever has its roles.
/// </summary>
internal static class LaboMcpExtensions
{
    public const string Path = "/mcp";

    /// <summary>JSON responses of the lab tools readable as is ("même", "+"), without the \u00EA escapes of the default setting.</summary>
    private static readonly JsonSerializerOptions Readable = new(McpJsonUtilities.DefaultOptions) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The SDK's <c>WithTools&lt;T&gt;(builder, options)</c>, called for each discovered tool class (same registration as the written call).</summary>
    private static readonly System.Reflection.MethodInfo _WithTools = typeof(McpServerBuilderExtensions).GetMethods()
        .Single(m => m.Name == nameof(McpServerBuilderExtensions.WithTools) && m.IsGenericMethodDefinition && m.GetParameters() is [_, { ParameterType: var options }]
                     && options == typeof(JsonSerializerOptions));

    public static IServiceCollection AddLaboMcp(this IServiceCollection services)
    {
        var builder = services.AddMcpServer(Describe);
        builder
            .WithHttpTransport(options =>
            {
                // "initialize" clients (Claude Code): a session, so that the arming code question reaches them and their answer
                // comes back to the same call; 2026-07-28 clients: sessionless, the question goes through round trips (MRTR).
                options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients;
                // Application name (Settings) re-read on each call: a rename applies without restarting the API.
                // The instructions only mention the tools that the key sees (roles, domain and rights of the call).
                options.ConfigureSessionOptions = (http, server, _) =>
                {
                    Describe(server);
                    server.ServerInstructions = Instructions(AppIdentity.Name, VisibleTo(http), LabUser(http));
                    return Task.CompletedTask;
                };
            })
            .AddAuthorizationFilters()
            .WithRequestFilters(filters =>
            {
                filters.AddCallToolFilter(McpArgumentFilter.Filter);
                filters.AddCallToolFilter(McpAuditFilter.Filter);
                filters.AddCallToolFilter(McpArmingCodeFilter.Filter);
                filters.AddListToolsFilter(McpToolVisibility.Filter);
            })
            .WithTools<LaboMcpTools>(Readable);
        // Infrastructure and module tools: every [McpServerToolType] class of the assembly (McpToolClasses), with no line here.
        foreach (var tools in McpToolClasses.Infra)
            _WithTools.MakeGenericMethod(tools).Invoke(null, [builder, null]);
        services.AddSingleton<McpRateLimits>();
        services.AddSingleton<InfraMcpGate>();
        services.AddSingleton<McpArmingCodes>();
        services.TryAddSingleton<BellNotices>();
        services.TryAddSingleton<IMcpArmingCodeSender, MailMcpArmingCodeSender>();
        return services;
    }

    /// <summary>Configurable application name and assembly version (Directory.Build.props), never hard-coded.</summary>
    private static void Describe(McpServerOptions options)
    {
        var name = AppIdentity.Name;
        options.ServerInfo = new Implementation { Name = Slug(name), Title = name, Version = BuildVersion.Of(typeof(LaboMcpExtensions).Assembly) };
        options.ServerInstructions = Instructions(name, _ => true);
    }

    private static readonly string[] _InfraReads = ["list_datacenters", "list_guests", "get_guest", "get_history", "get_peaks"];

    /// <summary>Test "is this tool visible to this call?": person's roles, key domain and effective rights; everything visible if the person is not read.</summary>
    private static Func<string, bool> VisibleTo(HttpContext http)
    {
        if (http.RequestServices.GetService<ICurrentUserAccessor>()?.Current is not { } user)
            return _ => true;
        var grants = ApiTokenScopeMap.Grants(http);
        var access = http.RequestServices.GetService<IAccessContext>()?.Current?.Grants;
        return tool => McpToolVisibility.Visible(tool, user.Roles, grants, access);
    }

    private static bool LabUser(HttpContext http) =>
        http.RequestServices.GetService<ICurrentUserAccessor>()?.Current is not { } user || UserRoles.UseLabo.Split(',').Intersect(user.Roles).Any();

    /// <summary>
    ///     Initialization instructions, built with the visible tools only: the lab sentence if the person uses it,
    ///     the infrastructure one with its visible read tools, the arming links one if a tool acts.
    /// </summary>
    internal static string Instructions(string name, Func<string, bool> visible, bool lab = true)
    {
        ArgumentNullException.ThrowIfNull(visible);
        var text = name + ". ";
        if (lab)
            text += "Lab: create, follow and delete my own test VMs (list_templates, then create_environment). ";
        var reads = _InfraReads.Where(visible).ToList();
        if (reads.Count > 0)
            text += "Infrastructure: read what the key allows (" + string.Join(", ", reads) + "), and act on VMs with my own rights. ";
        if (lab || reads.Count > 0)
            text += "On production (datacenter, PBS, client) an action first returns a link: the user opens it and allows the action, then call the same tool again. " +
                    "Never type confirmName yourself. ";
        var help = new List<string>();
        if (visible("list_datacenters"))
            help.Add("datacenter: its id, name, number or short name (list_datacenters)");
        if (visible("list_guests"))
            help.Add("vmId: the VMID (list_guests)");
        help.Add("limit: lines at most");
        return text + string.Join("; ", help) + ".";
    }

    /// <summary>Server identifier derived from the name: lowercase, letters and digits, hyphens between words ("Mon Outil" → "mon-outil").</summary>
    internal static string Slug(string name)
    {
        var words = new string([.. name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? "mcp" : string.Join('-', words);
    }

    public static IEndpointConventionBuilder MapLaboMcp(this IEndpointRouteBuilder app) =>
        app.MapMcp(Path)
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(PersonalTokenAuthenticationHandler.SchemeName)
                .RequireRole(UserRoles.UseLabo.Split(',').Union(UserRoles.ReadInventory.Split(',')).Union(UserRoles.UseClients.Split(',')).ToArray()))
            .RequireRateLimiting("strict");
}
