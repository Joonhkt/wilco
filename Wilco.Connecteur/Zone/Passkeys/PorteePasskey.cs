using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Scope signed by a passkey: what a person allows on a production datacenter, and nothing else. The
///     actions are object + function codes from <c>docs/numeros.md</c> ("1113": reboot a VM); the targets, optional,
///     limit the scope to objects ("qemu/104"); the number counts executions (<see cref="RegistrePortees" />), not calls to
///     Proxmox. The action announced by the operation number must also be that of what is sent (<see cref="JugeGestes" />, no. 9).
/// </summary>
/// <param name="Connecteur">Connector that verifies the scope.</param>
/// <param name="Datacenter">Covered datacenter, only one.</param>
/// <param name="Oid">Covered person, only one.</param>
/// <param name="Gestes">Allowed object + function codes (4 digits), or families (object only, 2 digits, <see cref="PermetGeste" />).</param>
/// <param name="Cibles">
///     Allowed objects ("qemu/104", "nodes/pve1", see <see cref="Touche" />); empty = the whole datacenter. "open/screen", "open/terminal", "file/…": what
///     the scope opens (<see cref="OuvertureSignee" />).
/// </param>
/// <param name="NombreMax">Maximum number of allowed operations.</param>
/// <param name="Fin">Time (UTC) after which the scope is no longer usable.</param>
/// <param name="Job">Only scheduled job covered, otherwise null.</param>
public sealed record PorteePasskey(
    string Connecteur,
    string Datacenter,
    string Oid,
    IReadOnlyList<string> Gestes,
    IReadOnlyList<string> Cibles,
    int NombreMax,
    DateTimeOffset Fin,
    string? Job)
{
    /// <summary>Largest number of operations a scope can allow.</summary>
    public const int NombreLimite = 100;

    /// <summary>End of the scope of a schedule judged here: none, it holds for as long as the schedule and the passkey do (<see cref="EstSansFin" />).</summary>
    public static readonly DateTimeOffset SansFin = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///     True for the scope of a schedule or of a planned maintenance without an end: its runs are not counted. Only the connector of the core signs and
    ///     accepts one.
    /// </summary>
    public bool EstSansFin => Fin == SansFin && (Job?.StartsWith("plan:", StringComparison.Ordinal) == true || Job?.StartsWith("maintenance:", StringComparison.Ordinal) == true);

    /// <summary>
    ///     Canonical bytes of the scope: fields in a fixed order, each prefixed with its length, sorted lists. Two equal scopes have the
    ///     same bytes; no field can spill over into the next one.
    /// </summary>
    public byte[] Octets()
    {
        using var flux = new MemoryStream();
        void Champ(string? valeur)
        {
            var octets = Encoding.UTF8.GetBytes(valeur ?? "\0");
            Span<byte> longueur = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(longueur, octets.Length);
            flux.Write(longueur);
            flux.Write(octets);
        }

        Champ("wilco-portee-v1");
        Champ(Connecteur);
        Champ(Datacenter);
        Champ(Oid);
        Champ(string.Join(',', Gestes.Order(StringComparer.Ordinal)));
        Champ(string.Join(',', Cibles.Order(StringComparer.Ordinal)));
        Champ(NombreMax.ToString(CultureInfo.InvariantCulture));
        Champ(Fin.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        Champ(Job);
        return flux.ToArray();
    }

    /// <summary>
    ///     Subject signed by an admin passkey for the rotation of the core key: bound to the new key (identifier and public key); never
    ///     an arming scope (connector "wilco-rotation-v1", action "0000").
    /// </summary>
    public static PorteePasskey Rotation(string kid, string clePublique) =>
        new("wilco-rotation-v1", kid, clePublique, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>
    ///     Subject signed by an admin passkey to change a protected setting: bound to this setting and to this value; never an arming scope
    ///     (connector "wilco-reglage-v1", action "0000").
    /// </summary>
    public static PorteePasskey Reglage(string cle, string valeur) =>
        new("wilco-reglage-v1", cle, valeur, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>
    ///     Subject signed by the passkey of whoever allows the request of an API key: bound to its exact request and to the sentence they read; never an
    ///     arming scope (connector "wilco-mandat-v1", action "0000").
    /// </summary>
    public static PorteePasskey Mandat(string objet, string texte) =>
        new("wilco-mandat-v1", objet, texte, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>
    ///     Subject signed by an admin passkey to remove the one of another admin: bound to this passkey and to its person; never an arming scope
    ///     (connector "wilco-retrait-v1", action "0000").
    /// </summary>
    public static PorteePasskey Retrait(string passkeyId, string proprietaire) =>
        new("wilco-retrait-v1", passkeyId, proprietaire, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>
    ///     Subject signed by a passkey to change the protection of a datacenter or a PBS server: bound to it and to its new protection; never an
    ///     arming scope (connector "wilco-protection-v1", action "0000").
    /// </summary>
    public static PorteePasskey Protection(string datacenter, string protection) =>
        new("wilco-protection-v1", datacenter, protection, ["0000"], [], 1, DateTimeOffset.UnixEpoch, null);

    /// <summary>Challenge the passkey signs: SHA-256(d ‖ bytes(P)).</summary>
    public static byte[] Defi(ReadOnlySpan<byte> d, PorteePasskey portee) => SHA256.HashData([.. d, .. portee.Octets()]);

    /// <summary>True if the shape is acceptable: 4-digit actions, number between 1 and the limit, "type/id" targets, critical action targeted.</summary>
    public bool EstBienFormee() =>
        !string.IsNullOrWhiteSpace(Connecteur) && !string.IsNullOrWhiteSpace(Datacenter) && !string.IsNullOrWhiteSpace(Oid)
        && Gestes.Count is > 0 and <= 64 && Gestes.All(g => g.Length is 2 or 4 && g.All(char.IsAsciiDigit))
        && Cibles.Count <= NombreLimite && Cibles.All(EstCible)
        && NombreMax is > 0 and <= NombreLimite
        // "\0" is the mark of "no job" in the signed bytes: a job of that name would have the scope of a person.
        && Job?.Contains('\0', StringComparison.Ordinal) != true
        // Critical action (deleting a VM or a container, removing a node): never on the whole datacenter, its target is named.
        && (Cibles.Count > 0 || !Gestes.Any(GesteCritique))
        && (!NommeOuverture || OuvertureSignee.EstBienFormee(this));

    /// <summary>
    ///     True if the scope allows the action: its exact code, or its family (two-digit object, "11" = any function on a VM, API
    ///     token signed when it is created) except a critical action, which is never covered by a family.
    /// </summary>
    public bool PermetGeste(string geste) =>
        Gestes.Contains(geste, StringComparer.Ordinal)
        || (geste.Length == 4 && !GesteCritique(geste) && Gestes.Contains(geste[..2], StringComparer.Ordinal));

    /// <summary>Critical actions: deleting a VM (1173) or a container (1273), removing a node from the cluster (2373).</summary>
    public static bool GesteCritique(string geste) => geste is "1173" or "1273" or "2373";

    /// <summary>Action of an order: object + function code of its operation number; null without a readable number (never covered).</summary>
    public static string? GesteDe(Ordre ordre) =>
        OperationNumber.TryParse(ordre.Emetteur.NumeroOperation, out var numero) ? numero.Code.ToString() : null;

    /// <summary>
    ///     True if the scope covers the order, without counting: same connector, person, datacenter, job, allowed action, before the end; the order is a call
    ///     of this action (<see cref="JugeGestes" />) and reaches a signed target. Screen, terminal or backup file: signed as such, or not covered.
    /// </summary>
    public bool Couvre(Ordre ordre, ProxmoxWrite? ecriture, DateTimeOffset maintenant) =>
        PermetEmetteur(ordre, maintenant) && GesteDe(ordre) is { } geste
        && (OuvertureSignee.De(ordre, ecriture) is { } ouverture
            ? ouverture.EstSignee(this, geste, ordre)
            : !SigneOuverture && JugeGestes.Permet(this, geste, ordre, ecriture) && CouvreCible(geste, ordre, ecriture));

    /// <summary>True if the scope names a screen, a terminal or backup files.</summary>
    public bool NommeOuverture => Cibles.Any(OuvertureSignee.EstCible);

    /// <summary>True if the scope only opens a screen, a terminal or backup files: it arms nothing and covers nothing else.</summary>
    public bool SigneOuverture => NommeOuverture && !OuvertureSignee.RemetDesFichiers(this);

    /// <summary>
    ///     Signed actions that this order, still without a number, can be a call of: the core gives it the number of one of them, then the order is judged like
    ///     any other. Free-form command: its target is judged with the order.
    /// </summary>
    public IEnumerable<string> GestesDe(Ordre ordre, ProxmoxWrite? ecriture, DateTimeOffset maintenant) =>
        !PermetPersonne(ordre, maintenant)
            ? []
            : OuvertureSignee.De(ordre, ecriture) is { } ouverture
            ? Gestes.Where(g => ouverture.EstSignee(this, g, ordre))
            : SigneOuverture
            ? []
            : Gestes.SelectMany(g => g.Length == 2 ? JugeGestes.Famille(g) : [g]).Where(g => PermetGeste(g) && JugeGestes.Permet(this, g, ordre, ecriture)
                && (Cibles.Any(c => c.StartsWith(PrefixeCommande, StringComparison.Ordinal)) || CouvreCible(g, ordre, ecriture)));

    /// <summary>Same connector, person, datacenter, job, allowed action, before the end: everything but what the order sends.</summary>
    internal bool PermetEmetteur(Ordre ordre, DateTimeOffset maintenant) =>
        PermetPersonne(ordre, maintenant) && GesteDe(ordre) is { } geste && PermetGeste(geste);

    private bool PermetPersonne(Ordre ordre, DateTimeOffset maintenant) =>
        maintenant < Fin && string.Equals(Connecteur, ordre.Connecteur, StringComparison.Ordinal)
        && string.Equals(Oid, ordre.Emetteur.Oid, StringComparison.Ordinal)
        && string.Equals(Datacenter, ordre.Datacenter, StringComparison.Ordinal)
        && (Job is null || string.Equals(Job, ordre.Emetteur.Job, StringComparison.Ordinal));

    private bool CouvreCible(string geste, Ordre ordre, ProxmoxWrite? ecriture)
    {
        // Scope of a free-form command (target "commande/…" and its VM): it only covers that command (CouvreCommande), never anything else.
        if (Cibles.Any(c => c.StartsWith(PrefixeCommande, StringComparison.Ordinal)))
            return false;
        var segments = ecriture is null ? [] : Segments(ecriture.Path);
        // Its targets are the templates it may delete, and only bind that: the rest of the action works on what it creates.
        if (geste == RafraichirModele)
            return ecriture?.Method != HttpMethod.Delete || segments is not ["nodes", _, "qemu" or "lxc", _]
                   || (segments[2] == "qemu" && Cibles.Contains("qemu/" + segments[3], StringComparer.Ordinal));
        if (Cibles.Count == 0)
            return true;
        if (ecriture is null)
            return ordre.Corps is CommandeNoeud commande && CouvreCommandeNoeud(geste, commande);

        return Cibles.Any(cible => cible.Split('/') is [var type, var id] && Touche(type, id, geste, segments));
    }

    /// <summary>
    ///     True if the path is one of the signed object. A guest covers its own paths; a node its own, never those of its guests, nor their creation, except
    ///     for a conversion, which makes a second one beside the original; an OSD, a storage, a replication and the objects of the HA, the paths that name them.
    /// </summary>
    private static bool Touche(string type, string id, string geste, List<string> segments) => (type, segments) switch
    {
        ("qemu" or "lxc", ["nodes", _, var genre, var numero, ..]) => genre == type && numero == id,
        ("nodes", ["nodes", var noeud, "qemu" or "lxc", .. var suite]) => noeud == id && suite.Count == 0 && geste == Convertir,
        ("nodes", ["nodes", var noeud, ..]) => noeud == id,
        ("osd" or "storage", _) => segments.Zip(segments.Skip(1)).Any(s => s.First == type && s.Second == id),
        ("replication", ["cluster", "replication", var replication]) => replication == id,
        ("resources" or "rules" or "groups", ["cluster", "ha", var genre, var objet, ..]) => genre == type && objet == id,
        _ => false
    };

    /// <summary>True if the command runs on a signed node, or removes it from another one.</summary>
    private bool CouvreCommandeNoeud(string geste, CommandeNoeud commande)
    {
        var argument = commande.Arguments.Count > 0 ? commande.Arguments[0] : null;
        // Without a node, the core only asks before it opens a screen: nothing runs.
        if (commande.Noeud.Length == 0 && argument is null)
            return Cibles.Any(c => c.StartsWith("nodes/", StringComparison.Ordinal));
        // Any OSD that is down, whatever its node.
        if (commande.Commande == "osd-purge")
            return argument is not null && Cibles.Contains("osd/" + argument, StringComparer.Ordinal);
        // "Unlock" and the files of a lost guest name their guest too: the node alone would open every other one on it.
        var nomme = geste == Deverrouiller ? argument : commande.Commande is "conf-move" or "conf-drop" ? argument?.Split(':').ElementAtOrDefault(1) ?? "" : null;
        var invites = Cibles.Where(c => c.StartsWith("qemu/", StringComparison.Ordinal) || c.StartsWith("lxc/", StringComparison.Ordinal)).ToList();
        if (nomme is not null && invites.Count > 0 && !invites.Any(c => c.Split('/')[1] == nomme))
            return false;
        var noeud = argument is not null && commande.Commande is "delnode" or "node-forget" or "conf-move" or "conf-drop" ? argument!.Split(':')[0] : commande.Noeud;
        return Cibles.Contains("nodes/" + noeud, StringComparer.Ordinal);
    }

    /// <summary>Refresh of a template: it deletes the old one, then creates it again under the same number.</summary>
    private const string RafraichirModele = "1479";

    /// <summary>Conversion of a container: privileged or not.</summary>
    private const string Convertir = "1146";

    /// <summary>"Unlock" of a guest, container included.</summary>
    private const string Deverrouiller = "1157";

    /// <summary>
    ///     Guest named by the path ("qemu/104", "lxc/201") under <c>nodes/&lt;nœud&gt;/</c>, otherwise null: the object of an execution
    ///     (<see cref="RegistrePortees" />).
    /// </summary>
    public static string? InviteDe(ProxmoxWrite? ecriture) =>
        ecriture is not null && ProxmoxPaths.IsSafePath(ecriture.Path) && Segments(ecriture.Path) is ["nodes", _, "qemu" or "lxc", _, ..] s
            ? $"{s[2]}/{s[3]}"
            : null;

    internal static List<string> Segments(string chemin) =>
        [.. chemin.Split('?', 2)[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)];

    /// <summary>
    ///     True if the scope covers the free-form command with fingerprint <paramref name="empreinte" />: same person, datacenter, job and action as <see cref="Couvre" />, and
    ///     the target <c>commande/&lt;empreinte&gt;</c> and the targeted guest (<paramref name="invite" />, "qemu/104") among its own: the exact
    ///     command and its VM are part of what the passkey signed (one VM per command); without a readable guest, refused.
    /// </summary>
    public bool CouvreCommande(Ordre ordre, string empreinte, string? invite, DateTimeOffset maintenant) =>
        invite is not null && Cibles.Contains(PrefixeCommande + empreinte, StringComparer.Ordinal) && Cibles.Contains(invite, StringComparer.Ordinal)
        && PermetEmetteur(ordre, maintenant);

    /// <summary>Target of a free-form command: "commande/" followed by the SHA-256 fingerprint (64 lowercase hexadecimal characters).</summary>
    public const string PrefixeCommande = GuestCommandRules.FingerprintTargetPrefix;

    private static bool EstCible(string cible)
    {
        if (cible.StartsWith(PrefixeCommande, StringComparison.Ordinal))
            return EstEmpreinte(cible[PrefixeCommande.Length..]);
        if (OuvertureSignee.EstCible(cible))
            return cible is OuvertureSignee.Ecran or OuvertureSignee.Terminal || EstEmpreinte(cible[OuvertureSignee.PrefixeFichier.Length..]);
        var parties = cible.Split('/');
        return parties is ["qemu" or "lxc" or "nodes" or "storage" or "osd" or "replication" or "resources" or "rules" or "groups", { Length: > 0 and <= 64 } id]
               && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' || (c == ':' && parties[0] == "resources"));
    }

    private static bool EstEmpreinte(string texte) => texte.Length == 64 && texte.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
