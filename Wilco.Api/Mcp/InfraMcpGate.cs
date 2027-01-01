using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.RateLimiting;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using ModelContextProtocol;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     API action whose checks an infrastructure MCP tool takes over: its roles (<see cref="AuthorizeAttribute" /> of the
///     controller and of the action), its function and its scope (<see cref="FunctionAttribute" />), its rate limit (<see cref="EnableRateLimitingAttribute" />).
///     The tool then calls the same service as the action; a test checks that each tool carries one.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class McpMirrorAttribute(Type controller, string action) : Attribute
{
    public Type Controller { get; } = controller;
    public string Action { get; } = action;

    public MethodInfo Method => field ??= Controller.GetMethod(Action, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                          ?? throw new InvalidOperationException($"Action {Controller.Name}.{Action} introuvable");

    public IEnumerable<AuthorizeAttribute> Gates =>
        Controller.GetCustomAttributes<AuthorizeAttribute>(true).Concat(Method.GetCustomAttributes<AuthorizeAttribute>(true));

    /// <summary>
    ///     The tool reads the whole datacenter (nodes, storages) whereas the mirrored action opens to "something inside": check on the
    ///     whole datacenter, never more open than the action (otherwise get_backup_storage would be readable by a restricted key).
    /// </summary>
    public bool WholeDatacenter { get; set; }

    public FunctionAttribute? Function =>
        (Method.GetCustomAttribute<FunctionAttribute>() ?? Controller.GetCustomAttribute<FunctionAttribute>()) is { } function
        && WholeDatacenter && function.Check == FunctionCheck.InDatacenter
            ? new FunctionAttribute(function.Function) { Check = FunctionCheck.Datacenter, DatacenterRoute = function.DatacenterRoute, Or = function.Or }
            : Method.GetCustomAttribute<FunctionAttribute>() ?? Controller.GetCustomAttribute<FunctionAttribute>();

    public string? RateLimit => (Method.GetCustomAttribute<EnableRateLimitingAttribute>() ?? Controller.GetCustomAttribute<EnableRateLimitingAttribute>())?.PolicyName;

    /// <summary>
    ///     Token refusal carried by the action or by its controller, like the API filter (<see cref="NotByTokenAttribute.OnActionExecuting" />):
    ///     the controller's one first (its filters run before those of the action), and a "writes only" refusal lets a read through.
    /// </summary>
    public NotByTokenAttribute? TokenRefusal =>
        new[] { Controller.GetCustomAttribute<NotByTokenAttribute>(), Method.GetCustomAttribute<NotByTokenAttribute>() }
            .FirstOrDefault(r => r is not null && (!r.WritesOnly || ApiTokenScopeMap.IsWrite(Method)));

    /// <summary>The action is closed to tokens (<see cref="TokenRefusal" />): the tool is hidden and refused, with the API's message.</summary>
    public bool NotByToken => TokenRefusal is not null;

    /// <summary>These roles pass each <see cref="AuthorizeAttribute" /> of the action (at least one role of its list): the call as well as the tool list.</summary>
    public bool AllowsRoles(IEnumerable<string> roles)
    {
        var held = roles as IReadOnlyCollection<string> ?? [.. roles];
        return Gates.Where(g => !string.IsNullOrWhiteSpace(g.Roles))
            .All(g => g.Roles!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(r => held.Contains(r, StringComparer.Ordinal)));
    }
}

/// <summary>
///     What a tool targets: the datacenter (or the PBS server), the VM if there is one, the PBS datastore if there is one (route values of the
///     mirrored action; a PBS tool thus goes through the same PBS scope check as the screen). The node: an action
///     checked on a node is then checked on that node, as in the API (node member of an object group); without it, on the whole datacenter.
///     The tool (the "tool" route of the Tools): a key restricted to one tool ("tool.onboot:w") only opens that one, as in the API.
/// </summary>
internal sealed record McpTarget(string DatacenterId, int? VmId = null, string? Store = null, string? Node = null, string? Tool = null);

/// <summary>
///     Action that requires arming on a production datacenter: its identifier (TokenArmingRules), the VM or the name, the target node.
///     On a PBS server (<see cref="TokenArmingTarget.Pbs" />): <see cref="Datacenter" /> is the server, armed as on screen; on a client
///     (<see cref="TokenArmingTarget.Client" />): the client's datacenter, and <see cref="TargetId" /> its code.
///     <see cref="Content" />: exact command of a free command; its approval covers it alone, once.
/// </summary>
internal sealed record McpGesture(DatacenterRecord Datacenter, string Gesture, int? VmId, string? Name = null, string? TargetNode = null,
    TokenArmingTarget Kind = TokenArmingTarget.Datacenter, string? TargetId = null, string? Content = null);

/// <summary>The tool did nothing: the arming is requested, or already pending; the text gives the link to have clicked.</summary>
internal sealed class McpArmingNeededException(string message) : Exception(message);

/// <summary>
///     Checks of the infrastructure MCP tools, the same as those of the screen and of the API: server open, roles and function
///     of the token's person on the target (refusals audited), rate limit of the mirrored action (strict or bulk), then arming as in the UI.
///     A test datacenter, or one already armed, lets the action through; a production datacenter requires arming through a link the person clicks
///     (<see cref="TokenArmingService" />), and the tool, called again after approval, acts under that approval only (<see cref="IArmingService.EnterToolGrant" />).
///     The veto of ProxmoxClient.SendAsync remains the final authority: an arming refusal raised by the service becomes the same request.
/// </summary>
internal sealed class InfraMcpGate(
    FunctionGuard functions,
    ICurrentUserAccessor users,
    IArmingService arming,
    TokenArmingService requests,
    IInventoryService inventory,
    IDatacenterService datacenters,
    IHealthService health,
    ISettingsService settings,
    IAuditService audit,
    IHttpContextAccessor http,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    McpRateLimits limits,
    TimeProvider time,
    IApiTokenMandates? mandates = null)
{
    public AppUser User => users.Current;

    /// <summary>Datacenter of the person by identifier, name, number or URL name; null if it is none (no refusal, no trace).</summary>
    public async Task<DatacenterDto?> FindDatacenterAsync(string datacenter, CancellationToken ct) =>
        InfraMcpRules.FindDatacenter(await datacenters.GetAllAsync(User, ct), datacenter);

    /// <summary>Refusal of what opens a VM, without the right of a free command there (<see cref="GuestCommandRight" />); null: the right is held.</summary>
    public ApiException? GuestCommandRefusal(IAccessContext access, GuestContext guest) => access.GuestCommandRefusal(http.HttpContext, guest);

    /// <summary>
    ///     Datacenter visible to the person, by identifier, name or number ("1"): a datacenter outside their scope is unknown to them,
    ///     as in the API.
    /// </summary>
    /// <param name="datacenter">Identifier, name or number given to the tool.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="writingTool">
    ///     Tool that modifies (action): a datacenter that does not exist for the person leaves a trace (access denied), like a write of
    ///     the API on a datacenter outside their scope.
    /// </param>
    public async Task<DatacenterDto> DatacenterAsync(string datacenter, CancellationToken ct, string? writingTool = null)
    {
        var all = await datacenters.GetAllAsync(User, ct);
        if (InfraMcpRules.FindDatacenter(all, datacenter) is { } found)
            return found;
        var message = F(Messages.Error_Datacenter_NotFound, datacenter.Trim());
        if (writingTool is not null)
            await audit.LogAsync(User, AuditActions.AccessDenied, AuditEntityTypes.Security, $"MCP {writingTool}",
                new AuditContext { Success = false, Detail = "HTTP 404 — " + AuditDetail.Of(nameof(Messages.AuditText_McpDatacenterOutOfScope), message) });
        throw new McpException(message);
    }

    /// <summary>
    ///     Action refused before its target is checked: targeted object unknown to the person (job, move, planned deletion),
    ///     or name retyped wrong when the target is only read after it. Refusal traced (access denied) under <c>MCP outil</c>, like a datacenter outside
    ///     their scope (<see cref="DatacenterAsync" />): every refused action leaves a trace.
    /// </summary>
    /// <param name="tool">Name of the MCP tool.</param>
    /// <param name="status">HTTP code of the mirrored action (404: unknown; 400: name retyped wrong).</param>
    /// <param name="message">Refusal returned to the tool.</param>
    /// <returns>The error for the tool to throw.</returns>
    public async Task<McpException> RefusedAsync(string tool, int status, string message)
    {
        // Reading an unknown object: not an access denied, as in the API (nothing is traced), otherwise the audit Summary fills up.
        if (status == StatusCodes.Status404NotFound && McpToolVisibility.IsReadOnly(tool))
            return new McpException(message);
        // A name retyped wrong or a refused value (400) is a "Paramètre refusé", not an access denied.
        var action = status == StatusCodes.Status400BadRequest ? AuditActions.ParameterRefused : AuditActions.AccessDenied;
        await audit.LogAsync(User, action, AuditEntityTypes.Security, $"MCP {tool}",
            new AuditContext { Success = false, Detail = string.Create(CultureInfo.InvariantCulture, $"HTTP {status} — {message}") });
        return new McpException(message);
    }

    /// <summary>The target of a Health item is a visible PBS server (not a datacenter): no MCP action, clear refusal without security audit.</summary>
    public async Task<bool> IsPbsTargetAsync(string target, CancellationToken ct) =>
        (await health.GetLastAsync(User, ct)).Sections.Any(s => s.Kind == HealthSectionKind.Pbs && string.Equals(s.Id, target, StringComparison.Ordinal));

    /// <summary>Limit of the call's key (rights, object groups); null: none.</summary>
    public KeyLimit? Key => http.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context)?.Key : null;

    /// <summary>
    ///     The key (read-only, or restricted) removes a role that its person has: the key is the cause, not the administrator.
    ///     Only read on a refusal (person's roles computed as for <see cref="WhyHiddenAsync" />).
    /// </summary>
    private async Task<bool> KeyDropsRoleAsync(McpMirrorAttribute mirror, CancellationToken ct)
    {
        if (http.HttpContext is not { } context || WilcoClaimsTransformation.InputsOf(context) is not { Key: not null } inputs
                                                || context.RequestServices.GetService<IAccessResolver>() is not { } resolver)
            return false;
        var (owner, _) = await resolver.PersonAccessAsync(inputs, ct);
        return mirror.AllowsRoles(owner);
    }

    /// <summary>Why this tool is hidden from this token (<see cref="McpToolVisibility.Why" />).</summary>
    public async Task<string> WhyHiddenAsync(string tool, CancellationToken ct)
    {
        // Restricted key (rights, object groups): the person's roles without the key tell whether it is the key that hides the tool.
        IReadOnlyCollection<string>? owner = null;
        IReadOnlyList<AccessGrant>? ownerAccess = null;
        if (http.HttpContext is { } context && WilcoClaimsTransformation.InputsOf(context) is { Key: not null } inputs
                                            && context.RequestServices.GetService<IAccessResolver>() is { } resolver)
        {
            // Person's rights computed as at request time (token roles, groups), not the preview of the Permissions page.
            (owner, ownerAccess) = await resolver.PersonAccessAsync(inputs, ct);
        }

        return McpToolVisibility.Why(tool, User.Roles, ApiTokenScopeMap.Grants(http.HttpContext), owner,
            http.HttpContext?.RequestServices.GetService<IAccessContext>()?.Current?.Grants, ownerAccess, Key?.Groups() is not null);
    }

    /// <summary>Roles and function of the mirrored action on the target (refusals audited, 404 for what the person does not see), rate limit of the action.</summary>
    public async Task CheckAsync(McpMirrorAttribute mirror, McpTarget target, string tool, bool writes, CancellationToken ct)
    {
        if (!settings.GetBoolean(ApiTokenSettings.McpEnabled))
            throw new McpException(Messages.Error_Mcp_Disabled);
        var user = User;
        if (mirror.TokenRefusal is { } closed)
            await DenyAsync(tool, closed.Refusal);
        // Restricted token: the domain and level of the mirrored action must be open to it. Before the roles: a read-only
        // key also removes the write role, and the refusal said "ask an administrator for it" instead of "the key does not have this right".
        if (!ApiTokenScopeMap.AllowsAction(ApiTokenScopeMap.Grants(http.HttpContext), mirror.Controller, mirror.Method, target.Tool))
            await DenyAsync(tool, Messages.Error_ApiToken_Scope);
        if (!mirror.AllowsRoles(user.Roles))
            await DenyAsync(tool, await KeyDropsRoleAsync(mirror, ct) ? Messages.Error_ApiToken_Scope : Messages.Error_Mcp_RoleMissing);

        if (mirror.Function is { } function)
        {
            var check = CheckOf(function, target);
            if (check.Check != FunctionCheck.Role)
                await functions.CheckAsync(check, name => Route(target, name), $"MCP {tool}", ct);
        }

        if (writes && !limits.TryAcquire(mirror.RateLimit, user))
        {
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, $"MCP {tool}",
                new AuditContext { Success = false, Detail = "HTTP 429 — " + AuditDetail.Of(nameof(Messages.AuditText_McpRate), mirror.RateLimit) });
            throw new McpException(Messages.Error_Mcp_RateLimited);
        }
    }

    /// <summary>
    ///     Arming of the actions before acting: all open (test datacenter, person armed, current approval of this token) → the approvals to
    ///     carry during the action; otherwise nothing is done and the link of each request (created, or already pending) is returned. An approval
    ///     is used up here, for this call. <paramref name="refused" />: after a refusal of the veto on an action exempt from arming, whose mandate has
    ///     already been read there.
    /// </summary>
    private async Task<IReadOnlyList<(DatacenterRecord Datacenter, DateTimeOffset Until)>> ArmAsync(IReadOnlyList<McpGesture> gestures, CancellationToken ct,
        bool refused = false)
    {
        var granted = new List<(DatacenterRecord, DateTimeOffset)>();
        var waiting = new List<TokenArmingRequestDto>();
        var missing = new List<McpGesture>();
        var byMandate = new List<McpGesture>();
        var once = new List<(McpGesture Gesture, long Request, DateTimeOffset Until)>();
        foreach (var gesture in gestures)
        {
            var user = User;
            if (arming.IsArmed(user.ArmingId, gesture.Datacenter))
                continue;
            var found = await requests.FindForToolAsync(gesture.Datacenter, gesture.Gesture, gesture.VmId, gesture.Name, gesture.TargetNode, user, ct,
                gesture.Kind, gesture.TargetId, gesture.Content);
            if (found is { State: TokenArmingState.Granted, GrantedUntil: { } until })
            {
                once.Add((gesture, found.Id, until));
                continue;
            }

            // Current mandate of the key on this action and this target: this single call goes through without asking anything. Only decided here: the
            // mandate is only counted and audited (with its number) if no other action of the call remains to be armed.
            if (!refused && gesture.Kind == TokenArmingTarget.Datacenter && mandates is not null
                                                              && await mandates.CoversAsync(user, gesture.Datacenter, gesture.Gesture, gesture.VmId, ct))
            {
                byMandate.Add(gesture);
                continue;
            }

            if (found is not null)
                waiting.Add(found);
            else
                missing.Add(gesture);
        }

        // Approval used up right here, before the action runs (one approval may cover several VMs of this call); used by a simultaneous call in the
        // meantime, the action is requested again.
        if (waiting.Count == 0 && missing.Count == 0)
            foreach (var request in once.GroupBy(o => o.Request))
                if (await requests.UseOnceAsync(request.Key, User, ct))
                    granted.AddRange(request.Select(o => (o.Gesture.Datacenter, o.Until)));
                else
                    missing.AddRange(request.Select(o => o.Gesture));

        if (waiting.Count == 0 && missing.Count == 0)
            foreach (var gesture in byMandate)
                if (await mandates!.UseAsync(User, gesture.Datacenter, gesture.Gesture, gesture.VmId, ct) is not null)
                    granted.Add((gesture.Datacenter, time.GetUtcNow().AddMinutes(Math.Max(1, settings.GetInteger(ApiTokenSettings.ArmingGrantMinutes)))));
                else
                    // Mandate lapsed between the decision and the use: this action is requested like the others.
                    missing.Add(gesture);

        // Same action on several VMs of a datacenter (create_snapshots): a single request, a single link, for all these VMs.
        foreach (var group in missing.GroupBy(g => (g.Datacenter.Id, g.Gesture, g.TargetNode, OnVm: g.VmId is not null, g.Kind, g.TargetId, g.Content)))
            waiting.Add(await RequestAsync([.. group], ct));

        if (waiting.Count > 0 && McpArmingCall.Current is { } call)
            call.Waiting = waiting;
        // Arming to be requested, nothing is done: the accepted preview will be reused on the callback with the same parameters.
        if (waiting.Count > 0)
            McpPreviewRules.ReleaseCurrent();
        return waiting.Count == 0
            ? granted
            : throw new McpArmingNeededException(InfraMcpRules.ArmingNeeded(waiting.Select(w => (w, Link(w))).ToList(), time.GetLocalNow().Offset));
    }

    /// <summary>
    ///     Action armed then run, under the approvals found (set right here: a context set in a called asynchronous method would not come back
    ///     to the caller). An approval covers this exact call (<see cref="McpArmingCall.Content" />), once. Action exempt from arming on screen
    ///     (<paramref name="armFirst" /> false): under its approval if it has one; otherwise a refusal of the veto on its first write becomes its arming
    ///     request, nothing is done. Refusal once an armed action has started (approval ended in the meantime): returned as is, part of the action
    ///     may be done and its preview is not given back.
    /// </summary>
    public async Task<T> RunArmedAsync<T>(IReadOnlyList<McpGesture> gestures, Func<Task<T>> action, CancellationToken ct, bool armFirst = true)
    {
        gestures = [.. gestures.Select(g => g with { Content = g.Content ?? McpArmingCall.Current?.Content })];
        var grants = armFirst || await AllGrantedAsync(gestures, ct) ? await ArmAsync(gestures, ct) : [];
        var user = User;
        var scopes = grants.Select(g => arming.EnterToolGrant(user.ArmingId, g.Datacenter, g.Until)).ToList();
        try
        {
            McpPreviewRules.StartCurrent();
            return await action();
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.DatacenterLocked && gestures.Count > 0)
        {
            if (!armFirst && grants.Count == 0)
                await ArmAsync(gestures, ct, refused: true);
            throw new McpException(ex.Message, ex);
        }
        finally
        {
            for (var i = scopes.Count - 1; i >= 0; i--)
                scopes[i].Dispose();
        }
    }

    /// <summary>Does each action that still needs arming have its approval, not used yet?</summary>
    private async Task<bool> AllGrantedAsync(IReadOnlyList<McpGesture> gestures, CancellationToken ct)
    {
        var found = false;
        foreach (var gesture in gestures.Where(g => !arming.IsArmed(User.ArmingId, g.Datacenter)))
        {
            if (await requests.FindForToolAsync(gesture.Datacenter, gesture.Gesture, gesture.VmId, gesture.Name, gesture.TargetNode, User, ct, gesture.Kind,
                    gesture.TargetId, gesture.Content) is not { State: TokenArmingState.Granted })
                return false;
            found = true;
        }

        return found;
    }

    /// <summary>VM of the target (re-read: the node changes after a migration), 404 outside the scope as in the API.</summary>
    public Task<GuestContext> GuestAsync(string datacenterId, int vmId, CancellationToken ct) => inventory.FindGuestAsync(datacenterId, vmId, ct);

    /// <summary>
    ///     New arming request for this action (on one or several VMs): one must be able to arm this datacenter (roles and function of the request in the API);
    ///     notified with the link of its page, audited under its number.
    /// </summary>
    private async Task<TokenArmingRequestDto> RequestAsync(IReadOnlyList<McpGesture> same, CancellationToken ct)
    {
        var gesture = same[0];
        // Datacenter: roles and function of the request in the API. PBS or client: the tool has already passed the check of its action on this
        // target; whoever approves must be able to arm this server or this client (TokenArmingService). New client: the same, a client operator
        // may deploy without being able to arm the datacenter themselves.
        if (gesture.Kind == TokenArmingTarget.Datacenter && gesture.Gesture != TokenArmingRules.ClientDeploy)
        {
            var mirror = new McpMirrorAttribute(typeof(TokenArmingController), nameof(TokenArmingController.CreateAsync));
            await CheckAsync(mirror, new McpTarget(gesture.Datacenter.Id), "request_arming", false, ct);
        }

        return await requests.CreateForToolAsync(gesture.Datacenter.Id, new TokenArmingRequestCreate
        {
            Gestures = [gesture.Gesture],
            VmIds = [.. same.Select(g => g.VmId).OfType<int>().Distinct()],
            Names = [.. same.Where(g => g.VmId is null || TokenArmingRules.FindGesture(g.Gesture) is { Named: true } or { WithContent: true }).Select(g => g.Name).OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)],
            TargetNode = gesture.Gesture == TokenArmingRules.Migrate ? gesture.TargetNode : null,
            Content = gesture.Content
        }, User, ct, gesture.Kind, gesture.TargetId);
    }

    /// <summary>Absolute link of the request's page: the configured public address, otherwise the one Claude uses to call /mcp.</summary>
    private string Link(TokenArmingRequestDto request)
    {
        var path = request.TargetKind switch
        {
            TokenArmingTarget.Pbs => AppLinks.PbsArmingRequest(request.DatacenterId, request.Id),
            TokenArmingTarget.Client => AppLinks.ClientArmingRequest(request.TargetId ?? "", request.Id),
            _ => AppLinks.ArmingRequest(request.DatacenterId, request.Id)
        };
        var root = publicAddress.Url is { Length: > 0 } configured
            ? configured
            : http.HttpContext?.Request is { } r ? $"{r.Scheme}://{r.Host}{r.PathBase}" : null;
        return NotificationFormat.AbsoluteLink(root, path) ?? path;
    }

    private async Task DenyAsync(string tool, string message)
    {
        await audit.LogAsync(User, AuditActions.AccessDenied, AuditEntityTypes.Security, $"MCP {tool}",
            new AuditContext { Success = false, Detail = $"HTTP 403 — {message}" });
        throw new McpException(message);
    }

    /// <summary>
    ///     Check of a tool: that of the mirrored action; bulk action (function checked VM by VM by its controller): the same function on
    ///     the targeted VM; action of a node: on the node when the tool carries it, otherwise the whole datacenter as before
