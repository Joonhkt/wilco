using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Connecteur.Host;

/// <summary>
///     Core keys kept by the connector: <c>trousseau.json</c> (valid public keys, overlap ends, revoked ones), read again
///     at startup; an accepted announcement saves it. <c>coeur-revoque.txt</c>, written by the <c>revoquer-coeur</c> command only, lists
///     the revoked keys: applied at startup and every 2 s by the running service, which closes the tunnel once no key is left
///     (<see cref="SansCle" />); it is never lost (the service does not write this file). /etc/wilco-connecteur stays read-only for the service (compose <c>:ro</c>, unit <c>ReadOnlyPaths</c>);
///     both files are written to the state folder, under a subfolder specific to the enrollment (<see cref="DossierEtat" />: a new
///     enrollment starts from scratch, as when it erased both files of /etc). Reading: the keyring of the state folder first, that of
///     /etc as fallback (earlier installation: nothing to do); revocations of both folders, always combined. An unreadable or
///     incomplete state keyring (enrollment key missing) is never silently replaced by that of /etc, which could give trust back to a key
///     expired or revoked since: refusal to start, logged.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Un seul trousseau par service, gardé jusqu'à sa fin.")]
internal sealed class TrousseauHote
{
    public const string NomFichier = "trousseau.json";
    public const string NomRevocations = "coeur-revoque.txt";

    /// <summary>Subfolder of the state folder (<see cref="OptionsHote.Coffre" />) that keeps the core keys, one folder per enrollment.</summary>
    public const string SousDossier = "cles-coeur";

    private readonly string _DossierConfiguration;
    private readonly string _DossierEtat;
    private readonly TimeProvider _Temps;
    private readonly ILogger _Logger;
    private readonly Lock _Verrou = new();
    private readonly CancellationTokenSource _SansCle = new();

    private TrousseauHote(string dossierConfiguration, string dossierEtat, TrousseauCles trousseau, TimeProvider temps, ILogger logger)
    {
        _DossierConfiguration = dossierConfiguration;
        _DossierEtat = dossierEtat;
        Trousseau = trousseau;
        _Temps = temps;
        _Logger = logger;
    }

    /// <summary>
    ///     Additional check of an authentic announcement (production arming by passkey: rotation signed by a trusted admin passkey,
    ///     <see cref="Wilco.Connecteur.Zone.Passkeys.ArmementDistant.RotationSigneeAsync" />); null: the old key's signature is enough.
    /// </summary>
    public Func<AnnonceCle, bool>? Garde { get; set; }

    /// <summary>Keyring verifying the orders.</summary>
    public TrousseauCles Trousseau { get; }

    /// <summary>Canceled once no core key is active any more: the tunnel closes and does not open again (a new enrollment restarts the
    /// service).</summary>
    public CancellationToken SansCle => _SansCle.Token;

    /// <summary>
    ///     State folder of the core keys for the enrollment in place: <c>&lt;coffre&gt;/cles-coeur/&lt;empreinte&gt;</c>, fingerprint of the
    ///     enrollment certificate (/etc, never rewritten by the service) and of the received core key. A new enrollment changes the fingerprint:
    ///     the keyring and revocations of the old one no longer apply, without the enrollment having to write to the state folder.
    /// </summary>
    public static string DossierEtat(string coffre, string certificatEnrolement, string kid, string cleBase64)
    {
        var octets = Encoding.UTF8.GetBytes($"{kid}\n{cleBase64}\n").Concat(File.ReadAllBytes(certificatEnrolement)).ToArray();
        return Path.Combine(coffre, SousDossier, Convert.ToHexStringLower(SHA256.HashData(octets))[..32]);
    }

