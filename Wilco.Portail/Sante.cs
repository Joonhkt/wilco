using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>Health level shown to the client: a badge, no technical detail.</summary>
public enum NiveauSante
{
    Bien,
    AVoir,
}

/// <summary>Health of a server in one sentence ("All good", "To check: memory at 91%").</summary>
public sealed record SanteServeur(NiveauSante Niveau, string Texte);

/// <summary>Pure core: health, possible actions and displayed durations, from what the core pushes (state, CPU, memory).</summary>
public static class RegleEcrans
{
    /// <remarks>With the Health thresholds pushed: disk at the orange threshold or above = "To check: disk at 91%".</remarks>
    public static SanteServeur Sante(ServeurClient serveur, int seuilPourcent, SeuilsCapacite? seuils = null) => serveur switch
    {
        { Etat: EtatServeur.Eteint } => new SanteServeur(NiveauSante.AVoir, "À voir : arrêté"),
        { Etat: EtatServeur.Suspendu } => new SanteServeur(NiveauSante.AVoir, "À voir : suspendu"),
        { Etat: EtatServeur.Inconnu } => new SanteServeur(NiveauSante.AVoir, "À voir : état inconnu"),
        _ when seuils is not null && RegleVues.DisquePourcent(serveur.Capacite) is { } d && d >= seuils.DisqueOrange =>
            new SanteServeur(NiveauSante.AVoir, $"À voir : disque à {Arrondi(d)} %"),
        { Memoire: { } m } when m >= seuilPourcent => new SanteServeur(NiveauSante.AVoir, $"À voir : mémoire à {Arrondi(m)} %"),
        { Cpu: { } c } when c >= seuilPourcent => new SanteServeur(NiveauSante.AVoir, $"À voir : processeur à {Arrondi(c)} %"),
        _ => new SanteServeur(NiveauSante.Bien, "Tout va bien"),
    };

    /// <summary>An action impossible in the current state is greyed out (starting a server that is on, stopping a server that is off).</summary>
    public static bool GestePossible(GestePortail geste, EtatServeur etat) => geste switch
    {
        GestePortail.Demarrer => etat is EtatServeur.Eteint or EtatServeur.Suspendu,
        GestePortail.Arreter or GestePortail.Redemarrer or GestePortail.RedemarrerService => etat is EtatServeur.Allume,
        // Restoring a backup can be requested whatever the state (alongside: the server is not touched; in place: the core stops it first).
        GestePortail.Restaurer => etat is not EtatServeur.Inconnu,
        _ => false,
    };

    /// <summary>Age of the data: "12 s", "3 min", "2 h" (never a decimal).</summary>
    public static string Age(long secondes) => secondes switch
    {
        < 120 => $"{secondes} s",
        < 7200 => $"{secondes / 60} min",
        _ => $"{secondes / 3600} h",
    };

    /// <summary>Time since startup: "3 minutes", "5 hours", "12 days".</summary>
    public static string Duree(long secondes) => secondes switch
    {
        < 3600 => Pluriel(Math.Max(1, secondes / 60), "minute"),
        < 86400 => Pluriel(secondes / 3600, "heure"),
        _ => Pluriel(secondes / 86400, "jour"),
    };

    /// <summary>Reason for a refusal, in plain words, from the code returned by the core.</summary>
    public static string RaisonRefus(string? code) => code switch
    {
        CodesDemande.GesteInterdit => "Ce geste n'est pas permis pour votre compte.",
        CodesDemande.Expiree => "Demande trop ancienne (le lien était coupé).",
        CodesDemande.ServeurInconnu => "Serveur inconnu.",
        CodesDemande.ClientInconnu => "Compte client inconnu.",
        CodesDemande.DejaVue => "Demande déjà reçue.",
        CodesDemande.Indisponible => "Service momentanément indisponible.",
        CodesDemande.Echec => "Le geste n'a pas abouti. Réessayez ou contactez le support.",
        CodesDemande.SauvegardeInconnue => "Cette sauvegarde n'existe plus.",
        CodesDemande.Confirmation => "Le nom recopié ne correspond pas à celui du serveur.",
        CodesDemande.CopieDemarree => "Une copie ne démarre pas à côté de son serveur : elle a la même adresse.",
        CodesDemande.Format => "Demande invalide.",
        CodesDemande.AvantDemarrage => "Le service vient de redémarrer : refaites la demande.",
        CodesDemande.TropDeDemandes => "Trop de demandes : réessayez dans quelques minutes.",
        _ => "Demande refusée.",
    };

    public static string LibelleGeste(GestePortail geste) => geste switch
    {
        GestePortail.Demarrer => "Démarrer",
        GestePortail.Arreter => "Arrêter",
        GestePortail.Redemarrer => "Redémarrer",
        GestePortail.RedemarrerService => "Redémarrer le service",
        GestePortail.Restaurer => "Restaurer",
        _ => "",
    };

