using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Data;

/// <summary>Password of a management card in the vault, tied to the address it was typed for (see <see cref="MotDePasseCarte" />).</summary>
internal static class CardVault
{
    /// <summary>
    ///     Previous password erased, new address, new password: at any moment, the password of the vault is that of the address beside it.
    /// </summary>
    public static void WriteCard(this ICoffreSecrets vault, string datacenterId, string node, ManagementCardKind kind, string address, string password)
    {
        vault.Effacer(CleSecret.DeLaCarte(datacenterId, node));
        vault.Ecrire(CleSecret.DeLAdresseDeLaCarte(datacenterId, node), NodeHardwareRules.DestinationOf(kind, address) ?? address);
        vault.Ecrire(CleSecret.DeLaCarte(datacenterId, node), password);
    }

    public static void EraseCard(this ICoffreSecrets vault, string datacenterId, string node)
    {
        vault.Effacer(CleSecret.DeLaCarte(datacenterId, node));
        vault.Effacer(CleSecret.DeLAdresseDeLaCarte(datacenterId, node));
    }

    /// <summary>Reference to the kept password, usable only towards the address of this row.</summary>
    public static MotDePasseCarte PasswordOf(NodeManagementCardRow row) =>
        MotDePasseCarte.AuCoffre(row.DatacenterId, row.Node, NodeHardwareRules.DestinationOf(row.Kind, row.Address) ?? row.Address);
}
