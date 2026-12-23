using Wilco.Connecteur.Coffre;
using Wilco.Contrats;

namespace Wilco.Connecteur.Identite;

/// <summary>Where the token of a write comes from.</summary>
public enum SourceJeton
{
    /// <summary>Datacenter token: identity provisioning not active on this datacenter (behavior of earlier versions).</summary>
    Datacenter,

    /// <summary><c>!wilco</c> token of the person who signed the order.</summary>
    Personne,

    /// <summary><c>!auto</c> token of the person: scheduled or automatic action they launched.</summary>
    Auto,

    /// <summary>Assumed account of a scheduler with no person behind it (<c>wilco-systeme</c>, <c>wilco-labo</c>, <c>wilco-modeles</c>).</summary>
    Assume,

    /// <summary>
    ///     Account of the client of a portal action (<c>wilco-client-&lt;code&gt;@wilco</c>): its only rights are those of the portal
    ///     actions, on the client's pool only.
    /// </summary>
    Client,

    /// <summary>No token: identity missing on a datacenter where provisioning is active, the write is refused.</summary>
    Refus
}

/// <summary>
///     Token chosen for a write: its source and the Proxmox token identifier (<c>utilisateur!nom</c>), never the secret. Null for
///     the datacenter token and for a refusal.
/// </summary>
public sealed record ChoixJeton(SourceJeton Source, string? UserId, string? TokenName)
{
    public string? TokenId => UserId is null || TokenName is null ? null : ProxmoxIdentityRules.TokenId(UserId, TokenName);

    /// <summary>Text of the log and the audit (never a secret).</summary>
    public override string ToString() => TokenId is { } id ? $"{Source} {id}" : Source.ToString();
}

/// <summary>
///     Choice of the token of a write. Pure core:
///     <list type="bullet">
///         <item>provisioning not active on the datacenter (no provisioning token in the vault): datacenter token, as before;</item>
///         <item>system order (<c>system</c>, <c>system:labo</c>, <c>system:modeles</c>): its assumed account, never a person's;</item>
///         <item>order from a person: the Proxmox user that provisioning linked to their identifier (vault link, not the UPN the
///         order announces), <c>!wilco</c> token, or <c>!auto</c> for a scheduled or automatic action;</item>
///         <item>missing link or secret: refusal, never a fallback to the shared token;</item>
///         <item>client portal action: the account of ITS client (code in the signed order), never <c>wilco-systeme</c> nor the
///         datacenter token; client missing, account not ready or identities not active on this datacenter: refusal.</item>
///     </list>
/// </summary>
public static class JetonEcriture
{
    /// <summary>Prefix of the technical users of the core's background processing (<c>AppUser.System</c>, schedulers).</summary>
    public const string SystemPrincipal = "system";

    /// <summary>Assumed account of a system order, from the technical user's identifier (null if it is not one).</summary>
    public static string? AssumedUser(string? principal) => principal switch
    {
        SystemPrincipal => $"wilco-systeme@{ProxmoxIdentityRules.Realm}",
        "system:labo" => $"wilco-labo@{ProxmoxIdentityRules.Realm}",
        "system:modeles" => $"wilco-modeles@{ProxmoxIdentityRules.Realm}",
        { } p when p.StartsWith(SystemPrincipal + ":", StringComparison.Ordinal) => $"wilco-systeme@{ProxmoxIdentityRules.Realm}",
        _ => null
    };

    /// <summary>True if the identifier is that of a technical user (<see cref="AssumedUser" />).</summary>
    public static bool IsSystem(string? principal) => AssumedUser(principal) is not null;

    /// <summary>Choice of the token (see the class).</summary>
    /// <param name="provisioningActive">Provisioning token in the vault for this datacenter.</param>
    /// <param name="emetteur">Author of the verified order (signature, scope).</param>
    /// <param name="linkedUser">Proxmox user linked to a person identifier (vault link), null if none.</param>
    /// <param name="hasSecret">True if the secret of the token (user, name) is in the vault.</param>
    public static ChoixJeton Choisir(bool provisioningActive, Emetteur emetteur, Func<string, string?> linkedUser, Func<string, string, bool> hasSecret)
    {
        ArgumentNullException.ThrowIfNull(emetteur);
        if (Zone.PortailZone.EstPortail(emetteur))
        {
            var client = ProxmoxIdentityRules.ClientUserId(emetteur.Client);
            return provisioningActive && client is not null && hasSecret(client, ProxmoxIdentityRules.PersonalToken)
                ? new ChoixJeton(SourceJeton.Client, client, ProxmoxIdentityRules.PersonalToken)
                : new ChoixJeton(SourceJeton.Refus, client, null);
        }

        if (!provisioningActive)
            return new ChoixJeton(SourceJeton.Datacenter, null, null);

        if (emetteur.Nature == NatureEmetteur.Systeme || IsSystem(emetteur.Oid))
        {
            var assumed = AssumedUser(emetteur.Oid) ?? AssumedUser(SystemPrincipal)!;
            return hasSecret(assumed, ProxmoxIdentityRules.PersonalToken)
                ? new ChoixJeton(SourceJeton.Assume, assumed, ProxmoxIdentityRules.PersonalToken)
                : new ChoixJeton(SourceJeton.Refus, assumed, null);
        }

        if (string.IsNullOrWhiteSpace(emetteur.Oid) || linkedUser(emetteur.Oid) is not { Length: > 0 } user)
            return new ChoixJeton(SourceJeton.Refus, null, null);

        var (source, token) = emetteur.Nature == NatureEmetteur.Auto
            ? (SourceJeton.Auto, ProxmoxIdentityRules.AutoToken)
            : (SourceJeton.Personne, ProxmoxIdentityRules.PersonalToken);
        return hasSecret(user, token) ? new ChoixJeton(source, user, token) : new ChoixJeton(SourceJeton.Refus, user, null);
    }

    /// <summary>The same choice, read from the connector's vault (person's link, token secrets).</summary>
    public static (ChoixJeton Choix, string? Secret) Resoudre(ICoffreSecrets? coffre, string datacenter, Emetteur emetteur)
    {
        if (coffre is null)
            return Zone.PortailZone.EstPortail(emetteur)
                ? (new ChoixJeton(SourceJeton.Refus, ProxmoxIdentityRules.ClientUserId(emetteur.Client), null), null)
                : (new ChoixJeton(SourceJeton.Datacenter, null, null), null);
        var actif = coffre.Lire(CleSecret.DuProvisionnement(datacenter)) is { Length: > 0 };
        var choix = Choisir(actif, emetteur, principal => coffre.Lire(CleSecret.DuLien(datacenter, principal)),
            (user, token) => coffre.Lire(CleSecret.DeLaPersonne(datacenter, user, token)) is { Length: > 0 });
        return (choix, choix.TokenId is null ? null : coffre.Lire(CleSecret.DeLaPersonne(datacenter, choix.UserId!, choix.TokenName!)));
    }
}