    /// <summary>Label of a request in the tracking: a restore says its mode.</summary>
    public static string LibelleDemande(DemandePortail demande) => demande is { Geste: GestePortail.Restaurer, Restauration: { } r }
        ? r.Mode == ModeRestauration.SurPlace ? "Restaurer sur place" : "Restaurer à côté"
        : LibelleGeste(demande.Geste);

    /// <summary>
    ///     Last backup (the list is sorted from most recent to oldest): "yesterday, 02:14", "9 days ago"; without a list, "not shown" when
    ///     the core says it has hidden some (<paramref name="masquees" />), "none" only when there is none.
    /// </summary>
    public static string DerniereSauvegarde(IReadOnlyList<SauvegardeClient>? sauvegardes, DateTimeOffset maintenant, TimeZoneInfo fuseau, int? masquees = null) =>
        sauvegardes is { Count: > 0 } ? JourRelatif(sauvegardes.Max(b => b.Creee), maintenant, fuseau) : masquees is > 0 ? "non montrée" : "aucune";

    /// <summary>What "not shown" means, in plain words for the person at the client (card tooltip, list text).</summary>
    public const string SauvegardesNonMontrees = "Des sauvegardes existent mais ne sont pas montrées : leur origine n'est pas certaine. Contactez le support.";

    /// <summary>"today, 02:14", "yesterday, 02:14", otherwise "N days ago" (calendar days of the portal's time zone).</summary>
    public static string JourRelatif(DateTimeOffset date, DateTimeOffset maintenant, TimeZoneInfo fuseau)
    {
        var locale = TimeZoneInfo.ConvertTime(date, fuseau);
        var jours = (int)(TimeZoneInfo.ConvertTime(maintenant, fuseau).Date - locale.Date).TotalDays;
        return jours switch
        {
            <= 0 => $"aujourd'hui, {locale:HH:mm}",
            1 => $"hier, {locale:HH:mm}",
            _ => $"il y a {jours} jours",
        };
    }

    /// <summary>"Mercredi 29/10 à 02:40" (day in French, time in the portal's time zone).</summary>
    public static string JourComplet(DateTimeOffset date, TimeZoneInfo fuseau)
    {
        var locale = TimeZoneInfo.ConvertTime(date, fuseau);
        var jour = System.Globalization.CultureInfo.GetCultureInfo("fr-FR").DateTimeFormat.GetDayName(locale.DayOfWeek);
        return $"{char.ToUpperInvariant(jour[0])}{jour[1..]} {locale:dd/MM} à {locale:HH:mm}";
    }

    /// <summary>Size of a backup: "41 Go", "512 Mo", "–" if unknown.</summary>
    public static string Taille(long? octets) => octets switch
    {
        null or <= 0 => "–",
        >= 1L << 30 => $"{Math.Round(octets.Value / (double)(1L << 30)):0} Go",
        _ => $"{Math.Max(1, Math.Round(octets.Value / (double)(1L << 20))):0} Mo",
    };

    /// <summary>Avatar initials: two letters at most, "ML" for "Marie Laurent".</summary>
    public static string Initiales(string? nom) => string.Concat((nom ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(m => char.IsLetterOrDigit(m[0])).Take(2).Select(m => char.ToUpperInvariant(m[0])));

    /// <summary>Time zone for displaying times; an unknown name (image without time zone data) gives UTC.</summary>
    public static TimeZoneInfo Fuseau(string? nom)
    {
        try
        {
            return string.IsNullOrWhiteSpace(nom) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(nom);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>Historical actions, shown when the core does not send the list yet.</summary>
    private static readonly GestePortail[] _GestesParDefaut = [GestePortail.Demarrer, GestePortail.Arreter, GestePortail.Redemarrer];

    /// <summary>True if the core allows this action to this client (list pushed with its view); it rechecks it anyway.</summary>
    public static bool GestePermis(GestePortail geste, VueClient? vue) => (vue?.Gestes ?? _GestesParDefaut).Contains(geste);

    /// <summary>A single name per action in the forms, never that of the internal enumeration.</summary>
    public static GestePortail? GesteDeNom(string? nom) => nom switch
    {
        "demarrer" => GestePortail.Demarrer,
        "arreter" => GestePortail.Arreter,
        "redemarrer" => GestePortail.Redemarrer,
        "redemarrer-service" => GestePortail.RedemarrerService,
        "restaurer" => GestePortail.Restaurer,
        _ => null,
    };

    public static string NomGeste(GestePortail geste) => geste switch
    {
        GestePortail.Demarrer => "demarrer",
        GestePortail.Arreter => "arreter",
        GestePortail.RedemarrerService => "redemarrer-service",
        GestePortail.Restaurer => "restaurer",
        _ => "redemarrer",
    };

    private static string Pluriel(long n, string mot) => n > 1 ? $"{n} {mot}s" : $"{n} {mot}";

    private static string Arrondi(double valeur) => Math.Round(valeur).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
}
