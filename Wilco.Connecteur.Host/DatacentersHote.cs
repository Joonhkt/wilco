using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Connecteur.Host;

/// <summary>
///     Datacenters served by the connector: <c>wilco-connecteur datacenter ajouter|retirer …</c> writes the entry of
///     <c>connecteur.json</c> and the token secret to <c>secrets/&lt;id&gt;.secret</c> (0400), without editing JSON by hand. The secret
///     is read from input, never as an argument or on screen. To do BEFORE linking: as soon as it is done, the core sends this
///     datacenter to the connector. The service reads the configuration again when it restarts.
/// </summary>
internal static partial class DatacentersHote
{
    public const string DossierSecrets = "secrets";

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };

    /// <summary>Add request read from the arguments (never the secret).</summary>
    internal sealed record Ajout(string Id, string Nom, string Url, string JetonId, string? Empreinte, IReadOnlyList<string> Secours,
        DatacenterProtection Protection, string? Ac = null);

    /// <summary>Arguments of <c>datacenter ajouter &lt;id&gt; --nom … --url … --jeton-id … [--empreinte …] [--ac &lt;fichier.pem&gt;] [--secours …]
    /// [--protection test|production]</c> ; <c>--ac</c>: pinned CA (that of the cluster, <c>/etc/pve/pve-root-ca.pem</c>), file placed in the
    /// configuration folder.</summary>
    public static (Ajout? Ajout, string? Erreur) LireAjout(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || !IdValide(args[0]))
            return (null, "Identifiant du datacenter attendu (celui de wilco : lettres, chiffres, « . », « _ », « - »).");
        var valeurs = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Count)
                return (null, $"Option incomplète : {args[i]}.");
            if (args[i] is not ("--nom" or "--url" or "--jeton-id" or "--empreinte" or "--ac" or "--secours" or "--protection" or "--dossier"))
                return (null, $"Option inconnue : {args[i]}.");
            (valeurs.TryGetValue(args[i], out var liste) ? liste : valeurs[args[i]] = []).Add(args[i + 1]);
        }

        string? Une(string nom) => valeurs.TryGetValue(nom, out var l) ? l[^1].Trim() : null;
        var url = ProxmoxValidator.NormalizeUrl(Une("--url"));
        var secours = ProxmoxValidator.NormalizeFallbackUrls(valeurs.GetValueOrDefault("--secours"));
        var protection = DatacenterProtection.Production;
        if (Une("--protection") is { } texte && !Enum.TryParse(texte, true, out protection))
            return (null, "--protection : test ou production.");
        var erreur = string.IsNullOrWhiteSpace(Une("--nom")) ? "--nom attendu."
            : ProxmoxValidator.ApiUrl(url) is not null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "--url : https://<nœud>:8006 attendu."
            : ProxmoxValidator.FallbackUrls(url, secours) is { } e ? $"--secours : {e}"
            : ProxmoxValidator.TokenId(Une("--jeton-id")) is not null ? "--jeton-id : utilisateur@realm!jeton attendu."
            : ProxmoxValidator.TlsFingerprint(Une("--empreinte")) is not null ? "--empreinte : SHA-256 (AA:BB:…) attendue."
            : Une("--ac") is { } ac && !AcRegex().IsMatch(ac) ? "--ac : nom d'un fichier .pem du dossier de la configuration attendu (sans chemin)."
            : null;
        return erreur is not null
            ? (null, erreur)
            : (new Ajout(args[0], Une("--nom")!, url, Une("--jeton-id")!, ProxmoxValidator.NormalizeFingerprint(Une("--empreinte")), secours, protection,
                Une("--ac")), null);
    }

    /// <summary>Configuration with the datacenter added (or replaced, same identifier); the rest of the section is kept as is.</summary>
    public static JsonObject Ajouter(JsonObject racine, Ajout ajout, string fichierSecret, string? fichierAc = null)
    {
        var (copie, liste) = Liste(racine);
        var ancienne = liste.FirstOrDefault(d => d?[nameof(DatacenterHote.Id)]?.GetValue<string>() == ajout.Id) as JsonObject;
        Retirer(liste, ajout.Id);
        var entree = new JsonObject
        {
            [nameof(DatacenterHote.Id)] = ajout.Id, [nameof(DatacenterHote.Nom)] = ajout.Nom, [nameof(DatacenterHote.Url)] = ajout.Url,
            [nameof(DatacenterHote.JetonId)] = ajout.JetonId, [nameof(DatacenterHote.FichierSecret)] = fichierSecret,
            [nameof(DatacenterHote.Protection)] = ajout.Protection.ToString(),
            [nameof(DatacenterHote.Secours)] = new JsonArray([.. ajout.Secours.Select(s => (JsonNode?)JsonValue.Create(s))])
        };
        if (ajout.Empreinte is { } empreinte)
            entree[nameof(DatacenterHote.Empreinte)] = empreinte;
        if (fichierAc is not null)
            entree[nameof(DatacenterHote.FichierAc)] = fichierAc;
        // What the command does not ask for, written by hand in the file: kept, not erased.
        foreach (var champ in (string[])[nameof(DatacenterHote.Noeuds), nameof(DatacenterHote.FichierCleSsh), nameof(DatacenterHote.Nature), nameof(DatacenterHote.PoolsClients)])
            if (ancienne?.FirstOrDefault(c => c.Key.Equals(champ, StringComparison.OrdinalIgnoreCase)).Value is { } valeur)
                entree[champ] = valeur.DeepClone();
        liste.Add(entree);
        return copie;
    }

    /// <summary>Configuration without the datacenter; false if it was not there.</summary>
    public static (JsonObject Racine, bool Retire) Retirer(JsonObject racine, string id)
    {
        var (copie, liste) = Liste(racine);
        return (copie, Retirer(liste, id));
    }

    /// <summary>Path of the secret file of a datacenter, in the configuration folder.</summary>
    public static string FichierSecret(string dossier, string id) => Path.Combine(dossier, DossierSecrets, id + ".secret");

    /// <summary><c>datacenter ajouter|retirer</c> command; secret read from input (first line), never displayed.</summary>
    public static int Executer(IReadOnlyList<string> args, TextReader entree, TextWriter sortie, TextWriter erreurs)
    {
        var dossier = Dossier(args);
        var configuration = Path.Combine(dossier, "connecteur.json");
        var racine = File.Exists(configuration) ? JsonNode.Parse(File.ReadAllText(configuration)) as JsonObject ?? [] : [];
        var fichiers = new FichiersConnecteur(dossier);
        switch (args.Count > 1 ? args[0] : "")
        {
            case "ajouter":
            {
                var (ajout, erreur) = LireAjout([.. args.Skip(1)]);
                if (ajout is null)
                {
                    erreurs.WriteLine(erreur);
                    return 2;
                }

                var fichierAc = ajout.Ac is null ? null : Path.Combine(dossier, ajout.Ac);
                if (fichierAc is not null && CaCertificatePem.Validate(File.Exists(fichierAc) ? File.ReadAllText(fichierAc) : null) is { } raisonAc)
                {
                    erreurs.WriteLine($"--ac : {fichierAc} illisible ({raisonAc}) : rien n'est écrit.");
                    return 2;
                }

                var secret = (entree.ReadLine() ?? "").Trim();
                if (ProxmoxValidator.TokenSecret(secret, required: true) is not null)
                {
                    erreurs.WriteLine("Secret du jeton attendu sur l'entrée (une ligne, sans espace) : rien n'est écrit.");
                    return 2;
                }

                var fichier = FichierSecret(dossier, ajout.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(fichier)!);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(Path.GetDirectoryName(fichier)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                fichiers.EcrireSecret(Path.Combine(DossierSecrets, ajout.Id + ".secret"), secret);
                fichiers.EcrireTexte("connecteur.json", Ajouter(racine, ajout, fichier, fichierAc).ToJsonString(_Json));
                sortie.WriteLine($"Datacenter {ajout.Id} ({ajout.Url}, {ajout.JetonId}) ajouté ; redémarrer le connecteur pour le servir.");
                return 0;
            }
            case "retirer" when IdValide(args[1]):
            {
                var (sans, retire) = Retirer(racine, args[1]);
                if (retire)
                    fichiers.EcrireTexte("connecteur.json", sans.ToJsonString(_Json));
                File.Delete(FichierSecret(dossier, args[1]));
                sortie.WriteLine(retire ? $"Datacenter {args[1]} retiré, secret effacé ; redémarrer le connecteur." : $"Datacenter {args[1]} absent.");
                return 0;
            }
            default:
                erreurs.WriteLine("Usage : datacenter ajouter <id> --nom <nom> --url https://<nœud>:8006 --jeton-id <utilisateur@realm!jeton> "
                                  + "[--empreinte AA:BB:…] [--ac <fichier.pem>] [--secours <url>] [--protection test|production] < secret ; datacenter retirer <id>");
                return 2;
        }
    }

    internal static bool IdValide(string? id) => id is not null && IdRegex().IsMatch(id);

    private static string Dossier(IReadOnlyList<string> args)
    {
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i] == "--dossier")
                return args[i + 1];
        return Enroleur.DossierDefaut;
    }

    private static (JsonObject Copie, JsonArray Liste) Liste(JsonObject racine)
    {
        var copie = racine.DeepClone().AsObject();
        if (copie[OptionsHote.Section] is not JsonObject section)
            copie[OptionsHote.Section] = section = [];
        if (section[nameof(OptionsHote.Datacenters)] is not JsonArray liste)
            section[nameof(OptionsHote.Datacenters)] = liste = [];
        return (copie, liste);
    }

    private static bool Retirer(JsonArray liste, string id)
    {
        var avant = liste.Count;
        foreach (var vieux in liste.Where(d => d?[nameof(DatacenterHote.Id)]?.GetValue<string>() == id).ToList())
            liste.Remove(vieux);
        return liste.Count != avant;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\\z")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,79}\.pem\z")]
    private static partial Regex AcRegex();
}
