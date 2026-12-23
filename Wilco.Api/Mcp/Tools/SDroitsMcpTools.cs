using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Permissions, directory and sign-in rights": reads of the Permissions page (accounts, groups, profiles, assignments,
///     access requests, a person's rights and why they have them, object groups, linked groups, directory) and the "What it changes" previews.
///     No write: accounts, profiles, assignments, object groups, linked groups, access requests, mandates and arming remain with
///     people (the API actions are <c>[NotByToken]</c>, the gate refuses and traces a tool that would mirror them). Each tool takes over the
///     roles and the function of its action ("Permissions and accounts", on all): a key restricted to object groups does not have them, as in the API.
/// </summary>
[McpServerToolType]
// Without a role list: "Permissions and accounts" without inventory read sees its tools, and each refusal goes through the gate (traced).
[Authorize]
internal sealed class SDroitsMcpTools(
    InfraMcpGate gate,
    IRightsService rights,
    IAccessResolver access,
    IAccessExplainService explain,
    IDatacenterRepository datacenters,
    IClientRegistry clients,
    INotificationChoices notificationChoices,
    IExternalPeople people,
    ILinkedGroupsService linked,
    IObjectGroupService objects,
    ILogger<SDroitsMcpTools> logger)
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string PrincipalHelp = "Person or group: 'user:<id>' for a local account, 'group:<id>' for a group, or the id of a person who came by OpenID or the directory.";
    private const string MemberKinds = "Group, Datacenter, Node, Vm, Pool, Template, Iso, Storage, Network, PbsServer, Datastore, FirewallProfile, DockerHost, LaboEnvironment, Client";
    private const string ScopeHelp = "Scope of the role: All, Datacenter, Client, Vm, Labo, Pool, Group or Node.";

    // ------------------------------------------------------------------ Comptes, groupes, profils, attributions

    [McpServerTool(Name = "get_accounts_users", Title = "List the local accounts", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Local accounts: login, name, mail, active or not, password set or to change, last sign-in, groups. Never a password.")]
    [McpMirror(typeof(AccountsReadController), nameof(AccountsReadController.GetUsersAsync))]
    public Task<string> GetAccountsUsersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rights.GetUsersAsync(ct), InfraMcpRules.Limit(limit), true), ct);

    [McpServerTool(Name = "get_rights_groups", Title = "List the groups of people", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Groups of people of the Rights page: name, description, members, linked directory group.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetGroupsAsync))]
    public Task<string> GetRightsGroupsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rights.GetGroupsAsync(ct), InfraMcpRules.Limit(limit), true), ct);

    [McpServerTool(Name = "get_rights_roles", Title = "List the profiles", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Built-in then custom profiles, with their functions and how many times each is given.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetRolesAsync))]
    public Task<string> GetRightsRolesAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rights.GetRolesAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_role_notifications", Title = "Get the default notifications of a profile", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Default notifications of a profile: for each family, bell, mail, Teams and webhook. A person with no choice of her own takes those of her profiles.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetRoleNotificationsAsync))]
    public Task<string> GetRightsRoleNotificationsAsync([Description("Profile id, from get_rights_roles.")] [Required] [MaxLength(128)] string profile,
        CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await notificationChoices.GetProfileAsync(profile, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_rights_datacenters", Title = "List the datacenters for a scope", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Datacenters to choose a scope from: id, name, protection. Proxmox is not read.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetDatacentersAsync))]
    public Task<string> GetRightsDatacentersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe((await datacenters.GetAllAsync(ct)).Select(d => d.ToRef()).ToList(), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_clients", Title = "List the clients for a scope", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Clients of the register to choose a 'client' scope from: code, company name, datacenter, active.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetClientsAsync))]
    public Task<string> GetRightsClientsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await clients.GetChoicesAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_scope_options", Title = "Get the pools and VMs of a datacenter for a scope", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Pools of a datacenter with their VMs, and the VMs of the datacenter, to choose a 'pool' or 'VM' scope from (an error line when Proxmox did not answer).")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetScopeOptionsAsync))]
    public Task<string> GetRightsScopeOptionsAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(datacenter, async dc => InfraMcpRules.Describe(await rights.GetScopeOptionsAsync(dc, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_assignments", Title = "List who has which profile where", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Every assignment: person or group, profile, scope (all, datacenter, pool, VM, client, lab, object group), given by whom and when.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetAssignmentsAsync))]
    public Task<string> GetRightsAssignmentsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rights.GetAssignmentsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_admin_revocations", Title = "List the access requests waiting", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Requests waiting for another admin: removal of an admin profile, arrival held for a group that makes admin. Who asked, who loses or gains. Read-only: deciding stays in the screen.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetAdminRevocationsAsync))]
    public Task<string> GetRightsAdminRevocationsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await rights.GetAdminRevocationsAsync(gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_access", Title = "Get what a person or group can see", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Effective rights of a person or group: profiles, functions and scopes, spaces; for an account with a temporary password, the rights after the change.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.GetAccessAsync))]
    public Task<string> GetRightsAccessAsync([Description(PrincipalHelp)] [Required] [MaxLength(200)] string principal,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await access.PreviewAsync(await KnownAsync(principal, ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_explanation", Title = "Explain the rights of a person or group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a person or group sees and does, per datacenter, with the why (profile, object group and its chain, group of people) and what stays closed.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.ExplainAsync))]
    public Task<string> GetRightsExplanationAsync([Description(PrincipalHelp)] [Required] [MaxLength(200)] string principal,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await explain.ExplainAsync(await KnownAsync(principal, ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_rights_suggestions", Title = "Suggest the objects of a pool", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("For a pool of VMs, its storages, networks and ISOs: same name as the pool (proposed checked), used by its VMs (proposed unchecked). Reads the VM configs.")]
    [McpMirror(typeof(RightsController), nameof(RightsController.SuggestAsync))]
    public Task<string> GetRightsSuggestionsAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("Name of the Proxmox pool.")] [Required] [MaxLength(128)] string pool,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(datacenter, async dc => InfraMcpRules.Describe(await explain.SuggestAsync(dc, pool, ct), InfraMcpRules.Limit(limit)), ct);

    // ------------------------------------------------------------------ Groupes d'objets

    [McpServerTool(Name = "list_object_groups", Title = "List the object groups", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Object groups: the built-in group of each datacenter first, then by name, with their objects and member groups.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.GetGroupsAsync))]
    public Task<string> ListObjectGroupsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await objects.GetAllAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_object_group", Title = "Get an object group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("One object group with its objects; an object the inventory no longer knows reads not found.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.GetGroupAsync))]
    public Task<string> GetObjectGroupAsync([Description("Object group id, from list_object_groups.")] [Required] [MaxLength(128)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await objects.GetAsync(id, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_object_group_holders", Title = "Get who holds each object group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("For each object group (id from list_object_groups): the people, groups and keys that hold it, their role and the group they get it through.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.GivenAsync))]
    public Task<string> GetObjectGroupHoldersAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.GroupHolders(await objects.GivenAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_object_group_change", Title = "Preview a change of an object group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a new or changed object group would change: objects added and removed, and who holds it (parent groups included). Nothing is saved.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.PreviewChangeAsync))]
    public Task<string> PreviewObjectGroupChangeAsync(
        [Description("Objects of the group after the change, each 'kind:id' (e.g. Vm:<datacenter id>/101, Group:<id>). Kinds: " + MemberKinds + ".")] [Required]
        [MaxLength(500)] string[] members,
        [Description("Object group id; omit for a new group.")] [MaxLength(128)] string? id = null,
        [Description("Name of the group.")] [MaxLength(128)] string? name = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var parsed = InfraMcpRules.ParseObjectMembers(members, out var problem);
            if (problem is not null)
                throw new McpException(problem);
            var request = new ObjectGroupUpsertRequest { Name = name ?? "", Members = parsed };
            return InfraMcpRules.Describe(await objects.PreviewChangeAsync(TextRules.NullIfBlank(id), request, ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "preview_object_group_delete", Title = "Preview the deletion of an object group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Before deleting an object group: the named refusal (given to someone, built-in) or the groups it leaves and who loses what. Nothing is deleted.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.PreviewDeleteAsync))]
    public Task<string> PreviewObjectGroupDeleteAsync([Description("Object group id, from list_object_groups.")] [Required] [MaxLength(128)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await objects.PreviewDeleteAsync(id, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_object_usage", Title = "Get where an object is used", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Where an object or a group is used: the groups that hold it with their chain, and the people, groups and keys that reach it.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.UsageAsync))]
    public Task<string> GetObjectUsageAsync([Description("Kind of the object: " + MemberKinds + ".")] [Required] [MaxLength(32)] string type,
        [Description("Object id (as in its group, e.g. <datacenter id>/101) or group id.")] [Required] [MaxLength(InfraMcpRules.ObjectIdMax)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await objects.UsageAsync(MemberKind(type), id, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "search_objects", Title = "Search the objects for a group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Objects of the inventory by name and kind, in one datacenter or all: kind, id to put in a group, label, where it is. ISOs and networks only when the kind is given.")]
    [McpMirror(typeof(ObjectGroupsController), nameof(ObjectGroupsController.SearchAsync))]
    public Task<string> SearchObjectsAsync([Description("Part of the name.")] [MaxLength(128)] string? query = null,
        [Description("Kind of the object: " + MemberKinds + ". Omit for all but ISOs and networks.")] [MaxLength(32)] string? type = null,
        [Description(InfraMcpTools.DatacenterHelp + " Omit for all.")] [MaxLength(64)] string? datacenter = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var dc = TextRules.NullIfBlank(datacenter) is { } wanted ? (await gate.DatacenterAsync(wanted, ct)).Id : null;
            var kind = TextRules.NullIfBlank(type) is { } given ? MemberKind(given) : (ObjectMemberType?)null;
            return InfraMcpRules.Describe(await objects.SearchAsync(query, kind, dc, false, ct), InfraMcpRules.Limit(limit));
        }, ct);

    // ------------------------------------------------------------------ People who have signed in, linked groups, directory

    [McpServerTool(Name = "get_sign_in_rights_people", Title = "List the people who came by OpenID or the directory", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("People who signed in by OpenID or the directory, with their groups (linked or not) and their last sign-in.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.PeopleAsync))]
    public Task<string> GetSignInRightsPeopleAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await people.ListAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sign_in_rights_linked_groups", Title = "List the linked directory groups", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Directory or Entra ID groups linked to a profile and a scope, with how many people came with each.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.LinkedGroupsAsync))]
    public Task<string> GetSignInRightsLinkedGroupsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await linked.ListAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sign_in_rights_directory_counts", Title = "Count the members of the linked Entra ID groups", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Members of each linked Entra ID group, counted in Microsoft Graph (nested groups included), kept a short time.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.DirectoryCountsAsync))]
    public Task<string> GetSignInRightsDirectoryCountsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await linked.DirectoryCountsAsync(ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sign_in_rights_directory_members", Title = "List the members of a linked group", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Members of one linked group: name, mail, came already or not, profiles obtained.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.DirectoryMembersAsync))]
    public Task<string> GetSignInRightsDirectoryMembersAsync([Description("Linked group id, from get_sign_in_rights_linked_groups.")] [Required] [MaxLength(200)] string groupId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await linked.DirectoryMembersAsync(groupId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_sign_in_rights_search", Title = "Search a directory group by name", ReadOnly = true, Idempotent = true, OpenWorld = true)]
    [Description("Groups found by name: Entra ID (Graph), the directory, and groups already seen at a sign-in.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.SearchAsync))]
    public Task<string> GetSignInRightsSearchAsync([Description("Part of the group name.")] [MaxLength(128)] string? query = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await linked.SearchAsync(query ?? "", ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_sign_in_rights_change", Title = "Preview a change of a linked group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Before changing the profile or scope of a linked group: the people touched, before and after. Nothing is changed.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.PreviewChangeAsync))]
    public Task<string> PreviewSignInRightsChangeAsync([Description("Linked group id, from get_sign_in_rights_linked_groups.")] [Required] [MaxLength(200)] string groupId,
        [Description("Profile id, from get_rights_roles.")] [Required] [MaxLength(128)] string profile,
        [Description(ScopeHelp)] [AllowedValues("All", "Datacenter", "Client", "Vm", "Labo", "Pool", "Group", "Node")] string scopeType = "All",
        [Description("Id of the scope (datacenter, client, VM, pool, object group or node); omit for All.")] [MaxLength(InfraMcpRules.ObjectIdMax)] string? scopeId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var request = new LinkGroupRequest { Profile = profile, ScopeType = Enum.Parse<ScopeType>(scopeType), ScopeId = TextRules.NullIfBlank(scopeId) };
            return InfraMcpRules.Describe(await linked.PreviewChangeAsync(groupId, request, ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "preview_sign_in_rights_link", Title = "Preview the link of a directory group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Before linking a directory group to a profile and a scope: the people who already came with it, before and after. Nothing is linked.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.PreviewLinkAsync))]
    public Task<string> PreviewSignInRightsLinkAsync([Description("Group key, from get_sign_in_rights_search.")] [Required] [MaxLength(200)] string key,
        [Description("Group name, from get_sign_in_rights_search.")] [Required] [MaxLength(200)] string name,
        [Description("Group source, from get_sign_in_rights_search.")] [Required] [MaxLength(64)] string source,
        [Description("Profile id, from get_rights_roles.")] [Required] [MaxLength(128)] string profile,
        [Description(ScopeHelp)] [AllowedValues("All", "Datacenter", "Client", "Vm", "Labo", "Pool", "Group", "Node")] string scopeType = "All",
        [Description("Id of the scope (datacenter, client, VM, pool, object group or node); omit for All.")] [MaxLength(InfraMcpRules.ObjectIdMax)] string? scopeId = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () =>
        {
            var request = new LinkGroupRequest
            {
                Key = key, Name = name, Source = source, Profile = profile, ScopeType = Enum.Parse<ScopeType>(scopeType), ScopeId = TextRules.NullIfBlank(scopeId)
            };
            return InfraMcpRules.Describe(await linked.PreviewLinkAsync(request, ct), InfraMcpRules.Limit(limit));
        }, ct);

    [McpServerTool(Name = "preview_sign_in_rights", Title = "Test what an account would get", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("What an account would get at its sign-in: found in the directory, in Entra ID by Graph, or a person who came already; its groups and the rights they give. Nothing is changed.")]
    [McpMirror(typeof(ConnexionRightsController), nameof(ConnexionRightsController.PreviewAsync))]
    public Task<string> PreviewSignInRightsAsync([Description("Mail address or directory login.")] [Required] [MaxLength(256)] string login,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await linked.PreviewAsync(new AccountPreviewRequest { Login = login }, gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    // ------------------------------------------------------------------ Porte

    private static ObjectMemberType MemberKind(string text) =>
        !char.IsDigit(text.Trim().FirstOrDefault('0')) && Enum.TryParse<ObjectMemberType>(text.Trim(), true, out var kind) && Enum.IsDefined(kind)
            ? kind
            : throw new McpException(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Mcp_SDroits_BadMember, text));

    /// <summary>Unknown local account or group: not found (otherwise "user:x" would return empty rights, "Active : non").</summary>
    private async Task<string> KnownAsync(string principal, CancellationToken ct)
    {
        var id = principal.Trim();
        if (id.StartsWith(AccountRules.LocalPrefix, StringComparison.Ordinal)
            && !(await rights.GetUsersAsync(ct)).Any(u => string.Equals(AccountRules.LocalPrefix + u.Id, id, StringComparison.Ordinal)))
            throw ApiException.NotFound(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Error_User_NotFound, id));
        if (id.StartsWith(RightsService.GroupPrincipalPrefix, StringComparison.Ordinal)
            && !(await rights.GetGroupsAsync(ct)).Any(g => string.Equals(RightsService.GroupPrincipalPrefix + g.Id, id, StringComparison.Ordinal)))
            throw ApiException.NotFound(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Error_Group_NotFound, id));
        return id;
    }

    private Task<string> ReadAsync(Func<Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        RunAsync(null, _ => read(), method, ct);

    private Task<string> ReadAsync(string datacenter, Func<string, Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        RunAsync(datacenter, dc => read(dc!), method, ct);

    /// <summary>
    ///     The gate (server open, roles and function of the action, rights and scope of the key, rate limit of a "strict" action), then the action's
    ///     service; a refusal of the service (unknown, forbidden) is traced like those of the gate.
    /// </summary>
    private Task<string> RunAsync(string? datacenter, Func<string?, Task<string>> read, string method, CancellationToken ct)
    {
        var mirror = McpMirrors.Of(GetType(), method);
        var tool = McpMirrors.ToolName(GetType(), method);
        return McpCalls.RunAsync(logger, async () =>
        {
            var dc = datacenter is null ? null : (await gate.DatacenterAsync(datacenter, ct)).Id;
            await gate.CheckAsync(mirror, new McpTarget(dc ?? ""), tool, mirror.RateLimit is "strict" or "bulk", ct);
            try
            {
                return await read(dc);
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }
        });
    }
}
