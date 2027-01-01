using System.Text.Json;
using System.Text.RegularExpressions;
using Wilco.Connecteur.Proxmox;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone.Passkeys;

/// <summary>
///     Judges what an order sends against the action the person signed, with <see cref="TableGestes" />: the only link between the signature and what is
///     done. Closed list, refused by default. Pure, no state.
/// </summary>
internal static partial class JugeGestes
{
    /// <summary>Fields the core sends several times: ranges of a subnet, nodes of a mapping. A PBS also reads a list as a repeated field.</summary>
    private static readonly string[] _Repetables = ["dhcp-range", "map"];

    private static readonly Dictionary<string, List<Regle>> _Gestes = Lire(TableGestes.Texte);

    /// <summary>
    ///     True if the order is a call of this action. <paramref name="ecriture" />: the request about to leave, null outside the Proxmox API (node command,
    ///     board, arming question).
    /// </summary>
    public static bool Permet(PorteePasskey portee, string geste, Ordre ordre, ProxmoxWrite? ecriture)
    {
        // The core only asks if it is armed, nothing leaves: the signature of the action is enough.
        if (ecriture is null && ordre.Corps is Geste { Nom: GestesVeto.Armement })
            return true;
        if (!_Gestes.TryGetValue(geste, out var regles))
            return false;
        return (ordre.Corps, ecriture) switch
        {
            // The command that cleans a template: its request is the one the agent of its VM gets (CatalogueVm.Nettoyage).
            (CommandeNoeud, not null) => regles.OfType<RegleNettoyage>().Any() && !ecriture.DejaEnvoyee
                                         && (EstCreee(ecriture) || PorteePasskey.InviteDe(ecriture) is { } vm && portee.Cibles.Contains(vm, StringComparer.Ordinal)),
            (CommandeNoeud commande, null) => PermetCommande(portee, geste, regles, commande),
            (Geste carte, null) => regles.OfType<RegleCarte>().Any(r => r.Nom == NomCarte(carte)),
            (Geste vm, not null) when CatalogueVm.EstGesteVm(vm) => regles.OfType<RegleVm>().Any(r => r.Nom == vm.Nom),
            (_, not null) => Appel.Lire(ecriture, ordre.Corps is Ecriture { Cible: CibleEcriture.Pbs }) is { } appel
                             && regles.OfType<RegleEcriture>().Any(r => r.Permet(appel, portee.Cibles)),
            _ => false
        };
    }

    /// <summary>
    ///     Kind of an order that an operation sends once only, null for any other: the connector says if it already let one through
    ///     (<see cref="ProxmoxWrite.DejaEnvoyee" />).
    /// </summary>
    public static string? SorteUnique(ProxmoxWrite ecriture) =>
        ecriture.Method == HttpMethod.Post && PorteePasskey.InviteDe(ecriture) is not null && FinDe(PorteePasskey.Segments(ecriture.Path)) is var fin && _Uniques.Contains(fin)
            ? fin
            : null;

    private static readonly HashSet<string> _Uniques =
        [CatalogueVm.CheminAgentExec, .. _Gestes.Values.SelectMany(r => r).OfType<RegleEcriture>().Where(r => r.Unique).Select(r => FinDe(r.Chemin.Split('/')))];

    /// <summary>What follows the guest in a path <c>nodes/{node}/{kind}/{number}/…</c>.</summary>
    private static string FinDe(IEnumerable<string> segments) => string.Join('/', segments.Skip(4));

    private static bool EstCreee(ProxmoxWrite ecriture) => ecriture.Origine is OrigineInvite.Creee or OrigineInvite.NonJugee;

    /// <summary>Actions of the table on this object ("11": 1111, 1112…), those that send the fewest things first.</summary>
    public static IEnumerable<string> Famille(string objet) =>
        _Gestes.Where(g => g.Key.StartsWith(objet, StringComparison.Ordinal)).OrderBy(g => g.Value.Count).Select(g => g.Key);

    /// <summary>Every action that this order, still without a number, can be a call of, those that send the fewest things first.</summary>
    public static IReadOnlyList<string> GestesDe(Ordre ordre, ProxmoxWrite? ecriture)
    {
        var toute = new PorteePasskey(ordre.Connecteur, ordre.Datacenter ?? "", ordre.Emetteur.Oid ?? "", [.. _Gestes.Keys],
            PorteePasskey.InviteDe(ecriture) is { } invite ? [invite] : [], 1, ordre.Expire, null);
        return [.. _Gestes.Where(g => !g.Key.StartsWith('@') && Permet(toute, g.Key, ordre, ecriture)).OrderBy(g => g.Value.Count).Select(g => g.Key)];
    }

