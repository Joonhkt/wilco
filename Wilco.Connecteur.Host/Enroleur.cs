using System.Net;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Connecteur.Host;

/// <summary>
///     <c>enroler</c> command, run on the production's VM:
///     <c>enroler --coeur &lt;url&gt; --jeton &lt;jeton&gt; --empreinte-ac &lt;empreinte&gt; [--dossier /etc/wilco-connecteur] [--empreinte-tls
///     &lt;sha256&gt;]</c>.
///     The VM draws its key (which never leaves it), sends its request with the token, checks the received CA against the pinned
///     fingerprint, displays the link code, waits for the admin to link, then writes key (0400), certificate, CA and <c>connecteur.json</c>.
/// </summary>
internal static class Enroleur
{
    public const string DossierDefaut = "/etc/wilco-connecteur";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>Arguments read; null with a message if one is missing or invalid.</summary>
    internal sealed record Arguments(Uri Coeur, string Jeton, string EmpreinteAc, string Dossier, string? EmpreinteTls)
    {
        public override string ToString() => $"{nameof(Arguments)} {{ Coeur = {Coeur}, Jeton = ***, Dossier = {Dossier} }}";
    }

    internal sealed record ReponseDemande(string Retrait, string Ac);

    internal sealed record ReponseRetrait(string Etat, string? Certificat, string? Ac, string? Tunnel, string? KidCoeur, string? CleCoeur);

    private sealed record Enveloppe<T>(bool Success, T? Data);

