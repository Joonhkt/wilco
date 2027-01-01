using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What the UI offers a person (sidebar, Ctrl+K palette, help): their page roles and their spaces. The API checks every call on its
///     side; this only avoids showing what would be refused.
/// </summary>
/// <param name="Roles">Page roles (those cited by the sets of <see cref="UserRoles" />).</param>
/// <param name="Spaces">Spaces, in the order of the selector.</param>
/// <param name="ViewingAs">"View as": read-only, nothing administrative is offered.</param>
public sealed record UiAccess(IReadOnlySet<string> Roles, IReadOnlyList<string> Spaces, bool ViewingAs)
{
    /// <summary>Roles the UI can recognize: the base ones and those derived from each feature of the catalog.</summary>
    private static readonly string[] _PageRoles = [.. UserRoles.Legacy, .. FunctionCatalog.All.Select(f => f.Role).Distinct(StringComparer.Ordinal)];

    /// <summary>Base Entra roles that only count through the features they grant (Proxmox; Support = Infra reading, adjustable).</summary>
    private static readonly string[] _LegacyByFunctions = [UserRoles.Proxmox, UserRoles.Support];

    /// <summary>Role sets specific to the Clients space: nothing from them is offered anymore when it is hidden.</summary>
    private static readonly HashSet<string> _ClientSets = new(StringComparer.Ordinal)
    {
        UserRoles.UseClients, UserRoles.AccessClients, UserRoles.OperateClients, UserRoles.RunClientOperations, UserRoles.DeployClients,
        UserRoles.ManageClientsRegistry, UserRoles.ManageClientsCatalog
    };

    /// <summary>Clients space hidden (setting "interface.espace-clients" disabled): no client space, page or tile.</summary>
    public bool ClientsHidden { get; init; }

    /// <summary>The configuration opens the linked modules (<see cref="OpenModules" />): otherwise no menu entry nor page.</summary>
    public bool ModulesOpen { get; init; }

    /// <summary>
    ///     Roles: those of the session (<paramref name="isInRole" />: Entra ID token, local account), which open the pages; in "view as",
    ///     those that their rights give to the viewed person. The base Entra Proxmox and Support roles are replaced by the roles derived from
    ///     their features as soon as the rights (<paramref name="access" />) are known: a modified built-in "Infra read-only" role (PBS removed…)
    ///     also removes the menu entry, just as the API refuses the page. Unreadable rights: the Entra role counts (the API decides).
    ///     Spaces: those of the rights, plus infrastructure for whoever reads the inventory.
    /// </summary>
    public static UiAccess Of(Func<string, bool> isInRole, EffectiveAccessDto? access, bool viewingAs, bool clientsHidden = false,
        bool modulesOpen = false)
    {
        var roles = viewingAs
            ? (access?.Roles ?? []).ToHashSet(StringComparer.Ordinal)
            : SessionRoles(isInRole, access);
        var spaces = (access?.Spaces ?? []).ToList();
        if (!spaces.Contains(Constants.Spaces.Infrastructure) && InAny(roles, UserRoles.ReadInventory))
            spaces.Insert(0, Constants.Spaces.Infrastructure);
        if (clientsHidden)
            spaces.Remove(Constants.Spaces.Clients);
        return new UiAccess(roles, spaces, viewingAs) { ClientsHidden = clientsHidden, ModulesOpen = modulesOpen };
    }

    private static HashSet<string> SessionRoles(Func<string, bool> isInRole, EffectiveAccessDto? access)
    {
        var roles = _PageRoles.Where(isInRole).ToHashSet(StringComparer.Ordinal);
        if (access is null)
            return roles;
        roles.ExceptWith(_LegacyByFunctions);
        roles.UnionWith(access.Roles.Where(r => _PageRoles.Contains(r, StringComparer.Ordinal) && !_LegacyByFunctions.Contains(r, StringComparer.Ordinal)));
        return roles;
    }

    /// <summary>
    ///     Landing space: clients for a role focused on them (with or without infrastructure, never the Lab first),
    ///     otherwise infrastructure if allowed, otherwise the first space.
    /// </summary>
    public string? Home =>
        ClientsFirst(InAny(UserRoles.UseClients), InAny(UserRoles.ManageSettings)) && Spaces.Contains(Constants.Spaces.Clients)
            ? Constants.Spaces.Clients
        : Spaces.Contains(Constants.Spaces.Infrastructure) ? Constants.Spaces.Infrastructure : Spaces.Count > 0 ? Spaces[0] : null;

    /// <summary>
    ///     Main role focused on clients (Support, consultant, client operator): it can use the Clients space without administering
    ///     the application. Its home is the Clients space and its bell is preset on what concerns it.
    /// </summary>
    public static bool ClientsFirst(bool useClients, bool manageSettings) => useClients && !manageSettings;

    /// <summary>Does the person have one of the roles of this set (<see cref="UserRoles.ReadInventory" />, <see cref="UserRoles.UseLabo" />…)?</summary>
    public bool InAny(string roleSet) => !(ClientsHidden && _ClientSets.Contains(roleSet)) && InAny(Roles, roleSet);

    private static bool InAny(IReadOnlySet<string> roles, string roleSet) => roleSet.Split(',').Any(roles.Contains);
}