    private static bool PermetCommande(PorteePasskey portee, string geste, List<Regle> regles, CommandeNoeud commande) =>
        // They act on the node that runs them, the one a scope signs: another name would only mislead.
        !(commande.Commande is "ha-enable" or "ha-disable" && commande.Arguments.Count > 0)
        && regles.OfType<RegleCommande>().Any(r => r.Nom == commande.Commande && (r.Avec is null || portee.PermetGeste(geste[..2] + r.Avec)));

    /// <summary>
    ///     Name of a board action in the table: its own, or "redfish:" and the last word of the action in the path. A reset of the machine carries its type
    ///     instead, and nothing else in its body.
    /// </summary>
    private static string? NomCarte(Geste geste)
    {
        if (geste.Nom != GestesBmc.RedfishAction)
            return geste.Nom;
        if (geste.Contenu is not { } json || Catalogue.Argument(geste, GestesBmc.Corps) != Catalogue.Empreinte(json))
            return null;
        try
        {
            using var corps = JsonDocument.Parse(json);
            if (corps.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var chemin = Catalogue.Argument(geste, GestesBmc.Chemin) ?? "";
            if (chemin.AsSpan().ContainsAny("?#%\\"))
                return null;
            // Some boards announce their actions with a final slash.
            if (!RemiseEnRoute().IsMatch(chemin))
                return "redfish:" + chemin.TrimEnd('/').Split('.', '/')[^1];
            return corps.RootElement.EnumerateObject().ToList() is [{ Name: "ResetType", Value: { ValueKind: JsonValueKind.String } type }]
                ? "redfish:" + type.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^/redfish/v1/Systems/[^/]+/Actions/ComputerSystem\\.Reset/?\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemiseEnRoute();

    /// <summary>
    ///     True if the text, never empty, is one of the choices <c>a|b</c>, where <c>#</c> is a number and <c>*</c> any text up to the next comma, so that
    ///     it does not run over the options of a disk; <c>*</c> alone is any text.
    /// </summary>
    private static bool Correspond(string motif, string texte) =>
        texte.Length > 0 && motif.Split('|').Any(choix => choix == "#"
            ? texte.All(char.IsAsciiDigit)
            : choix == "*" || Suit(choix, texte));

    private static bool Suit(ReadOnlySpan<char> motif, ReadOnlySpan<char> texte)
    {
        var etoile = motif.IndexOf('*');
        if (etoile < 0)
            return motif.SequenceEqual(texte);
        if (!texte.StartsWith(motif[..etoile]))
            return false;
        var suite = motif[(etoile + 1)..];
        var reste = texte[etoile..];
        while (!Suit(suite, reste))
        {
            if (reste.IsEmpty || reste[0] == ',')
                return false;
            reste = reste[1..];
        }

        return true;
    }

    /// <summary><c>net#</c> is "net" and a number.</summary>
    private static bool EstChamp(string motif, string nom) =>
        motif.EndsWith('#')
            ? nom.StartsWith(motif[..^1], StringComparison.Ordinal) && Correspond("#", nom[(motif.Length - 1)..])
            : motif == nom;

    /// <summary>A write cut into what the rules look at.</summary>
    private sealed record Appel(bool Pbs, ProxmoxWrite Ecriture, IReadOnlyList<string> Segments, IReadOnlyList<KeyValuePair<string, string>> Champs)
    {
        /// <summary>
        ///     Null if Proxmox could read other fields than these: it lets the query replace the form, cuts it at ";" too, and takes one of the values of a
        ///     repeated field. The core only puts a query on a deletion.
        /// </summary>
        public static Appel? Lire(ProxmoxWrite ecriture, bool pbs)
        {
            if (!ProxmoxPaths.IsSafePath(ecriture.Path))
                return null;
            var parties = ecriture.Path.Split('?', 2);
            if (parties.Length == 2 && (ecriture.Method != HttpMethod.Delete || parties[1].Contains(';', StringComparison.Ordinal)))
                return null;
            var requete = parties.Length < 2 ? [] : parties[1].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(paire =>
            {
                var champ = paire.Replace('+', ' ').Split('=', 2);
                return KeyValuePair.Create(Uri.UnescapeDataString(champ[0]), champ.Length < 2 ? "" : Uri.UnescapeDataString(champ[1]));
            });
            var champs = (ecriture.Form ?? []).Where(c => c.Value is not null).Select(c => KeyValuePair.Create(c.Key, c.Value!)).Concat(requete).ToList();
            if (champs.GroupBy(c => c.Key, StringComparer.Ordinal)
                .Any(g => g.Count() > 1 && !_Repetables.Contains(g.Key, StringComparer.Ordinal) && !(pbs && g.Key == "delete")))
                return null;
            return new Appel(pbs, ecriture, PorteePasskey.Segments(ecriture.Path), [.. champs.Where(c => c.Key != "digest")]);
        }

        public IEnumerable<string> Valeurs(string nom) => Champs.Where(c => c.Key == nom).Select(c => c.Value);
    }

    private abstract record Regle;

    /// <param name="Nom">Wire word of the command.</param>
    /// <param name="Avec">Function of the same object that the signature must name as well.</param>
    private sealed record RegleCommande(string Nom, string? Avec) : Regle;

    private sealed record RegleVm(string Nom) : Regle;

    private sealed record RegleCarte(string Nom) : Regle;

    /// <summary>The command that cleans a template.</summary>
    private sealed record RegleNettoyage : Regle;

    private sealed record RegleEcriture(bool Pbs, string Methode, string Chemin) : Regle
    {
        /// <summary>Closed list of fields, if there is one.</summary>
        public List<string>? Seuls { get; set; }

        public List<string> Sans { get; } = [];
        public List<(string Nom, string Valeur)> Avec { get; } = [];

        /// <summary>Contents of the volume named by the path.</summary>
        public string? Volume { get; set; }

        /// <summary>The guest must be among the signed targets.</summary>
        public bool Nomme { get; set; }

        /// <summary>Only on a guest created under the same operation number.</summary>
        public bool Creee { get; set; }

        /// <summary>One order for each operation.</summary>
        public bool Unique { get; set; }

        public bool Permet(Appel appel, IReadOnlyList<string> cibles) =>
            Pbs == appel.Pbs && Methode == appel.Ecriture.Method.Method && PermetChemin(appel.Segments)
            && (!Creee || EstCreee(appel.Ecriture)) && !(Unique && appel.Ecriture.DejaEnvoyee)
            && (Volume is null || appel.Segments[^1].Split(':', 2) is [_, var contenu] && contenu.Split('/', 2) is [var sorte, _] && Correspond(Volume, sorte))
            && (!Nomme || InviteDe(appel.Segments) is { } invite && cibles.Contains(invite, StringComparer.Ordinal))
            // A streamed body leaves in place of the form: only a rule that looks at no field may let it pass.
            && (appel.Ecriture.StreamedBody ? Seuls is null && Sans.Count == 0 && Avec.Count == 0 : PermetChamps(appel));

        private bool PermetChamps(Appel appel) =>
            (Seuls is null || appel.Champs.All(EstPermis))
            && !Sans.Any(nom => appel.Valeurs(nom).Any())
            && Avec.All(c => appel.Valeurs(c.Nom).Any() && appel.Valeurs(c.Nom).All(v => Correspond(c.Valeur, v)));

        /// <summary>Each key of <c>delete</c> is listed for itself; Proxmox also cuts it at ";" and spaces: such a key is not listed.</summary>
        private bool EstPermis(KeyValuePair<string, string> champ) =>
            champ.Key == "delete"
                ? champ.Value.Split(',').All(cle => Seuls!.Any(m => m.StartsWith("delete:", StringComparison.Ordinal) && EstChamp(m["delete:".Length..], cle)))
                : Seuls!.Any(m => m.Split('=', 2) is var motif && EstChamp(motif[0], champ.Key) && (motif.Length < 2 || Correspond(motif[1], champ.Value)));

        private bool PermetChemin(IReadOnlyList<string> segments) =>
            Chemin.StartsWith("wall/", StringComparison.Ordinal)
                ? _Murs.Any(mur => Suit($"{mur}/firewall/{Chemin["wall/".Length..]}", segments))
                : Suit(Chemin.StartsWith("guest", StringComparison.Ordinal) ? "nodes/*/qemu|lxc/*" + Chemin["guest".Length..] : Chemin, segments);

        private static bool Suit(string chemin, IReadOnlyList<string> segments)
        {
            var parties = chemin.Split('/');
            return parties.Length == segments.Count && parties.Zip(segments).All(p => Correspond(p.First, p.Second));
        }

        /// <summary>Firewalls of the cluster, a node, a VNet and a guest.</summary>
        private static readonly string[] _Murs = ["cluster", "nodes/*", "cluster/sdn/vnets/*", "nodes/*/qemu|lxc/*"];

        /// <summary>Guest a call touches, as in the targets of a scope: the guest itself, or the owner of a backup.</summary>
        private static string? InviteDe(IReadOnlyList<string> segments) => segments switch
        {
            ["nodes", _, "qemu" or "lxc", var id, ..] => $"{segments[2]}/{id}",
            ["nodes", _, "storage", _, "content", var volume] => ProprietaireDe(volume),
            _ => null
        };
    }

    /// <summary>Guest of a backup volume: <c>store:backup/vzdump-qemu-104-…</c> or <c>store:backup/vm/104/…</c>.</summary>
    internal static string? ProprietaireDe(string volume)
    {
        if (volume.Split(":backup/", 2) is not [_, var fichier])
            return null;
        var parties = fichier.StartsWith("vzdump-", StringComparison.Ordinal) ? fichier["vzdump-".Length..].Split('-') : fichier.Split('/');
        return parties switch
        {
            ["vm" or "qemu", var id, ..] when Correspond("#", id) => "qemu/" + id,
            ["ct" or "lxc", var id, ..] when Correspond("#", id) => "lxc/" + id,
            _ => null
        };
    }

    /// <summary>Reads the table; it is part of the program: a mistake is caught by the first test that uses it.</summary>
    private static Dictionary<string, List<Regle>> Lire(string table)
    {
        var lignes = new List<string>();
        foreach (var ligne in table.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (ligne[0] == ' ')
                lignes[^1] += ligne;
            else
                lignes.Add(ligne);
        }

        var gestes = new Dictionary<string, List<Regle>>(StringComparer.Ordinal);
        foreach (var ligne in lignes)
        {
            var fin = ligne.IndexOf(": ", StringComparison.Ordinal);
            var regles = ligne[(fin + 2)..].Split(';', StringSplitOptions.TrimEntries)
                .SelectMany(regle => LireRegle(regle.Split(' ', StringSplitOptions.RemoveEmptyEntries), gestes)).ToList();
            foreach (var code in ligne[..fin].TrimStart('~').Split(' '))
                foreach (var geste in code[0] == 'g' ? ["11" + code[1..], "12" + code[1..]] : new[] { code })
                    gestes.Add(geste, regles);
        }

        return gestes;
    }

    private static IEnumerable<Regle> LireRegle(string[] mots, Dictionary<string, List<Regle>> groupes) => mots switch
    {
        ["question"] => [],
        ["clean"] => [new RegleNettoyage()],
        ["ssh" or "ssh!", .. var noms] => noms.Select(nom => new RegleCommande(nom, null)),
        ["vm", .. var noms] => noms.Select(nom => new RegleVm(nom)),
        ["board", .. var noms] => noms.Select(nom => new RegleCarte(nom)),
        ["pbs", .. var ecriture] => [LireEcriture(true, ecriture)],
        [var groupe] when groupe[0] == '@' => groupes[groupe],
        // Its actions inside a guest are left out: no action that creates one uses them.
        [var groupe, "own"] when groupe[0] == '@' => groupes[groupe].Where(r => r is not RegleVm).Select(r =>
            r is RegleEcriture e ? e with { Creee = e.Chemin.StartsWith("guest/", StringComparison.Ordinal) } : r),
        [var ssh, .. var noms] when ssh.StartsWith("ssh+", StringComparison.Ordinal) => noms.Select(nom => new RegleCommande(nom, ssh["ssh+".Length..])),
        _ => [LireEcriture(false, mots)]
    };

    private static RegleEcriture LireEcriture(bool pbs, string[] mots)
    {
        var regle = new RegleEcriture(pbs, mots[0], mots[1].Replace("!", "", StringComparison.Ordinal));
        var liste = false;
        foreach (var mot in mots[2..])
        {
            if (liste || mot[0] == '{')
            {
                (regle.Seuls ??= []).Add(mot.Trim('{', '}'));
                liste = mot[^1] != '}';
                continue;
            }

            switch (mot)
            {
                case "own": regle.Creee = true; break;
                case "single": regle.Unique = true; break;
                case "named": regle.Nomme = true; break;
                // The object they count: without it, the call is another one.
                case "replaces" or "counted": regle.Avec.Add(("vmid", "#")); break;
                case "once" or "step" or "each" or "free": break;
                case var _ when mot[0] == '-': regle.Sans.Add(mot[1..]); break;
                case var _ when mot.StartsWith("volume:", StringComparison.Ordinal): regle.Volume = mot["volume:".Length..]; break;
                case var _ when mot.Split('=', 2) is [var nom, var valeur]: regle.Avec.Add((nom, valeur)); break;
                default: throw new FormatException($"Mot inconnu dans la table des gestes : {mot}");
            }
        }

        return regle;
    }
}
