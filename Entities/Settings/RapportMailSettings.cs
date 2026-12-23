using Entities.Models;

namespace Entities.Settings;

/// <summary>Report email: scheduled sending, recipients, datacenters, short version, re-read of the figures, thresholds.</summary>
public static class RapportMailSettings
{
    public static readonly SettingDefinition Enabled = new(
        "rapport.mail.actif", SettingGroups.Notifications, "Mail de rapport : envoyé",
        "Le rapport de la semaine part au jour et à l'heure réglés, par la messagerie. Mise en page : Paramètres › Notifications › Mail de rapport.",
        SettingType.Boolean, "true", Order: 500);

    public static readonly SettingDefinition Day = new(
        "rapport.mail.jour", SettingGroups.Notifications, "Mail de rapport : jour",
        "Jour de l'envoi ; le rapport couvre les 7 jours d'avant.",
        SettingType.Choice, "1",
        Choices:
        [
            new SettingChoice("1", "Lundi"), new SettingChoice("2", "Mardi"), new SettingChoice("3", "Mercredi"), new SettingChoice("4", "Jeudi"),
            new SettingChoice("5", "Vendredi"), new SettingChoice("6", "Samedi"), new SettingChoice("0", "Dimanche")
        ], Order: 505);

    public static readonly SettingDefinition Hour = new(
        "rapport.mail.heure", SettingGroups.Notifications, "Mail de rapport : heure",
        "Heure de l'envoi (heure du serveur).",
        SettingType.Integer, "8", Min: 0, Max: 23, Unit: "h", Order: 510);

    public static readonly SettingDefinition Recipients = new(
        "rapport.mail.destinataires", SettingGroups.Notifications, "Mail de rapport : destinataires",
        "Adresses séparées par des virgules. Vide : les destinataires de la messagerie.",
        SettingType.Text, "", Max: 1000, Order: 515);

    public static readonly SettingDefinition Datacenters = new(
        "rapport.mail.datacenters", SettingGroups.Notifications, "Mail de rapport : datacenters",
        "Identifiants des datacenters du rapport, séparés par des virgules. Vide : tous.",
        SettingType.Text, "", Max: 1000, Order: 520);

    public static readonly SettingDefinition Short = new(
        "rapport.mail.court", SettingGroups.Notifications, "Mail de rapport : version courte",
        "Titre, cercles, recommandation et bouton seulement.",
        SettingType.Boolean, "false", Order: 525);

    /// <summary>Sending settings, set only at the top of the "Report email" page (absent from the list of Settings).</summary>
    public static IReadOnlySet<string> OnItsPage { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "rapport.mail.actif", "rapport.mail.jour", "rapport.mail.heure", "rapport.mail.destinataires", "rapport.mail.datacenters", "rapport.mail.court"
    };

    public static readonly SettingDefinition CatchUpHours = new(
        "rapport.mail.rattrapage", SettingGroups.Notifications, "Mail de rapport : créneau manqué envoyé pendant",
        "API arrêtée à l'heure de l'envoi : le rapport part à son redémarrage dans ce délai, jamais après.",
        SettingType.Integer, "12", Min: 1, Max: 72, Unit: "h", Order: 512);

    public static readonly SettingDefinition RefreshHours = new(
        "rapport.mail.relecture", SettingGroups.Notifications, "Mail de rapport : chiffres relus toutes les",
        "Les chiffres (historiques des nœuds, des VM et des stockages) sont relus en fond à cet intervalle, puis juste avant l'envoi.",
        SettingType.Integer, "6", Min: 1, Max: 48, Unit: "h", Order: 530);

    public static readonly SettingDefinition NoBackupHours = new(
        "rapport.mail.sans-sauvegarde", SettingGroups.Notifications, "Sauvegardes : VM en retard au-delà de",
        "Suivi quotidien : une VM dont la dernière sauvegarde est plus ancienne est citée dans Rapports › Sauvegardes (réglable sur place), l'onglet Sauvegardes d'un datacenter et le mail de rapport. L'alerte « VM sans sauvegarde » (Configuration des notifications) a son propre seuil.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Public: true, Order: 535);

    public static readonly SettingDefinition FullSoonDays = new(
        "rapport.mail.plein-sous", SettingGroups.Notifications, "Mail de rapport : stockage plein sous",
        "Un stockage qui sera plein avant ce délai (pente du mois) est cité dans « À faire bientôt ».",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 540);

    public static readonly SettingDefinition ParallelReads = new(
        "rapport.mail.lectures-simultanees", SettingGroups.Notifications, "Mail de rapport : lectures simultanées",
        "Historiques lus à la fois sur un datacenter pendant la relecture des chiffres.",
        SettingType.Integer, "4", Min: 1, Max: 16, Order: 545);

    public static readonly SettingDefinition AiMaxTokens = new(
        "rapport.mail.ia-longueur", SettingGroups.Notifications, "Mail de rapport : longueur de la recommandation de l'IA",
        "Jetons au plus de la réponse de l'IA pour la recommandation de la semaine.",
        SettingType.Integer, "600", Min: 100, Max: 4000, Unit: "jetons", Order: 550);

    public static readonly SettingDefinition Attempts = new(
        "rapport.mail.essais", SettingGroups.Notifications, "Mail de rapport : essais d'envoi par semaine",
        "Un envoi programmé en échec (serveur de mail injoignable, envoi coupé) est retenté jusqu'à ce nombre d'essais dans le même créneau.",
        SettingType.Integer, "3", Min: 1, Max: 10, Order: 513);

    public static readonly SettingDefinition AttemptPauseMinutes = new(
        "rapport.mail.essais-pause", SettingGroups.Notifications, "Mail de rapport : pause entre deux essais",
        "Temps laissé entre deux essais d'envoi programmé du même créneau.",
        SettingType.Integer, "15", Min: 1, Max: 120, Unit: "min", Order: 514);
}