    /// <summary><c>--jeton -</c>: token read from the first line of <paramref name="entree" /> (absent from the process list and the history).</summary>
    internal static (Arguments? Arguments, string? Erreur) Lire(IReadOnlyList<string> args, TextReader? entree = null)
    {
        string? Valeur(string nom) => args.Select((a, i) => (a, i)).Where(x => x.a == nom && x.i + 1 < args.Count).Select(x => args[x.i + 1]).FirstOrDefault();
        var coeur = Valeur("--coeur");
        var jeton = Valeur("--jeton");
        if (jeton == "-")
            jeton = entree?.ReadLine()?.Trim();
        var empreinte = Valeur("--empreinte-ac");
        if (!Uri.TryCreate(coeur, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return (null, "--coeur : adresse https du cœur attendue.");
        if (string.IsNullOrWhiteSpace(jeton) || string.IsNullOrWhiteSpace(empreinte))
            return (null, "--jeton et --empreinte-ac sont obligatoires (commande copiée depuis « Ajouter une prod »).");
        return (new Arguments(uri, jeton, empreinte, Valeur("--dossier") ?? DossierDefaut, Valeur("--empreinte-tls")), null);
    }

    public static async Task<int> ExecuterAsync(IReadOnlyList<string> args, TextWriter sortie, TextWriter erreurs, CancellationToken ct,
        HttpMessageHandler? handler = null, TimeSpan? attente = null, TimeSpan? delaiMax = null, TextReader? entree = null)
    {
        var (lus, erreur) = Lire(args, entree);
        if (lus is null)
        {
            await erreurs.WriteLineAsync(erreur);
            return 2;
        }

        using var http = new HttpClient(handler ?? Handler(lus.EmpreinteTls)) { BaseAddress = lus.Coeur, Timeout = TimeSpan.FromSeconds(30) };
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest("CN=wilco-connecteur", cle, HashAlgorithmName.SHA256).CreateSigningRequestPem();

        try
        {
            return await EnrolerAsync(http, lus, cle, csr, sortie, erreurs, attente ?? TimeSpan.FromSeconds(3),
                DateTimeOffset.UtcNow + (delaiMax ?? TimeSpan.FromHours(1)), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await erreurs.WriteLineAsync("Enrôlement interrompu.");
            return 130;
        }
    }

    /// <summary>Outcome of a call to the core: response (null if HTTP refusal), cut (new attempt) or TLS certificate refused (stop).</summary>
    private enum Issue
    {
        Reponse,
        Coupure,
        TlsRefuse
    }

    private static async Task<int> EnrolerAsync(HttpClient http, Arguments lus, ECDsa cle, string csr, TextWriter sortie, TextWriter erreurs,
        TimeSpan attente, DateTimeOffset fin, CancellationToken ct)
    {
        // Request: an unreachable core (network, timeout) is retried until the end of the delay, like the wait for the link; never a stack trace.
        ReponseDemande? demande = null;
        while (true)
        {
            var (issue, reponse) = await AppelerAsync<ReponseDemande>(http, "api/enrolement/demande", new { jeton = lus.Jeton, demande = csr }, lus, erreurs, ct);
            if (issue == Issue.TlsRefuse)
                return 4;
            if (issue == Issue.Reponse)
            {
                demande = reponse;
                break;
            }
            if (DateTimeOffset.UtcNow >= fin)
            {
                await erreurs.WriteLineAsync("wilco injoignable depuis une heure : relancer la commande.");
                return 5;
            }
            await Task.Delay(attente, ct);
        }

        if (demande?.Ac is null)
        {
            await erreurs.WriteLineAsync("Enrôlement refusé : jeton inconnu, déjà utilisé ou expiré.");
            return 3;
        }

        using var ac = X509Certificate2.CreateFromPem(demande.Ac);
        if (!Liaison.MemeEmpreinte(lus.EmpreinteAc, ac))
        {
            await erreurs.WriteLineAsync("AC reçue différente de l'empreinte de la commande : enrôlement arrêté.");
            return 4;
        }

        var code = Liaison.Code(cle.ExportSubjectPublicKeyInfo(), ac.RawData);
        await sortie.WriteLineAsync($"Code de liaison : {code}");
        await sortie.WriteLineAsync("Vérifiez qu'il est le même à l'écran de Wilco, puis validez avec votre passkey.");
        await sortie.WriteLineAsync("S'il montre 6 chiffres, Wilco est plus ancien que ce connecteur : annulez et mettez-le d'abord à jour.");

        while (DateTimeOffset.UtcNow < fin)
        {
            // Network cut while waiting for the link: retried until the end of the delay.
            var (issue, retrait) = await AppelerAsync<ReponseRetrait>(http, "api/enrolement/retrait", new { retrait = demande.Retrait }, lus, erreurs, ct);
            if (issue == Issue.TlsRefuse)
                return 4;
            if (issue == Issue.Coupure)
            {
                await Task.Delay(attente, ct);
                continue;
            }

            switch (retrait?.Etat)
            {
                case "attente":
                    await Task.Delay(attente, ct);
                    continue;
                case "pret" when retrait.Certificat is not null:
                    return await EcrireAsync(lus, cle, ac, retrait, sortie, erreurs);
                default:
                    await erreurs.WriteLineAsync("Enrôlement refusé ou annulé par Wilco.");
                    return 3;
            }
        }

        await erreurs.WriteLineAsync("Liaison non faite dans l'heure : relancer « Ajouter une prod ».");
        return 5;
    }

    /// <summary>
    ///     A call to the core, its failures stated in one line: TLS certificate refused (self-signed, or different fingerprint) → stop; network cut, 30 s
    ///     timeout exceeded, core overloaded (429) or down (5xx) → new attempt. Requested cancellation (<paramref name="ct" />) propagates.
    /// </summary>
    private static async Task<(Issue Issue, T? Reponse)> AppelerAsync<T>(HttpClient http, string chemin, object corps, Arguments lus,
        TextWriter erreurs, CancellationToken ct) where T : class
    {
        try
        {
            return (Issue.Reponse, await EnvoyerAsync<T>(http, chemin, corps, ct));
        }
        catch (HttpRequestException ex) when (TlsRefuse(ex))
        {
            await erreurs.WriteLineAsync(lus.EmpreinteTls is null
                ? "Certificat de wilco non reconnu par cette machine : enrôlement arrêté. S'il est auto-signé, relancez la commande avec "
                  + "--empreinte-tls <empreinte SHA-256>, lue sur le serveur de wilco : docker compose logs web | grep \"empreinte SHA-256\"."
                : "Certificat de wilco différent de l'empreinte de la commande (--empreinte-tls) : enrôlement arrêté.");
            return (Issue.TlsRefuse, null);
        }
        catch (HttpRequestException ex)
        {
            await erreurs.WriteLineAsync($"wilco injoignable ({ex.Message}) : nouvel essai.");
            return (Issue.Coupure, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await erreurs.WriteLineAsync("wilco injoignable (délai dépassé) : nouvel essai.");
            return (Issue.Coupure, null);
        }
    }

    private static bool TlsRefuse(Exception ex)
    {
        for (var interne = ex.InnerException; interne is not null; interne = interne.InnerException)
            if (interne is AuthenticationException)
                return true;
        return false;
    }

    private static async Task<int> EcrireAsync(Arguments lus, ECDsa cle, X509Certificate2 ac, ReponseRetrait retrait, TextWriter sortie, TextWriter erreurs)
    {
        using var certificat = X509Certificate2.CreateFromPem(retrait.Certificat!);
        var identite = CertificatsTunnel.Identite(certificat);
        if (!CertificatsTunnel.Valider(certificat, ac, DateTimeOffset.UtcNow) || identite?.Role != RoleCertificat.Connecteur
            || !certificat.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(cle.ExportSubjectPublicKeyInfo())
            || string.IsNullOrEmpty(retrait.Tunnel) || string.IsNullOrEmpty(retrait.KidCoeur) || string.IsNullOrEmpty(retrait.CleCoeur))
        {
            await erreurs.WriteLineAsync("Certificat reçu invalide (autre AC, autre clé ou rôle) : enrôlement arrêté.");
            return 4;
        }

        // An old number would give their worth back to the signatures made for the connector that had it, and to the core keys revoked there.
        if (!Liaison.PorteLaMarque(identite.Id, cle.ExportSubjectPublicKeyInfo()))
        {
            await erreurs.WriteLineAsync("Le numéro reçu n'a pas été fait pour cette VM : enrôlement arrêté. Mettez Wilco à jour, puis relancez « Ajouter une prod ».");
            return 4;
        }

        Directory.CreateDirectory(lus.Dossier);
        var fichiers = new FichiersConnecteur(lus.Dossier);
        fichiers.EcrireCle(cle.ExportPkcs8PrivateKeyPem());
        fichiers.EcrireTexte(FichiersConnecteur.Certificat, certificat.ExportCertificatePem());
        fichiers.EcrireTexte(FichiersConnecteur.Ac, ac.ExportCertificatePem());
        var configuration = Path.Combine(lus.Dossier, "connecteur.json");
        var racine = File.Exists(configuration) ? JsonNode.Parse(await File.ReadAllTextAsync(configuration)) as JsonObject ?? [] : [];
        var section = racine[OptionsHote.Section] as JsonObject ?? [];
        section[nameof(OptionsHote.Id)] = identite.Id;
        section[nameof(OptionsHote.Coeur)] = retrait.Tunnel;
        section[nameof(OptionsHote.Certificat)] = fichiers.Chemin(FichiersConnecteur.Certificat);
        section[nameof(OptionsHote.Cle)] = fichiers.Chemin(FichiersConnecteur.Cle);
        section[nameof(OptionsHote.Ac)] = fichiers.Chemin(FichiersConnecteur.Ac);
        section[nameof(OptionsHote.KidCoeur)] = retrait.KidCoeur;
        section[nameof(OptionsHote.CleCoeur)] = retrait.CleCoeur;
        racine[OptionsHote.Section] = section;
        fichiers.EcrireTexte("connecteur.json", racine.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        // New enrollment: the received core key starts again alone (keyring and revocations of the old one erased); those of the state
        // folder are stored under the fingerprint of the old enrollment and no longer apply (TrousseauHote.DossierEtat).
        File.Delete(fichiers.Chemin(TrousseauHote.NomFichier));
        File.Delete(fichiers.Chemin(TrousseauHote.NomRevocations));
        await sortie.WriteLineAsync($"Connecteur {identite.Id} enrôlé : certificat jusqu'au {certificat.NotAfter.ToUniversalTime():yyyy-MM-dd}.");
        return 0;
    }

    private static async Task<T?> EnvoyerAsync<T>(HttpClient http, string chemin, object corps, CancellationToken ct) where T : class
    {
        using var reponse = await http.PostAsJsonAsync(chemin, corps, _Json, ct);
        // Core overload or failure: a cut (new attempt), never a refusal.
        if (reponse.StatusCode == HttpStatusCode.TooManyRequests || (int)reponse.StatusCode >= 500)
            throw new HttpRequestException($"HTTP {(int)reponse.StatusCode}", null, reponse.StatusCode);
        if (!reponse.IsSuccessStatusCode)
            return null;
        return (await reponse.Content.ReadFromJsonAsync<Enveloppe<T>>(_Json, ct))?.Data;
    }

    /// <summary>TLS of the core: system validation, or pinned SHA-256 fingerprint (core with a self-signed certificate).</summary>
    private static HttpClientHandler Handler(string? empreinteTls) => empreinteTls is null
        ? new HttpClientHandler()
        : new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, serveur, _, _) => serveur is not null && Liaison.MemeEmpreinte(empreinteTls, serveur) };
}

/// <summary>Connector files on the VM: private key in 0400, the rest in 0644; atomic write (temporary then rename).</summary>
internal sealed class FichiersConnecteur(string dossier)
{
    public const string Cle = "cle.pem";
    public const string Certificat = "certificat.pem";
    public const string Ac = "ac.pem";

    public string Chemin(string nom) => Path.Combine(dossier, nom);

    public void EcrireCle(string pem) => Ecrire(Cle, pem, UnixFileMode.UserRead);

    /// <summary>Secret of a datacenter token, in 0400 like the key.</summary>
    public void EcrireSecret(string nom, string secret) => Ecrire(nom, secret, UnixFileMode.UserRead);

    public void EcrireTexte(string nom, string texte) =>
        Ecrire(nom, texte, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

    /// <summary>Suffix of the new key awaiting its certificate (renewal).</summary>
    public const string SuffixeAttente = ".nouvelle";

    /// <summary>
    ///     Renewal: new key and certificate without any instant when the two files read at startup permanently no longer match. The new
    ///     key waits alongside (0400), the certificate is replaced, then the key takes its place; a cut between two actions is caught up at
    ///     startup by <see cref="ReprendrePaire" /> (before: key written first, cut = connector to re-enroll).
    /// </summary>
    public void EcrirePaire(string nomCle, string nomCertificat, string clePem, string certificatPem)
    {
        Ecrire(nomCle + SuffixeAttente, clePem, UnixFileMode.UserRead);
        EcrireTexte(nomCertificat, certificatPem);
        File.Move(Chemin(nomCle + SuffixeAttente), Chemin(nomCle), true);
    }

    /// <summary>
    ///     At startup: a pending key that matches the certificate in place (cut after the certificate was written) takes its place; otherwise
    ///     (cut before: the old pair is intact) it is erased. True if an interrupted renewal was completed.
    /// </summary>
    public bool ReprendrePaire(string nomCle, string nomCertificat)
    {
        var attente = Chemin(nomCle + SuffixeAttente);
        if (!File.Exists(attente))
            return false;
        if (VontEnsemble(attente, Chemin(nomCertificat)))
        {
            File.Move(attente, Chemin(nomCle), true);
            return true;
        }

        File.Delete(attente);
        return false;
    }

    internal static bool VontEnsemble(string cheminCle, string cheminCertificat)
    {
        try
        {
            using var certificat = X509Certificate2.CreateFromPem(File.ReadAllText(cheminCertificat));
            using var publique = certificat.GetECDsaPublicKey();
            using var cle = ECDsa.Create();
            cle.ImportFromPem(File.ReadAllText(cheminCle));
            return publique is not null && publique.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(cle.ExportSubjectPublicKeyInfo());
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Ecrire(string nom, string texte, UnixFileMode mode)
    {
        var cible = Chemin(nom);
        var temporaire = cible + ".tmp";
        File.Delete(temporaire);
        using (var flux = OperatingSystem.IsWindows()
                   ? new FileStream(temporaire, FileMode.CreateNew, FileAccess.Write)
                   : new FileStream(temporaire, new FileStreamOptions
                   {
                       Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                   }))
        using (var ecrivain = new StreamWriter(flux))
            ecrivain.Write(texte);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temporaire, mode);
        File.Move(temporaire, cible, true);
    }
}
