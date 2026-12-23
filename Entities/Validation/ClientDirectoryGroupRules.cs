using Entities.Models;

namespace Entities.Validation;

/// <summary>Why a group link is refused; None: allowed.</summary>
public enum GroupLinkRefusal
{
    None,

    /// <summary>A group of the client directory only receives portal roles.</summary>
    StaffRoleOnClientsDirectory,

    /// <summary>Portal roles can only be linked to a group of the client directory.</summary>
    PortalRoleOnStaffDirectory,
}

/// <summary>
///     Pure shared rules (screen and API) of groups linked per directory: a team role is never given to a group of the client
///     directory, a portal role never to a group of the internal Entra. The API always revalidates.
/// </summary>
public static class ClientDirectoryGroupRules
{
    /// <summary>Identifiers of the portal roles in the role list of the tab (they are not team roles).</summary>
    public const string PortalConsultation = "portail-consultation";

    public const string PortalExploitation = "portail-exploitation";

    public static bool IsPortalRole(string? roleId) => roleId is PortalConsultation or PortalExploitation;

    public static PortalRole? ToPortalRole(string? roleId) => roleId switch
    {
        PortalConsultation => PortalRole.Consultation,
        PortalExploitation => PortalRole.Exploitation,
        _ => null,
    };

    public static string RoleId(PortalRole role) => role == PortalRole.Exploitation ? PortalExploitation : PortalConsultation;

    /// <summary>Refusal of a role for a directory: team role on the client directory, or portal role on the team one.</summary>
    public static GroupLinkRefusal Refusal(GroupDirectory directory, string? roleId) => (directory, IsPortalRole(roleId)) switch
    {
        (GroupDirectory.Clients, false) => GroupLinkRefusal.StaffRoleOnClientsDirectory,
        (GroupDirectory.Staff, true) => GroupLinkRefusal.PortalRoleOnStaffDirectory,
        _ => GroupLinkRefusal.None,
    };

    /// <summary>Identifier of an Entra group (object): a GUID in "D" format.</summary>
    public static bool IsGroupId(string? id) => Guid.TryParseExact(id?.Trim(), "D", out _);
}
