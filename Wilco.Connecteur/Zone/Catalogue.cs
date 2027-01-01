using System.Globalization;
using Entities.Services;
using Entities.Validation;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     Closed catalog of the connector (step 2), pure core. Node commands: only the
///     named <see cref="NodeSshCommand" /> ones (their wire word, <see cref="NodeSshRules.Wire(NodeSshCommand)" />), on a valid node name, one
///     argument at most, bounded, without control character; they go as is to the maintenance script (forced command of the key),
///     never into a shell. Management card actions: closed list <see cref="GestesBmc" />, each bound to its card (and, for a
///     Redfish action, to its path and the digest of its body). Everything else is refused (<see cref="CodesVeto.HorsCatalogue" />).
/// </summary>
public static class Catalogue
{
    /// <summary>Maximum length of a command argument (free "guest-run" command in base 64 included).</summary>
    public const int MaxArgument = GuestCommandRules.MaxArgument + 1024;

    /// <summary>Maximum length of a card action argument (host, path, digest).</summary>
    public const int MaxArgumentGeste = 512;

    /// <summary>
    ///     Named command of a <see cref="CommandeNoeud" /> order if the catalog knows it and it fits within its bounds; null otherwise.
    ///     An empty node is accepted for the core's arming check (the node is not chosen yet).
    /// </summary>
    public static NodeSshCommand? Commande(CommandeNoeud corps)
    {
        if (Nommee(corps.Commande) is not { } commande)
            return null;
        if (corps.Noeud.Length > 0 && ProxmoxValidator.NodeName(corps.Noeud) is not null)
            return null;
        // Only sent to a connector that says it takes the word of the core: this one never does.
        if (corps.CleHote is not null)
            return null;
        if (corps.Arguments is not { Count: <= 1 } arguments || arguments.Any(a => !Borne(a, MaxArgument)))
            return null;
        return commande;
    }

    /// <summary>
    ///     True if the command reads a standard input: the root password of "join", or a configuration file
    ///     (<see cref="NodeSshRules.InputIsPublic" />). Any other command received with an input is refused.
    /// </summary>
    public static bool PrendEntree(NodeSshCommand commande) => commande == NodeSshCommand.Join || NodeSshRules.InputIsPublic(commande);

    /// <summary>Command named by its wire word, null if unknown.</summary>
    public static NodeSshCommand? Nommee(string? filaire) =>
        Enum.GetValues<NodeSshCommand>().Cast<NodeSshCommand?>().FirstOrDefault(c => string.Equals(NodeSshRules.Wire(c!.Value), filaire, StringComparison.Ordinal));

    /// <summary>Line sent to the maintenance script: wire word then the argument (never a shell between the two).</summary>
    public static string Ligne(CommandeNoeud corps) => NodeSshRules.Wire(Nommee(corps.Commande)!.Value, corps.Arguments.Count > 0 ? corps.Arguments[0] : null);

    /// <summary>True if the card action is in the catalog and its arguments are the expected ones, bounded.</summary>
    public static bool GesteBmc(Geste geste)
    {
        if (!GestesBmc.Tous.Contains(geste.Nom) || geste.Arguments is not { Count: > 0 } arguments)
            return false;
        var attendus = geste.Nom == GestesBmc.RedfishAction ? GestesBmc.ArgumentsRedfish : GestesBmc.ArgumentsIpmi;
        return arguments.Count == attendus.Length
               && arguments.Select(a => a.Nom).Order(StringComparer.Ordinal).SequenceEqual(attendus.Order(StringComparer.Ordinal), StringComparer.Ordinal)
               && arguments.All(a => Borne(a.Valeur, MaxArgumentGeste) && a.Valeur.Length > 0);
    }

    /// <summary>Value of a named argument, null if missing.</summary>
    public static string? Argument(Geste geste, string nom) => geste.Arguments.FirstOrDefault(a => a.Nom == nom)?.Valeur;

    /// <summary>Arguments of an IPMI action: the targeted card.</summary>
    public static IReadOnlyList<ChampFormulaire> Ipmi(string hote, int port) =>
        [new(GestesBmc.Hote, string.Create(CultureInfo.InvariantCulture, $"{hote}:{port}"))];

    /// <summary>Arguments of a Redfish action: the card (root), the targeted path and the SHA-256 digest of the body.</summary>
    public static IReadOnlyList<ChampFormulaire> Redfish(Uri racine, Uri cible, string json) =>
    [
        new(GestesBmc.Hote, racine.GetLeftPart(UriPartial.Authority)),
        new(GestesBmc.Chemin, cible.AbsolutePath),
        new(GestesBmc.Corps, Empreinte(json))
    ];

    /// <summary>SHA-256 digest (lowercase hexadecimal) of an action body.</summary>
    public static string Empreinte(string json) => TextRules.Sha256Hex(json);

    private static bool Borne(string? valeur, int max) => valeur is not null && valeur.Length <= max && !valeur.Any(char.IsControl);
}

/// <summary>Management card actions (IPMI, Redfish) in the connector catalog: the only possible modifications of a BMC.</summary>
public static class GestesBmc
{
    /// <summary>IPMI Chassis Control "power up".</summary>
    public const string IpmiDemarrer = "bmc.ipmi.demarrer";

    /// <summary>IPMI Chassis Control "soft shutdown" (ACPI).</summary>
    public const string IpmiArreter = "bmc.ipmi.arreter";

    /// <summary>IPMI Chassis Control "power cycle".</summary>
    public const string IpmiCouper = "bmc.ipmi.couper";

    /// <summary>Redfish action (POST) under the card root.</summary>
    public const string RedfishAction = "bmc.redfish.action";

    /// <summary>Argument: targeted card (host:port in IPMI, scheme://authority in Redfish).</summary>
    public const string Hote = "hote";

    /// <summary>Argument: path of the Redfish action.</summary>
    public const string Chemin = "chemin";

    /// <summary>Argument: SHA-256 digest of the body of the Redfish action.</summary>
    public const string Corps = "corps";

    public static readonly IReadOnlySet<string> Tous = new HashSet<string>(StringComparer.Ordinal) { IpmiDemarrer, IpmiArreter, IpmiCouper, RedfishAction };

    internal static readonly string[] ArgumentsIpmi = [Hote];
    internal static readonly string[] ArgumentsRedfish = [Hote, Chemin, Corps];
}
