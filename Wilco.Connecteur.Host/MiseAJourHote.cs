using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.MiseAJour;

namespace Wilco.Connecteur.Host;

/// <summary>
///     <c>maj</c> command, called by the VM's update tool in a disposable container of the RUNNING image (already
///     verified), without network, configuration read-only; and by the operator. All the rules are those of
///     <see cref="ReglesMiseAJour" />; one output line, read by the script:
///     <list type="bullet">
///         <item><c>maj decider --manifeste f --signature f</c>: <c>rien</c>, <c>attendre &lt;code&gt;</c>, <c>refuser &lt;code&gt;</c>, or
///         <c>appliquer &lt;image@sha256:…&gt; &lt;mode&gt; &lt;version&gt; &lt;minutes&gt; &lt;archive&gt;</c> (archive: signed "sha256:…"
///         of the archive, "-" in registry mode).</item>
///         <item><c>maj sante --version v --bascule iso</c>: <c>ok</c>, <c>attendre</c> or <c>retour-arriere</c>.</item>
///         <item><c>maj source</c>: the manifest source and the requested version ("&lt;source&gt; &lt;version&gt;"), empty without request.</item>
///         <item><c>maj demander &lt;version&gt;</c> (operator, on the VM) and <c>maj etat</c>.</item>
///         <item>Installation (writable configuration): <c>maj regler --fenetre … [--delai N] [--source URL]</c> and <c>maj cle &lt;
///         cle-images.pem</c>
///         (pinned public key, ECDSA P-256; a private key is refused).</item>
///     </list>
/// </summary>
internal static class MiseAJourHote
{
    public static int Executer(string[] args, OptionsMiseAJour options, TextReader entree, TextWriter sortie, TextWriter erreurs, DateTimeOffset maintenant)
    {
        var dossier = new DossierMiseAJour(options.Dossier, options.Fenetre, NullLogger.Instance);
        switch (args)
        {
            case ["decider", ..]:
            {
                if (Option(args, "--manifeste") is not { } fichier || Option(args, "--signature") is not { } fichierSignature)
                    return Usage(erreurs);
                var demande = dossier.Lire<DemandeMiseAJour>(DossierMiseAJour.Demande);
                var manifeste = File.Exists(fichier) ? File.ReadAllBytes(fichier) : null;
                var signature = File.Exists(fichierSignature) ? File.ReadAllText(fichierSignature) : null;
                var cle = File.Exists(options.ClePublique) ? File.ReadAllText(options.ClePublique) : null;
                var decision = ReglesMiseAJour.Decider(demande, manifeste, signature, cle, ClientTunnel.VersionImage, FenetreMaintenance.Lire(options.Fenetre),
                    maintenant);
                sortie.WriteLine(decision.Issue switch
                {
                    IssueDecision.Rien => "rien",
                    IssueDecision.Attendre => "attendre " + decision.Code,
                    IssueDecision.Refuser => "refuser " + decision.Code,
                    _ => string.Join(' ', "appliquer", decision.Reference, decision.Mode, demande!.Version,
                        ((int)ReglesMiseAJour.DelaiSante(options.DelaiSanteMinutes).TotalMinutes).ToString(CultureInfo.InvariantCulture),
                        decision.Archive ?? "-")
                });
                return 0;
            }
            case ["sante", ..]:
            {
                if (Option(args, "--version") is not { } version
                    || !DateTimeOffset.TryParse(Option(args, "--bascule"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var bascule))
                    return Usage(erreurs);
                var issue = ReglesMiseAJour.Sante(dossier.Lire<SigneVivant>(DossierMiseAJour.Vivant), version, bascule, maintenant,
                    ReglesMiseAJour.DelaiSante(options.DelaiSanteMinutes));
                sortie.WriteLine(issue switch { IssueSante.Ok => "ok", IssueSante.Attendre => "attendre", _ => "retour-arriere" });
                return 0;
            }
            case ["source"]:
            {
                var demande = dossier.Lire<DemandeMiseAJour>(DossierMiseAJour.Demande);
                if (demande is not null && ReglesMiseAJour.VersionValide(demande.Version) && !string.IsNullOrWhiteSpace(options.Source))
                    sortie.WriteLine($"{options.Source.Trim().TrimEnd('/')} {demande.Version}");
                return 0;
            }
            case ["demander", var version]:
                if (!ReglesMiseAJour.VersionValide(version))
                    return Usage(erreurs);
                dossier.Demander(new DemandeMiseAJour(version, maintenant, "local", null));
                sortie.WriteLine($"Mise à jour vers {version} demandée : appliquée dans la prochaine fenêtre ({options.Fenetre ?? "aucune fenêtre réglée"}).");
                return 0;
            case ["etat"]:
            {
                var etat = dossier.Etat();
                sortie.WriteLine($"Version {ClientTunnel.VersionImage} ; fenêtre {etat?.Fenetre ?? "aucune"} ; demandée {etat?.Demandee ?? "aucune"} ; "
                                 + $"dernier passage {etat?.Issue ?? "aucun"} {etat?.Code} {etat?.Version} {etat?.Le:u}".TrimEnd());
                return 0;
            }
            case ["regler", ..]:
            {
                var (racine, erreur) = Regler(LireConfiguration(), Option(args, "--fenetre"), Option(args, "--delai"), Option(args, "--source"));
                if (racine is null)
                {
                    erreurs.WriteLine(erreur);
                    return 2;
                }

                new FichiersConnecteur(Enroleur.DossierDefaut).EcrireTexte("connecteur.json", racine.ToJsonString(_Json));
                sortie.WriteLine("Mise à jour réglée ; redémarrer le connecteur pour que le cœur voie la fenêtre.");
                return 0;
            }
            case ["cle"]:
            {
                var pem = entree.ReadToEnd();
                if (EmpreinteCle(pem) is not { } empreinte)
                {
                    erreurs.WriteLine("Clé publique ECDSA P-256 (PEM) attendue sur l'entrée : rien n'est écrit.");
                    return 2;
                }

                // Where "maj decider" reads it: the ClePublique setting, folder included.
                new FichiersConnecteur(Path.GetDirectoryName(Path.GetFullPath(options.ClePublique)) ?? Enroleur.DossierDefaut)
                    .EcrireTexte(Path.GetFileName(options.ClePublique), pem.Trim() + "\n");
                sortie.WriteLine($"Clé de publication épinglée, empreinte SHA-256 {empreinte} : à comparer avec celle de la publication.");
                return 0;
            }
            default:
                return Usage(erreurs);
        }
    }

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true };

