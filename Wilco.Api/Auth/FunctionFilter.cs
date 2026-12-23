using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Auth;

/// <summary>
///     Checks the function of an action on the scope targeted by its route (<see cref="FunctionAttribute" />): an operator of the pool
///     "acme" does not restart a VM of another pool by knowing its VMID. What the person does not see at all answers 404 (nothing
///     is revealed); what they see without having the function answers 403, with the missing function. In "view as", it is the rights
///     of the person viewed. Each 403 refusal, and the 404 of a function that changes something, is recorded in the audit (access denied).
///     The check itself is <see cref="FunctionGuard" />, shared with the tools of the MCP server.
/// </summary>
internal sealed class FunctionFilter(FunctionGuard guard) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (Find(context.ActionDescriptor) is { Check: not FunctionCheck.Role } found)
        {
            var request = context.HttpContext.Request;
            var attribute = found.Query is { } query ? found.ForQuery(request.Query[query].ToString()) : found;
            await guard.CheckAsync(attribute, name => Route(context, name), $"{request.Method} {request.Path}", context.HttpContext.RequestAborted,
                !Middleware.SecurityAuditMiddleware.IsQuiet(request.Path));
        }

        await next();
    }

    private static readonly ConcurrentDictionary<(Type Controller, MethodInfo Action), FunctionAttribute?> _Found = new();

    /// <summary>Attribute of the action, otherwise that of the controller (read once per action).</summary>
    internal static FunctionAttribute? Find(Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor descriptor) =>
        descriptor is ControllerActionDescriptor action
            ? _Found.GetOrAdd((action.ControllerTypeInfo, action.MethodInfo), static key =>
                key.Action.GetCustomAttributes(typeof(FunctionAttribute), true).OfType<FunctionAttribute>().FirstOrDefault()
                ?? key.Controller.GetCustomAttributes(typeof(FunctionAttribute), true).OfType<FunctionAttribute>().FirstOrDefault())
            : null;

    private static string Route(ActionExecutingContext context, string name) =>
        context.RouteData.Values.TryGetValue(name, out var value) && value?.ToString() is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"Paramètre de route « {name} » absent : [Function] mal déclaré sur {context.ActionDescriptor.DisplayName}");
}