///     (never more open).
    /// </summary>
    internal static FunctionAttribute CheckOf(FunctionAttribute function, McpTarget target) => function.Check switch
    {
        FunctionCheck.Role when target.VmId is not null => new FunctionAttribute(function.Function) { Check = FunctionCheck.Guest },
        FunctionCheck.Node when target.Node is null || function.OsdRoute is not null => new FunctionAttribute(function.Function)
        {
            Check = FunctionCheck.Datacenter, DatacenterRoute = function.DatacenterRoute, Or = function.Or, WholeDatacenterReaders = function.WholeDatacenterReaders
        },
        _ => function
    };

    private static string Route(McpTarget target, string name) => name switch
    {
        "datacenterId" or "id" => target.DatacenterId,
        "vmId" when target.VmId is { } vmId => vmId.ToString(CultureInfo.InvariantCulture),
        "store" when target.Store is { } store => store,
        "node" when target.Node is { } node => node,
        _ => throw new InvalidOperationException($"Valeur « {name} » absente de la cible de l'outil MCP")
    };
}

/// <summary>
///     Rate limit of the MCP tools that modify: per person and per minute, the same limit as their action in the API ("strict" or "bulk",
///     securite.debit.* settings), read when each person's limiter is created as in the API (restart required).
/// </summary>
internal sealed class McpRateLimits(ISettingsService settings) : IDisposable
{
    private readonly Lazy<PartitionedRateLimiter<string>> _Strict = new(() => Create(settings, SecuritySettings.RateLimitStrict));
    private readonly Lazy<PartitionedRateLimiter<string>> _Bulk = new(() => Create(settings, SecuritySettings.RateLimitBulk));