    private static JsonObject LireConfiguration()
    {
        var fichier = Path.Combine(Enroleur.DossierDefaut, "connecteur.json");
        return File.Exists(fichier) ? JsonNode.Parse(File.ReadAllText(fichier)) as JsonObject ?? [] : [];
    }

    /// <summary>
    ///     <c>Connecteur:MiseAJour</c> section set (readable window, delay of 2 to 60 min, https:// or file:/// source); null and the refusal if
    ///     a value is malformed. The other settings and sections stay as they are.
    /// </summary>
    internal static (JsonObject? Racine, string? Erreur) Regler(JsonObject racine, string? fenetre, string? delai, string? source)
    {
        if (fenetre is null && delai is null && source is null)
            return (null, "Usage : maj regler [--fenetre \"dim 02:00-04:00\"] [--delai <2-60>] [--source https://…|file:///…]");
        if (fenetre is not null && FenetreMaintenance.Lire(fenetre) is null)
            return (null, "Fenêtre illisible : « jours HH:MM-HH:MM » (jours lun,mar,mer,jeu,ven,sam,dim ou *), plages séparées par « ; ».");
        int? minutes = null;
        if (delai is not null)
        {
            if (!int.TryParse(delai, NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m is < 2 or > 60)
                return (null, "Délai de santé : de 2 à 60 minutes.");
            minutes = m;
        }

        if (source is not null && !(Uri.TryCreate(source.Replace("{version}", "0", StringComparison.Ordinal), UriKind.Absolute, out var uri)
                                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile)))
            return (null, "Source : une adresse https://… ou file:///… (« {version} » remplacé par la version demandée).");
        var copie = racine.DeepClone().AsObject();
        if (copie[OptionsHote.Section] is not JsonObject section)
            copie[OptionsHote.Section] = section = [];
        if (section[nameof(OptionsHote.MiseAJour)] is not JsonObject maj)
            section[nameof(OptionsHote.MiseAJour)] = maj = [];
        if (fenetre is not null)
            maj[nameof(OptionsMiseAJour.Fenetre)] = fenetre.Trim();
        if (minutes is not null)
            maj[nameof(OptionsMiseAJour.DelaiSanteMinutes)] = minutes;
        if (source is not null)
            maj[nameof(OptionsMiseAJour.Source)] = source.Trim();
        return (copie, null);
    }

    /// <summary>SHA-256 (SPKI) fingerprint of an ECDSA P-256 public key in PEM; null for any other key, and always for a private key.</summary>
    internal static string? EmpreinteCle(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem) || pem.Contains("PRIVATE", StringComparison.Ordinal))
            return null;
        try
        {
            using var cle = ECDsa.Create();
            cle.ImportFromPem(pem);
            return cle.KeySize == 256 ? Convert.ToHexStringLower(SHA256.HashData(cle.ExportSubjectPublicKeyInfo())) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Option(string[] args, string nom)
    {
        var i = Array.IndexOf(args, nom);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static int Usage(TextWriter erreurs)
    {
        erreurs.WriteLine("Usage : maj decider --manifeste <fichier> --signature <fichier> | maj sante --version <v> --bascule <iso> | maj source | "
                          + "maj demander <version> | maj etat | maj regler --fenetre … [--delai N] [--source URL] | maj cle < cle-images.pem");
        return 2;
    }
}
