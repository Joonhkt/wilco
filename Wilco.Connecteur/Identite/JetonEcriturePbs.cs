using Wilco.Connecteur.Coffre;
using Wilco.Contrats;

namespace Wilco.Connecteur.Identite;

/// <summary>
///     Choice of the token of a write to a PBS (pure core), like <see cref="JetonEcriture" /> on a datacenter:
///     <list type="bullet">
///         <item>PBS identities not active on this server (no creation token in the vault): server token, as before;</item>
///         <item>system order (background processing, lab, templates): the technical account <c>wilco-systeme@pbs</c>;</item>
///         <item>order from a person: their PBS account linked by the pass (vault link, never the announced UPN), <c>wilco</c> token, or
///         <c>auto</c> for a scheduled action;</item>
///         <item>missing link or secret: refusal (<c>IdentiteAbsente</c>), never a fallback to the server token.</item>
///     </list>
///     Reads keep the server token: the fine-grained rule of reads stays in wilco.
/// </summary>
public static class JetonEcriturePbs
{
    /// <summary>Choice of the token (see the class).</summary>
    /// <param name="active">Account creation token in the vault for this server.</param>
    /// <param name="emetteur">Author of the verified order.</param>
    /// <param name="linkedUser">PBS account linked to a person identifier (vault link), null if none.</param>
    /// <param name="hasSecret">True if the secret of the token (account, name) is in the vault.</param>
    public static ChoixJeton Choisir(bool active, Emetteur emetteur, Func<string, string?> linkedUser, Func<string, string, bool> hasSecret)
    {
        ArgumentNullException.ThrowIfNull(emetteur);
        if (!active)
            return new ChoixJeton(SourceJeton.Datacenter, null, null);

        if (emetteur.Nature == NatureEmetteur.Systeme || JetonEcriture.IsSystem(emetteur.Oid))
            return hasSecret(PbsIdentityRules.SystemUser, ProxmoxIdentityRules.PersonalToken)
                ? new ChoixJeton(SourceJeton.Assume, PbsIdentityRules.SystemUser, ProxmoxIdentityRules.PersonalToken)
                : new ChoixJeton(SourceJeton.Refus, PbsIdentityRules.SystemUser, null);

        if (string.IsNullOrWhiteSpace(emetteur.Oid) || linkedUser(emetteur.Oid) is not { Length: > 0 } user || !PbsIdentityRules.IsManaged(user))
            return new ChoixJeton(SourceJeton.Refus, null, null);

        var (source, token) = emetteur.Nature == NatureEmetteur.Auto
            ? (SourceJeton.Auto, ProxmoxIdentityRules.AutoToken)
            : (SourceJeton.Personne, ProxmoxIdentityRules.PersonalToken);
        return hasSecret(user, token) ? new ChoixJeton(source, user, token) : new ChoixJeton(SourceJeton.Refus, user, null);
    }

    /// <summary>The same choice, read from the connector's vault (keys stored under the identifier of the PBS server).</summary>
    public static (ChoixJeton Choix, string? Secret) Resoudre(ICoffreSecrets? coffre, string serverId, Emetteur emetteur)
    {
        if (coffre is null)
            return (new ChoixJeton(SourceJeton.Datacenter, null, null), null);
        var actif = coffre.Lire(CleSecret.DuProvisionnement(serverId)) is { Length: > 0 };
        var choix = Choisir(actif, emetteur, principal => coffre.Lire(CleSecret.DuLien(serverId, principal)),
            (user, token) => coffre.Lire(CleSecret.DeLaPersonne(serverId, user, token)) is { Length: > 0 });
        return (choix, choix.TokenId is null ? null : coffre.Lire(CleSecret.DeLaPersonne(serverId, choix.UserId!, choix.TokenName!)));
    }
}
