using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Preparation of the PBS identities, once per server, as root: the account that creates accounts and its token, with the
///     Admin role on <c>/access</c> only (PBS only gives Permissions.Modify through Admin; wilco limits this token to the <c>wilco~…</c> and
///     <c>wilco-systeme</c> accounts, to the DatastoreAdmin and Admin roles). Full commands, one comment line each.
/// </summary>
public static class PbsIdentityPrep
{
    /// <summary>Account that creates accounts (<c>pbs</c> realm, no password).</summary>
    public const string ProvisioningUser = "wilco-provision@pbs";

    /// <summary>Its token, whose secret is pasted into wilco right away.</summary>
    public const string ProvisioningTokenId = ProvisioningUser + "!provision";

    public static IReadOnlyList<IdentityPrepLine> Build() =>
    [
        new(Messages.PbsIdentityPrep_User, $"proxmox-backup-manager user create {ProvisioningUser} --comment '{Messages.PbsIdentityPrep_UserComment}'"),
        new(Messages.PbsIdentityPrep_Token, $"proxmox-backup-manager user generate-token {ProvisioningUser} provision"),
        new(Messages.PbsIdentityPrep_Acl, $"proxmox-backup-manager acl update /access Admin --auth-id '{ProvisioningUser}'"),
        new(Messages.PbsIdentityPrep_TokenAcl, $"proxmox-backup-manager acl update /access Admin --auth-id '{ProvisioningTokenId}'"),
        new(Messages.PbsIdentityPrep_Check, "proxmox-backup-manager acl list | grep wilco")
    ];
}
