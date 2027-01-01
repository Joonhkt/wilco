using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Infrastructure tools shown according to the token's rights: a tool is only listed if the token's person has the roles of
///     the API action it mirrors (<see cref="McpMirrorAttribute" />). A read-only token therefore sees no write tool, and
///     an action closed to tokens (<see cref="NotByTokenAttribute" />, on the action or its controller) shows none; calling a hidden tool
///     directly is still refused by <see cref="InfraMcpGate.CheckAsync" />.
/// </summary>
internal static class McpToolVisibility
{
    private static readonly Lazy<IReadOnlyDictionary<string, McpMirrorAttribute>> _Mirrors = new(() =>
        McpToolClasses.Infra
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => (Tool: m.GetCustomAttribute<McpServerToolAttribute>()?.Name, Mirror: m.GetCustomAttribute<McpMirrorAttribute>()))
            .Where(x => x.Tool is not null && x.Mirror is not null)
            .ToDictionary(x => x.Tool!, x => x.Mirror!, StringComparer.Ordinal));

    private static readonly Lazy<IReadOnlySet<string>> _Names = new(() =>
        McpToolClasses.All.SelectMany(ToolNames).ToHashSet(StringComparer.Ordinal));

    // Lab tools, served by the same /mcp: no mirrored action, guarded by the roles of their class (UseLabo).
    private static readonly Lazy<IReadOnlySet<string>> _LaboNames = new(() => ToolNames(typeof(LaboMcpTools)).ToHashSet(StringComparer.Ordinal));

    // Read tools (ReadOnly): a "not found" that they return is not an access denied.
    private static readonly Lazy<IReadOnlySet<string>> _ReadOnly = new(() =>
        McpToolClasses.All.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()).Where(a => a is { ReadOnly: true, Name: not null }).Select(a => a!.Name!)
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>Read-only tool (ReadOnly annotation).</summary>
    public static bool IsReadOnly(string tool) => _ReadOnly.Value.Contains(tool);

    /// <summary>
    ///     Tool refused while the audit cannot be written: like the action it mirrors (<see cref="AuditWritableFilter" />); without a mirrored
    ///     action (lab), every tool that is not read-only.
    /// </summary>
    public static bool NeedsAudit(string tool) =>
        !IsReadOnly(tool) && (!_Mirrors.Value.TryGetValue(tool, out var mirror) || AuditWritableFilter.Applies(mirror.Method));

    private static IEnumerable<string> ToolNames(Type tools) =>
        tools.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name).OfType<string>();

    private static IReadOnlyList<string> RolesOf(string? list) => list?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>
    ///     Tool visible with these roles and these token rights (effective roles = person ∩ token, and domain and level of the mirrored
    ///     action opened by the token): a tool without a mirrored action (lab) keeps only its own checks.
    /// </summary>
    /// <remarks>
    ///     <paramref name="access" /> (effective rights of the call, those of a restricted key included): a tool that the check of its function
    ///     refuses everywhere (<see cref="FunctionGuard.MayPass" />, the same rule as at call time) is hidden; null: not looked at.
    /// </remarks>
    public static bool Visible(string tool, IEnumerable<string> roles, IReadOnlyCollection<string>? grants = null, IReadOnlyList<AccessGrant>? access = null) =>
        !_Mirrors.Value.TryGetValue(tool, out var mirror)
        || (!mirror.NotByToken && mirror.AllowsRoles(roles)
            && (TakesTool(mirror) ? ApiTokenScopes.Allows(grants, ApiTokenScopes.Tools, ApiTokenLevel.Write) : ApiTokenScopeMap.AllowsAction(grants, mirror.Controller, mirror.Method, null))
            && (access is null || mirror.Function is not { } function || FunctionGuard.MayPass(function, access)));

    /// <summary>
    ///     Tools action that names its tool in the route (preview, application): the call judges it on that tool, always at write
    ///     level (<c>tools:w</c> or <c>tool.&lt;id&gt;:w</c>); the list, which does not know the tool, asks for at least one of them.
    /// </summary>
    private static bool TakesTool(McpMirrorAttribute mirror) =>
        ApiTokenScopes.DomainOfController(mirror.Controller.Name) == ApiTokenScopes.Tools
        && mirror.Method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>(true).Any(h => h.Template?.Contains("{tool}", StringComparison.Ordinal) == true);

    /// <summary>
    ///     Why a tool is hidden (why_hidden tool): the action closed to tokens, the role of the token's person, the
    ///     "commands" right (never included in "all rights"), or the domain and level of the token; a visible tool says so too.
    /// </summary>
    public static string Why(string tool, IEnumerable<string> roles, IReadOnlyCollection<string>? grants, IReadOnlyCollection<string>? owner = null,
        IReadOnlyList<AccessGrant>? access = null, IReadOnlyList<AccessGrant>? ownerAccess = null, bool keyNarrowed = false)
    {
        tool = tool.Trim();
        if (!_Names.Value.Contains(tool))
            return F(Messages.Mcp_Why_Unknown, tool);
        var held = roles as IReadOnlyCollection<string> ?? [.. roles];
        if (_LaboNames.Value.Contains(tool) && !RolesOf(UserRoles.UseLabo).Any(r => held.Contains(r, StringComparer.Ordinal)))
            return F(Messages.Mcp_Why_Role, tool, string.Join(", ", RolesOf(UserRoles.UseLabo)));
        if (!_Mirrors.Value.TryGetValue(tool, out var mirror) || Visible(tool, held, grants, access))
            return F(Messages.Mcp_Why_Visible, tool);
        // Same gate as tools/list: roles and rights are enough, but the function is asked wider than what is held.
        return Visible(tool, held, grants) && mirror.Function is { } function
            ? F(Messages.Mcp_Why_Perimeter, tool, FunctionCatalog.Find(function.Function)?.Label ?? function.Function)
            : WhyHidden(tool, mirror, held, grants, owner, access, ownerAccess, keyNarrowed);
    }

    /// <summary>
    ///     Why a hidden tool that mirrors this action is hidden: closed to tokens, "commands" right, domain or level of the key, then missing
    ///     role. The key first: its roles are those of the person ∩ the key, a read-only key removes a role that the person has;
    ///     <paramref name="owner" /> (roles of the person without the key): a restricted key that removes a role the person has is the cause. The missing
    ///     role is named by the function of the screen (Permissions page), not by its technical name.
    ///     <paramref name="keyNarrowed" />: key restricted to object groups.
    /// </summary>
    internal static string WhyHidden(string tool, McpMirrorAttribute mirror, IReadOnlyCollection<string> held, IReadOnlyCollection<string>? grants = null,
        IReadOnlyCollection<string>? owner = null, IReadOnlyList<AccessGrant>? access = null, IReadOnlyList<AccessGrant>? ownerAccess = null,
        bool keyNarrowed = false)
    {
        if (mirror.TokenRefusal is { } closed)
            return F(Messages.Mcp_Why_ClosedToTokens, tool, closed.Refusal);
        if (mirror.AllowsRoles(held) || !ApiTokenScopeMap.AllowsAction(grants, mirror.Controller, mirror.Method, null))
            return WhyKeyScope(tool, mirror);
        if (owner is not null && mirror.AllowsRoles(owner))
            return F(Messages.Mcp_Why_KeyLimit, tool);
        // The function held on a part only (object group) is not "missing": asked on a whole datacenter.
        // The person has it, the key restricted to object groups does not carry it: the key is the cause, not the person.
        // Rights of the call held on object groups only (key restricted to a VM group): a function
        // given on everything or on a datacenter (create_vm, delete_guest) is never there, the real reason is the whole datacenter being asked.
        // The call also holds rights outside the group (Lab, Clients of the role): a group right is enough, the function not being
        // held at any scope (otherwise the 1st branch).
        // A computed right is never ScopeType.Group (group expanded object by object): it is the key restricted to groups that
        // says that a function given on everything or on a datacenter cannot be in it.
        if (mirror.Function is { } function && FunctionCatalog.Find(function.Function) is { } known)
            return F(access?.Any(g => g.Capability == function.Function) == true ? Messages.Mcp_Why_Perimeter
                : ownerAccess?.Any(g => g.Capability == function.Function) == true ? Messages.Mcp_Why_KeyFunction
                : keyNarrowed ? Messages.Mcp_Why_Perimeter
                : Messages.Mcp_Why_Function, tool, known.Label);
        // Only the gates not passed: a gate already open (reading the inventory) does not name a role that the person has.
        var needed = mirror.Gates.Select(g => RolesOf(g.Roles)).Where(g => g.Count > 0 && !g.Any(r => held.Contains(r, StringComparer.Ordinal)))
            .SelectMany(g => g).Distinct(StringComparer.Ordinal);
        return F(Messages.Mcp_Why_Role, tool, string.Join(", ", needed));
    }

    private static string WhyKeyScope(string tool, McpMirrorAttribute mirror)
    {
        var domain = ApiTokenScopes.DomainOfController(mirror.Controller.Name);
        if (domain == ApiTokenScopes.Commands || mirror.Method.GetCustomAttribute<NeedsCommandsGrantAttribute>() is not null)
            return F(Messages.Mcp_Why_Commands, tool);
        if (domain == ApiTokenScopes.Apps)
            return F(Messages.Mcp_Why_Apps, tool);
        var write = TakesTool(mirror) || ApiTokenScopeMap.IsWrite(mirror.Method);
        return F(Messages.Mcp_Why_Scope, tool, domain is null ? mirror.Controller.Name : ApiTokenScopes.DomainLabel(domain), write ? Messages.Mcp_Why_Write : Messages.Mcp_Why_Read);
    }

    public static McpRequestHandler<ListToolsRequestParams, ListToolsResult> Filter(McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) =>
        async (context, ct) =>
        {
            var result = await next(context, ct);
            if (context.Services?.GetService<ICurrentUserAccessor>()?.Current is not { } user)
                return result;
            var grants = ApiTokenScopeMap.Grants(context.Services.GetService<IHttpContextAccessor>()?.HttpContext);
            var access = context.Services.GetService<IAccessContext>()?.Current?.Grants;
            result.Tools = [.. result.Tools.Where(t => Visible(t.Name, user.Roles, grants, access)).Select(McpToolCompaction.Compact)];
            return result;
        };
}