    /// <summary>
    ///     Keyring of the state folder, otherwise that of /etc (<paramref name="dossierConfiguration" />), otherwise the enrollment key
    ///     (<paramref name="kid" />, <paramref name="cleBase64" />); revocations of both folders applied. The enrollment key is only added
    ///     if the keyring does not know it (never a revoked one). Keyring present but unreadable, or state keyring that ignores the enrollment
    ///     key: refusal to start (no. 37: a key possibly replaced since does not silently come back);
    ///     <paramref name="illisibleTolere" /> only for <c>revoquer-coeur</c>, which must always be able to revoke (it then takes
    ///     everything it can read, to revoke as many keys as possible).
    /// </summary>
    public static TrousseauHote Charger(string dossierConfiguration, string dossierEtat, string kid, string cleBase64, TimeProvider temps,
        ILogger logger, bool illisibleTolere = false)
    {
        var cheminEtat = Path.Combine(dossierEtat, NomFichier);
        var cheminConfiguration = Path.Combine(dossierConfiguration, NomFichier);
        TrousseauCles trousseau;
        if (FichierDonnees.Existe(cheminEtat))
        {
            var etat = Lire(cheminEtat, illisibleTolere, logger);
            // Revocation on an unreadable state keyring: that of /etc still gives keys to revoke.
            etat ??= Lire(cheminConfiguration, true, logger);
            trousseau = etat is null ? new TrousseauCles() : TrousseauCles.Charger(etat);
            // Every saved keyring knows the enrollment key (active, expired or revoked): without it (absent, or unreadable key
            // discarded), it is incomplete, and taking it back would make it active forever.
            if (trousseau.Etat(kid) == EtatCle.Inconnue)
            {
                if (!illisibleTolere)
                {
                    trousseau.Dispose();
                    throw new InvalidDataException($"Trousseau des clés du cœur incomplet ({cheminEtat}) : la clé de l'enrôlement {kid} n'y est pas ; "
                                                   + "restaurer le fichier, ou le supprimer pour repartir de /etc, ou réenrôler ; aucun ordre accepté d'ici là");
                }

                logger.LogWarning("Trousseau des clés du cœur incomplet ({Chemin}) : repris tel quel pour la révocation", cheminEtat);
            }

            // Revoked ones of the /etc keyring (written by an earlier version): always combined, never restored.
            foreach (var revoquee in (Lire(cheminConfiguration, true, logger)?.Revoquees ?? []).Where(k => !string.IsNullOrWhiteSpace(k)))
                trousseau.Revoquer(revoquee);
        }
        else
        {
            var etat = Lire(cheminConfiguration, illisibleTolere, logger);
            trousseau = etat is null ? new TrousseauCles() : TrousseauCles.Charger(etat);
        }

        var hote = new TrousseauHote(dossierConfiguration, dossierEtat, trousseau, temps, logger);
        hote.RevoquerListees();
        if (trousseau.Etat(kid) == EtatCle.Inconnue)
            trousseau.Ajouter(kid, Convert.FromBase64String(cleBase64));
        hote.CouperSansCle();
        return hote;
    }

    /// <summary>Revokes the keys listed by <c>revoquer-coeur</c> (state folder and /etc), and cuts the tunnel if none is left active
    /// (<see cref="SansCle" />); returns the number of newly revoked keys.</summary>
    public int AppliquerRevocations()
    {
        var revoquees = RevoquerListees();
        CouperSansCle();
        return revoquees;
    }

    private void CouperSansCle()
    {
        var maintenant = _Temps.GetUtcNow();
        if (Trousseau.Actives.All(kid => Trousseau.Etat(kid, maintenant) != EtatCle.Active))
            _SansCle.Cancel();
    }

    private int RevoquerListees()
    {
        var revoquees = 0;
        foreach (var kid in LireRevocations(_DossierConfiguration, _DossierEtat))
        {
            if (Trousseau.Etat(kid) == EtatCle.Revoquee)
                continue;
            Trousseau.Revoquer(kid);
            revoquees++;
            _Logger.LogWarning("Audit : clé du cœur {Kid} révoquée sur cette VM (revoquer-coeur) ; plus aucun ordre qu'elle signe", kid);
        }

        return revoquees;
    }

