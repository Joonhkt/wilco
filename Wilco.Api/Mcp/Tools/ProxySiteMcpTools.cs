using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     Sites of a reverse proxy written from wilco (nos. 4451 to 4453): same rules as the window. A first call without previewId
///     returns the preview (lines of the file that change) and its identifier; the second one, with it, writes, armed on production (approval
///     link), audited, undone if the proxy refuses. Removing requires the site name retyped by the person. A hand-written site is
///     never touched.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class ProxySiteMcpTools(
    InfraMcpGate gate,
    IReverseProxyWriteService sites,
    IDatacenterRepository datacenters,
    ILogger<ProxySiteMcpTools> logger)
{
    private const string Proxy = "Proxy id (see get_reverse_proxy_config).";
    private const string PreviewHelp = "previewId of the preview just shown, once the user agreed; omit to get the preview.";
    private const string Hosts = "Site names, e.g. ['status.example.com'].";
    private const string Target = "Destination server, IPv4:port, e.g. 172.21.0.42:3001.";
    private const string Entry = "Traefik entry point or HAProxy frontend of the proxy (see the window options).";
    private const string Tls = "Resolver (Traefik ACME, give certResolver), ProxyCertificate or None.";

    [McpServerTool(Name = "add_proxy_site", Title = "Add a site to a reverse proxy", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add a site to a reverse proxy, in its own file. First call: preview and previewId; call again with it to write." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ReverseProxySitesController), nameof(ReverseProxySitesController.ApplyAsync))]
    public Task<string> AddProxySiteAsync([Description(Proxy)] [Required] [MaxLength(64)] string id,
        [Description(Hosts)] [Required] [MinLength(1)] [MaxLength(10)] string[] hosts,
        [Description(Target)] [Required] [MaxLength(21)] string target,
        [Description(Entry)] [Required] [MaxLength(96)] string entryPoint,
        [Description(Tls)] [AllowedValues(nameof(ReverseProxySiteTls.Resolver), nameof(ReverseProxySiteTls.ProxyCertificate), nameof(ReverseProxySiteTls.None))]
        string tls = nameof(ReverseProxySiteTls.Resolver),
        [Description("ACME resolver of the proxy, e.g. letsencrypt.")] [MaxLength(64)] string? certResolver = null,
        [Description("Middlewares the proxy already has.")] [MaxLength(10)] string[]? middlewares = null,
        [Description("The destination answers in HTTPS.")] bool targetHttps = false,
        [Description(PreviewHelp)] [MaxLength(64)] string? previewId = null, CancellationToken ct = default) =>
        RunAsync(id, new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Add, Hosts = hosts, Target = target, EntryPoint = entryPoint, Tls = Enum.Parse<ReverseProxySiteTls>(tls),
            CertResolver = certResolver, Middlewares = middlewares ?? [], TargetHttps = targetHttps
        }, previewId, TokenArmingRules.ProxySiteAdd, null, ct);

    [McpServerTool(Name = "update_proxy_site", Title = "Change a site of a reverse proxy", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Change a site this app wrote on a reverse proxy (all values given again). First call: preview and previewId; call again with it." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ReverseProxySitesController), nameof(ReverseProxySitesController.ApplyAsync))]
    public Task<string> UpdateProxySiteAsync([Description(Proxy)] [Required] [MaxLength(64)] string id,
        [Description("Site key, e.g. status_example_com.")] [Required] [MaxLength(253)] string site,
        [Description(Hosts)] [Required] [MinLength(1)] [MaxLength(10)] string[] hosts,
        [Description(Target)] [Required] [MaxLength(21)] string target,
        [Description(Entry)] [Required] [MaxLength(96)] string entryPoint,
        [Description(Tls)] [AllowedValues(nameof(ReverseProxySiteTls.Resolver), nameof(ReverseProxySiteTls.ProxyCertificate), nameof(ReverseProxySiteTls.None))]
        string tls = nameof(ReverseProxySiteTls.Resolver),
        [Description("ACME resolver of the proxy, e.g. letsencrypt.")] [MaxLength(64)] string? certResolver = null,
        [Description("Middlewares the proxy already has.")] [MaxLength(10)] string[]? middlewares = null,
        [Description("The destination answers in HTTPS.")] bool targetHttps = false,
        [Description(PreviewHelp)] [MaxLength(64)] string? previewId = null,
        [Description("Site name typed by the user, only when the preview asks for it (address of this app).")] [MaxLength(253)] string? confirmName = null,
        CancellationToken ct = default) =>
        RunAsync(id, new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Edit, Site = site, Hosts = hosts, Target = target, EntryPoint = entryPoint, Tls = Enum.Parse<ReverseProxySiteTls>(tls),
            CertResolver = certResolver, Middlewares = middlewares ?? [], TargetHttps = targetHttps
        }, previewId, TokenArmingRules.ProxySiteEdit, confirmName, ct);

    [McpServerTool(Name = "remove_proxy_site", Title = "Remove a site from a reverse proxy", Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Remove a site this app wrote on a reverse proxy. First call: preview and previewId. Then ask the user to type the site name as confirmName." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ReverseProxySitesController), nameof(ReverseProxySitesController.ApplyAsync))]
    public Task<string> RemoveProxySiteAsync([Description(Proxy)] [Required] [MaxLength(64)] string id,
        [Description("Site key, e.g. status_example_com.")] [Required] [MaxLength(253)] string site,
        [Description("First site name, e.g. status.example.com, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(253)] string confirmName,
        [Description(PreviewHelp)] [MaxLength(64)] string? previewId = null, CancellationToken ct = default) =>
        RunAsync(id, new ReverseProxySiteRequest { Change = ReverseProxySiteChange.Remove, Site = site, Hosts = [confirmName] }, previewId,
            TokenArmingRules.ProxySiteRemove, confirmName, ct, typed: true);

    private Task<string> RunAsync(string id, ReverseProxySiteRequest request, string? previewId, string gesture, string? confirmName, CancellationToken ct,
        bool typed = false, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
            if (string.IsNullOrWhiteSpace(previewId))
                return Describe(await sites.PreviewAsync(id.Trim(), request, null, gate.User, ct));
            // Remove: the first name of the site, retyped by the person (as on screen for wilco's address).
            // The key's name, or one of the site names read at the preview: after "Edit", the first name is no longer the key's one.
            if (typed && !InfraMcpRules.ConfirmsObject(confirmName, [request.Site?.Replace('_', '.'), .. sites.PreviewNames(id.Trim(), previewId, gate.User)]))
                throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
            // The preview applied is that of this tool and of this site: otherwise a "remove" preview went through add_proxy_site, with no name typed.
            if (!sites.IsPreviewOf(id.Trim(), previewId, gate.User, request))
                throw McpCalls.NotConfirmed(Messages.Error_ProxySite_PreviewExpired);
            var toArm = ProductionArmingRules.ToArm(await datacenters.GetAllAsync(ct), d => d.Protection);
            var production = toArm.Count > 0 ? toArm[0] : throw McpCalls.NotConfirmed(Messages.Error_ProxySite_Unarmed);
            var result = await gate.RunArmedAsync([new McpGesture(production, gesture, null, TokenArmingRules.ObjectName(request.Site ?? (request.Hosts.Count > 0 ? request.Hosts[0] : "")))],
                () => sites.ApplyAsync(id.Trim(), new ReverseProxySiteApplyRequest { PreviewId = previewId.Trim(), ConfirmName = confirmName }, gate.User, ct), ct);
            return result.Message;
        });

    /// <summary>Readable preview: the file, its lines (+ added, - removed), the name to have typed if there is one, then the identifier.</summary>
    private static string Describe(ReverseProxySitePreviewDto preview)
    {
        var text = new StringBuilder();
        foreach (var file in preview.Files)
        {
            text.AppendLine(F(Messages.Mcp_ProxySite_Preview, file.File, preview.PreviewId));
            foreach (var line in file.Lines)
                text.Append(line.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " }).AppendLine(line.Text);
        }

        if (preview.ConfirmName is { } name)
            text.AppendLine(F(Messages.Error_ProxySite_ConfirmName, name));
        return text.ToString();
    }
}