/// <summary>
///     Check of a function on a scope (<see cref="FunctionAttribute" />: all, a datacenter, a VM), for an API action
///     (<see cref="FunctionFilter" />, values of its route) or an MCP server tool (same values, given by the tool). 404 for what the
///     person does not see, 403 for a missing function; the refusal is recorded (access denied) under <c>target</c>.
/// </summary>
internal sealed class FunctionGuard(IAccessContext access, IInventoryService inventory, IAuditService audit, ICurrentUserAccessor users, IPbsScope pbs,
    Data.IPbsServerRepository pbsServers, IServiceProvider? services = null)
{
    /// <summary>
    ///     Checks the function; <paramref name="route" /> gives the datacenter and the VMID named by the attribute; <paramref name="audited" /> false:
    ///     refusal not recorded (advance reading, <see cref="Middleware.SecurityAuditMiddleware.IsQuiet" />).
    /// </summary>
    public async Task CheckAsync(FunctionAttribute attribute, Func<string, string> route, string target, CancellationToken ct, bool audited = true)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(route);
        try
        {
            await CheckCoreAsync(attribute, route, ct);
        }
        catch (ApiException ex) when (audited && (ex.StatusCode == StatusCodes.Status403Forbidden
                                      || (ex.StatusCode == StatusCodes.Status404NotFound && TracesUnknownTarget(attribute.Function))))
        {
            await AuditAsync(target, attribute, ex);
            throw;
        }
    }

    /// <summary>
    ///     Function for which an attempt on an out-of-scope object (404) leaves a trace: those that change something, and arming
    ///     (arming, or requesting the arming of a datacenter one does not see, opens the way to writes).
    /// </summary>
    internal static bool TracesUnknownTarget(string function) =>
        function == Capabilities.Arming || FunctionCatalog.Find(function)?.Writes == true;

    /// <summary>
    ///     Can the function pass <see cref="CheckAsync" /> somewhere with these rights? False when nothing opens it: function given
    ///     nowhere, or check on the whole datacenter (or "all") that no right covers; the list of MCP tools hides it, as
    ///     the call refuses it (key
    ///     narrowed to an object group). A member node opens a node check; the other function (<see cref="FunctionAttribute.Or" />) too.
    /// </summary>
    internal static bool MayPass(FunctionAttribute attribute, IReadOnlyList<AccessGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        var scope = AccessScope.Of(grants, attribute.Function);
        var or = attribute.Or is { } other ? AccessScope.Of(grants, other) : AccessScope.Nothing;
        return attribute.Check switch
        {
            FunctionCheck.Everything => scope.IsEverything || or.IsEverything,
            // The MCP tool of an OSD is checked on the whole datacenter (InfraMcpGate.CheckOf): a member node does not open it.
            FunctionCheck.Datacenter or FunctionCheck.Node =>
                scope.CoversSomeDatacenter(attribute is { Check: FunctionCheck.Node, OsdRoute: null }) || or.CoversSomeDatacenter(),
            FunctionCheck.InDatacenter => !scope.IsEmpty || !or.IsEmpty,
            FunctionCheck.Guest => !scope.IsEmpty || or.IsEverything
                                   || (attribute.WholeDatacenterReaders && AccessScope.Of(grants, Capabilities.Infrastructure).CoversSomeDatacenter()),
            _ => true
        };
    }

    private async Task CheckCoreAsync(FunctionAttribute attribute, Func<string, string> route, CancellationToken ct)
    {
        var grants = access.Current?.Grants ?? [];
        var scope = AccessScope.Of(grants, attribute.Function);
        if (scope.IsEverything)
            return;
        // Other function on "all" (state of the Prometheus collection: read-only admin or settings admin).
        if (attribute is { Check: FunctionCheck.Everything, Or: { } everywhere } && AccessScope.Of(grants, everywhere).IsEverything)
            return;
        if (attribute.Or is { } or && attribute.Check is FunctionCheck.Datacenter or FunctionCheck.InDatacenter or FunctionCheck.Guest)
        {
            // Other function that opens the action, at the same place (the service then decides what each one allows); on a VM: "all" only.
            var alternative = AccessScope.Of(grants, or);
            if (alternative.IsEverything || (attribute.Check != FunctionCheck.Guest && (attribute.Check == FunctionCheck.Datacenter
                    ? alternative.CoversDatacenter(route(attribute.DatacenterRoute))
                    : alternative.TouchesDatacenter(route(attribute.DatacenterRoute)))))
                return;
        }

        var label = FunctionCatalog.Find(attribute.Function)?.Label ?? attribute.Function;
        if (attribute.Check is FunctionCheck.Pbs or FunctionCheck.InPbs or FunctionCheck.AnyPbs)
        {
            await CheckPbsAsync(attribute, route, label, ct);
            return;
        }

        var check = attribute.Check;
        if (check == FunctionCheck.Node)
        {
            // Node that is a member of an object group: this node only; node of an OSD not found: the whole datacenter, as before.
            if (await NodeOfAsync(attribute, route, ct) is { } node)
            {
                await CheckNodeAsync(scope, grants, label, route(attribute.DatacenterRoute), node, ct);
                return;
            }

            check = FunctionCheck.Datacenter;
        }

        if (check == FunctionCheck.Everything)
            throw ApiException.Forbidden(Denied(label, Messages.Roles_Scope_Everything));

        var read = AccessScope.Of(grants, Capabilities.Infrastructure);
        var datacenterId = route(attribute.DatacenterRoute);
        if (check == FunctionCheck.Guest)
        {
            if (!int.TryParse(route(attribute.VmIdRoute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var vmId))
                throw ApiException.Validation(Messages.Error_Validation_Data);
            if (!read.TouchesDatacenter(datacenterId) && !scope.TouchesDatacenter(datacenterId))
                throw DatacenterNotFound(datacenterId);

            // Host vulnerabilities: a node is stored under a negative number; only readers of the whole datacenter get access to it.
            if (attribute.WholeDatacenterReaders && HostSoftwareRules.IsNode(vmId))
            {
                if (!read.CoversDatacenter(datacenterId))
                    throw DatacenterNotFound(datacenterId);
                return;
            }

            var guest = await inventory.FindGuestAsync(datacenterId, vmId, ct);
            if (scope.CoversGuest(datacenterId, vmId, guest.Guest.Pool) || (attribute.WholeDatacenterReaders && read.CoversDatacenter(datacenterId)))
                return;
            if (!read.CoversGuest(datacenterId, vmId, guest.Guest.Pool))
                throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, guest.Datacenter.Name));
            throw ApiException.Forbidden(Denied(label, F(Messages.Roles_Scope_Guest, guest.DisplayName)));
        }

        var allowed = check == FunctionCheck.Datacenter ? scope.CoversDatacenter(datacenterId) : scope.TouchesDatacenter(datacenterId);
        if (allowed)
            return;
        if (!read.TouchesDatacenter(datacenterId) && !scope.TouchesDatacenter(datacenterId))
            throw DatacenterNotFound(datacenterId);

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        throw ApiException.Forbidden(Denied(label, F(check == FunctionCheck.Datacenter ? Messages.Roles_Scope_Datacenter : Messages.Roles_Scope_InDatacenter, datacenter.Name)));
    }

    /// <summary>Function on a node (<see cref="NodeMemberRules.Decide" />): 404 for what the person does not see, 403 otherwise.</summary>
    private async Task CheckNodeAsync(AccessScope scope, IReadOnlyList<AccessGrant> grants, string label, string datacenterId, string node, CancellationToken ct)
    {
        var read = AccessScope.Of(grants, Capabilities.Infrastructure);
        var verdict = NodeMemberRules.Decide(scope, read, datacenterId, node);
        if (verdict == NodeAccessVerdict.Allowed)
            return;
        if (verdict == NodeAccessVerdict.DatacenterHidden)
            throw DatacenterNotFound(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (verdict == NodeAccessVerdict.NodeHidden)
            // Never the typed input, a non-existent node answers the same (NodeService.ResolveAsync).
            throw ApiException.NotFound(F(Messages.Noeuds_Error_NotFoundOrHidden, datacenter.Name));
        throw ApiException.Forbidden(Denied(label, read.CoversNode(datacenterId, node)
            ? F(Messages.Roles_Scope_Node, node, datacenter.Name)
            : F(Messages.Roles_Scope_Datacenter, datacenter.Name)));
    }

    /// <summary>Targeted node: that of the route, or the one carrying the OSD of the route (read from Ceph without restriction); null if not found.</summary>
    private async Task<string?> NodeOfAsync(FunctionAttribute attribute, Func<string, string> route, CancellationToken ct)
    {
        if (attribute.OsdRoute is not { } osdRoute)
            return route(attribute.NodeRoute);
        if (!int.TryParse(route(osdRoute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var osdId)
            || services?.GetService(typeof(ICephService)) is not ICephService ceph)
            return null;
        try
        {
            using (access.Unrestricted())
                return NodeMemberRules.OsdNode(await ceph.GetOverviewAsync(route(attribute.DatacenterRoute), false, ct), osdId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ceph unreadable: the check falls back to the whole datacenter (never more open).
            return null;
        }
    }

    /// <summary>
    ///     PBS server: the whole server or datastore of the route (<see cref="FunctionCheck.Pbs" />), or something inside it
    ///     (<see cref="FunctionCheck.InPbs" />). What the person cannot reach at all in this server (function or PBS reading): 404;
    ///     what they see in it without the requested scope: 403.
    /// </summary>
    private async Task CheckPbsAsync(FunctionAttribute attribute, Func<string, string> route, string label, CancellationToken ct)
    {
        if (attribute.Check == FunctionCheck.AnyPbs)
        {
            // Function given somewhere (server, datastore, datacenter): the list is filtered by the service; nowhere: refusal recorded.
            if (!AccessScope.Of(access.Current?.Grants ?? [], attribute.Function).IsEmpty)
                return;
            throw ApiException.Forbidden(Denied(label, Messages.Roles_Scope_PbsAnywhere));
        }

        var serverId = route(attribute.PbsRoute);
        var store = attribute.StoreRoute is { } storeRoute ? route(storeRoute) : null;
        var reach = await pbs.ReachAsync(attribute.Function, ct);
        var allowed = (attribute.Check, store) switch
        {
            (FunctionCheck.Pbs, null) => reach.CoversServer(serverId),
            (FunctionCheck.Pbs, _) => reach.CoversDatastore(serverId, store),
            (_, null) => reach.TouchesServer(serverId),
            _ => reach.TouchesDatastore(serverId, store)
        };
        if (allowed)
            return;
        var read = attribute.Function == Capabilities.Pbs ? reach : await pbs.ReachAsync(Capabilities.Pbs, ct);
        if (!reach.TouchesServer(serverId) && !read.TouchesServer(serverId))
            throw ApiException.NotFound(F(Messages.Error_Pbs_NotFound, serverId));
        var name = (await pbsServers.GetAsync(serverId, ct))?.Name ?? serverId;
        throw ApiException.Forbidden(Denied(label, store is null
            ? F(Messages.Roles_Scope_PbsServer, name)
            : F(Messages.Roles_Scope_PbsDatastore, store, name)));
    }

    /// <summary>
    ///     Refusal recorded as an access denied (the error handler then answers): the missing function (403), or the operation attempted on
    ///     an object outside any scope of the person (404: an operator targeting a VM of another pool leaves a trace).
    /// </summary>
    private Task AuditAsync(string target, FunctionAttribute attribute, ApiException refusal)
    {
        var label = FunctionCatalog.Find(attribute.Function)?.Label ?? attribute.Function;
        var details = refusal.StatusCode == StatusCodes.Status404NotFound
            ? $"HTTP 404 — « {label} » sur un objet hors du périmètre de la personne (répondu comme inconnu) : {refusal.Message}"
            : $"HTTP 403 — {refusal.Message}";
        return audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Security, target,
            new AuditContext { Success = false, Details = details });
    }

    private static string Denied(string label, string scope) => F(Messages.Roles_Error_FunctionDenied, label, scope);

    /// <summary>Datacenter outside any scope of the person: unknown to them (same answer as a datacenter that does not exist).</summary>
    private static ApiException DatacenterNotFound(string datacenterId) =>
        ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));
}