/// <summary>
///     Slimmed-down tool list (several hundred tools, read on each connection): without the title copied into the annotations, without
///     readOnly and idempotent set to false (default values; destructive and idempotent only apply to a write), without the
///     "default: null" of the schema; without an empty "required", without the "null" of optional types, without the description of a
///     parameter that only says its name (<see cref="InfraMcpRules.DescriptionRestatesName" />). Nothing that a client reads is lost; the
///     argument check keeps the server's full schema.
/// </summary>
internal static class McpToolCompaction
{
    private static readonly ConditionalWeakTable<Tool, Tool> _Compact = new();

    public static Tool Compact(Tool tool) => _Compact.GetValue(tool, Build);

    private static Tool Build(Tool tool)
    {
        var node = JsonSerializer.SerializeToNode(tool, McpJsonUtilities.DefaultOptions)!.AsObject();
        if (node["annotations"] is JsonObject annotations)
        {
            annotations.Remove("title");
            var readOnly = annotations["readOnlyHint"]?.GetValue<bool>() == true;
            // destructiveHint and openWorldHint kept: a client that does not apply the default values would read "unknown" for a destructive action.
            foreach (var (hint, standard) in new[] { ("readOnlyHint", false), ("idempotentHint", false) })
                if (annotations[hint]?.GetValue<bool>() == standard)
                    annotations.Remove(hint);
            if (readOnly)
            {
                annotations.Remove("destructiveHint");
                annotations.Remove("idempotentHint");
            }
            if (annotations.Count == 0)
                node.Remove("annotations");
        }

        // Empty or default members, and descriptions that only say the name ("Node name." for node).
        if (node["inputSchema"] is JsonObject input && input["required"] is JsonArray { Count: 0 })
            input.Remove("required");
        if (node["inputSchema"]?["properties"] is JsonObject properties)
            foreach (var (name, property) in properties)
            {
                if (property is not JsonObject schema)
                    continue;
                if (schema.TryGetPropertyValue("default", out var value) && value is null)
                    schema.Remove("default");
                // Optional is said by "required": ["integer", "null"] → "integer" (a null is still read as missing by McpArgumentFilter).
                if (schema["type"] is JsonArray { Count: 2 } types && types.Where(t => t?.GetValue<string>() != "null").ToList() is [{ } single])
                    schema["type"] = single.GetValue<string>();
                if (schema.TryGetPropertyValue("description", out var description)
                    && (description is null || InfraMcpRules.DescriptionRestatesName(tool.Name, name, description.GetValue<string>())))
                    schema.Remove("description");
            }

        if (node.TryGetPropertyValue("description", out var toolDescription) && toolDescription is null)
            node.Remove("description");
        return node.Deserialize<Tool>(McpJsonUtilities.DefaultOptions)!;
    }
}