    public bool TryAcquire(string? policy, AppUser user)
    {
        var limiter = policy == "bulk" ? _Bulk.Value : _Strict.Value;
        using var lease = limiter.AttemptAcquire(user.Id);
        return lease.IsAcquired;
    }

    private static PartitionedRateLimiter<string> Create(ISettingsService settings, SettingDefinition permits) =>
        PartitionedRateLimiter.Create<string, string>(user => RateLimitPartition.GetFixedWindowLimiter(user, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = (int)Math.Max(1, settings.GetInteger(permits)), Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        }));

    public void Dispose()
    {
        if (_Strict.IsValueCreated)
            _Strict.Value.Dispose();
        if (_Bulk.IsValueCreated)
            _Bulk.Value.Dispose();
    }
}

/// <summary>Calling tool (name of its method): the API action it mirrors, and its MCP name (audit of refusals).</summary>
internal static class McpMirrors
{
    private static readonly ConcurrentDictionary<(Type Tools, string Method), McpMirrorAttribute> _Mirrors = new();
    private static readonly ConcurrentDictionary<(Type Tools, string Method), string> _Names = new();

    public static McpMirrorAttribute Of(Type tools, [CallerMemberName] string method = "") =>
        _Mirrors.GetOrAdd((tools, method), static key => key.Tools.GetMethod(key.Method)?.GetCustomAttribute<McpMirrorAttribute>()
                                                         ?? throw new InvalidOperationException($"Outil MCP {key.Tools.Name}.{key.Method} sans [McpMirror]"));

    public static string ToolName(Type tools, string method) =>
        _Names.GetOrAdd((tools, method),
            static key => key.Tools.GetMethod(key.Method)?.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()?.Name ?? key.Method);
}