    /// <summary>
    ///     Announcement received through the tunnel: judged by the keyring, saved if accepted; every outcome is logged. Saving
    ///     impossible: logged, the key stays accepted in memory until restart (never more trust than the accepted announcement).
    /// </summary>
    public void Recevoir(ReadOnlySpan<byte> charge)
    {
        AppliquerRevocations();
        var enveloppe = SerialisationContrat.LireEnveloppe(charge);
        var issue = Trousseau.Accepter(enveloppe, _Temps.GetUtcNow(), out var annonce, Garde);
        switch (issue)
        {
            case IssueAnnonce.Acceptee:
                try
                {
                    Sauver();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _Logger.LogError("Nouvelle clé du cœur {Kid} NON enregistrée dans {Dossier} ({Erreur}) : acceptée jusqu'au redémarrage seulement ; "
                                     + "donner l'écriture sur ce dossier au service", annonce!.Kid, _DossierEtat, ex.Message);
                }

                _Logger.LogWarning("Audit : nouvelle clé du cœur {Kid} acceptée, annoncée par {Precedente} (acceptée jusqu'au {Fin:O})", annonce!.Kid,
                    annonce.Precedente, annonce.FinPrecedente);
                break;
            case IssueAnnonce.Refusee:
                _Logger.LogWarning("Audit : annonce d'une clé du cœur refusée (signée par {Kid}, clé annoncée {Annoncee})", enveloppe?.Kid, annonce?.Kid);
                break;
        }
    }

    /// <summary>Saves the keyring to the state folder (created in 0700; atomic write), never to /etc.</summary>
    public void Sauver()
    {
        lock (_Verrou)
        {
            CreerDossierEtat(_DossierEtat);
            new FichiersConnecteur(_DossierEtat).EcrireTexte(NomFichier, Encoding.UTF8.GetString(SerialisationContrat.Ecrire(Trousseau.Exporter())));
        }
    }

    /// <summary>
    ///     <c>revoquer-coeur</c> command: all the core keys known to the VM are revoked (no more orders until a new
    ///     enrollment); written to the state folder, the running service applies it within 2 s. Returns the exit code (1 if nothing could be
    ///     written: the revocation must never fail silently).
    /// </summary>
    public static int Revoquer(string dossierConfiguration, string dossierEtat, string kid, string cleBase64, TextWriter sortie, ILogger logger)
    {
        IReadOnlyList<string> kids;
        try
        {
            var hote = Charger(dossierConfiguration, dossierEtat, kid, cleBase64, TimeProvider.System, logger, illisibleTolere: true);
            kids = hote.Trousseau.Actives;
            var liste = LireRevocations(dossierConfiguration, dossierEtat).Concat(kids).Distinct(StringComparer.Ordinal).ToList();
            CreerDossierEtat(dossierEtat);
            new FichiersConnecteur(dossierEtat).EcrireTexte(NomRevocations, string.Join('\n', liste) + "\n");
            hote.AppliquerRevocations();
            hote.Sauver();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sortie.WriteLine($"Révocation NON écrite dans {dossierEtat} ({ex.Message}) : lancer la commande sous l'utilisateur du service, "
                             + "avec le dossier d'état monté en écriture.");
            return 1;
        }

        sortie.WriteLine(kids.Count == 0
            ? "Aucune clé du cœur active : rien à révoquer."
            : $"Clé(s) du cœur révoquée(s) : {string.Join(", ", kids)}. Plus aucun ordre jusqu'à un nouvel enrôlement.");
        return 0;
    }

    private static EtatTrousseau? Lire(string chemin, bool illisibleTolere, ILogger logger)
    {
        if (!FichierDonnees.Existe(chemin))
            return null;
        var etat = SerialisationContrat.LireEtatTrousseau(File.ReadAllBytes(chemin));
        if (etat is not null)
            return etat;
        if (!illisibleTolere)
            throw new InvalidDataException(
                $"Trousseau des clés du cœur illisible ({chemin}) : restaurer le fichier ou réenrôler ; aucun ordre accepté d'ici là");
        logger.LogWarning("Trousseau des clés du cœur illisible ({Chemin}) : ignoré pour la révocation", chemin);
        return null;
    }

    private static void CreerDossierEtat(string dossier)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(dossier);
        else
            Directory.CreateDirectory(dossier, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static IEnumerable<string> LireRevocations(params string[] dossiers) =>
        dossiers.Select(d => Path.Combine(d, NomRevocations))
            .Where(FichierDonnees.Existe)
            .SelectMany(File.ReadAllLines)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

/// <summary>Applies every 2 s the revocations written by <c>revoquer-coeur</c> while the service is running.</summary>
internal sealed class SurveillanceRevocations(TrousseauHote hote, TimeProvider temps) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var minuterie = new PeriodicTimer(TimeSpan.FromSeconds(2), temps);
        while (await minuterie.WaitForNextTickAsync(stoppingToken))
            hote.AppliquerRevocations();
    }
}
