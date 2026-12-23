using Entities.Models;

namespace Entities.Settings;

/// <summary>Notifications (mail, Teams, Odoo tickets): timeout of a send, pages of the notification log, period of the summary.</summary>
public static class NotificationsSettings
{
    public static readonly SettingDefinition TimeoutSeconds = new(
        "notifications.delai", SettingGroups.Notifications, "Délai d'un envoi",
        "Temps laissé à chaque canal (messagerie, Teams, Odoo) pour accepter l'envoi.",
        SettingType.Integer, "12", Min: 1, Max: 120, Unit: "s", Order: 10);

    public static readonly SettingDefinition JournalPageMax = new(
        "notifications.journal.page-max", SettingGroups.Notifications, "Journal des notifications : entrées par page (maximum)",
        "Plafond d'une page du journal des notifications renvoyée par l'API.",
        SettingType.Integer, "500", Min: 10, Max: 5000, Unit: "entrées", Order: 20);

    public static readonly SettingDefinition JournalPageSize = new(
        "notifications.journal.page", SettingGroups.Notifications, "Journal des notifications : entrées chargées à la fois",
        "Entrées lues à l'ouverture du journal des notifications et à chaque « charger plus ».",
        SettingType.Integer, "50", Min: 10, Max: 5000, Unit: "entrées", Public: true, Order: 30);

    public static readonly SettingDefinition SummaryDays = new(
        "notifications.resume.jours", SettingGroups.Notifications, "Résumé de la page Intégrations : période",
        "Jours glissants comptés par les chiffres de la page Intégrations.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 40);

    public static readonly SettingDefinition DefaultDurationMinutes = new(
        "notifications.seuil.duree", SettingGroups.Notifications, "Seuil par défaut : durée avant d'alerter",
        "Un événement doit durer ce temps avant d'être envoyé (nœud hors ligne, quorum, HA). Une ligne du tableau peut le remplacer.",
        SettingType.Integer, "1", Min: 1, Max: 10080, Unit: "min", Order: 50);

    public static readonly SettingDefinition DefaultFillPercent = new(
        "notifications.seuil.remplissage", SettingGroups.Notifications, "Seuil par défaut : remplissage",
        "Nœuds (CPU, RAM au pic) et stockages au-delà de ce taux : rapport de la semaine et notifications.",
        SettingType.Integer, "80", Min: 1, Max: 100, Unit: "%", Order: 51);

    public static readonly SettingDefinition DefaultDeadlineDays = new(
        "notifications.seuil.echeance", SettingGroups.Notifications, "Seuil par défaut : échéance",
        "Certificat, datastore plein, environnement du labo : prévenir ce nombre de jours avant.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 52);

    public static readonly SettingDefinition DefaultCount = new(
        "notifications.seuil.repetitions", SettingGroups.Notifications, "Seuil par défaut : répétitions",
        "Nombre de fois (connexions refusées en une heure) avant de prévenir.",
        SettingType.Integer, "5", Min: 1, Max: 1000, Unit: "fois", Order: 53);

    public static readonly SettingDefinition EngineSeconds = new(
        "notifications.moteur.intervalle", SettingGroups.Notifications, "Envoi immédiat : événements regardés toutes les",
        "Intervalle du moteur qui envoie les événements cochés « Dès qu'il arrive ».",
        SettingType.Integer, "60", Min: 15, Max: 3600, Unit: "s", Order: 54);

    public static readonly SettingDefinition RecoveryMessage = new(
        "notifications.retabli", SettingGroups.Notifications, "Message « Rétabli » à la fin d'un événement",
        "Quand un événement déjà envoyé prend fin, un message « Rétabli » part vers les mêmes systèmes. Un datacenter illisible n'est jamais compté comme rétabli.",
        SettingType.Boolean, "true", Order: 55);

    public static readonly SettingDefinition SilenceMaxHours = new(
        "notifications.coupure.max-heures", SettingGroups.Notifications, "Coupure des notifications d'un datacenter : au plus",
        "Durée maximale de « Couper les notifications » sur la fiche d'un datacenter (1 h, 4 h, jusqu'à 8 h) ; un choix plus long s'arrête à cette durée.",
        SettingType.Integer, "24", Min: 1, Max: 72, Unit: "h", Order: 57);

    public static readonly SettingDefinition ReminderHours = new(
        "notifications.rappel.heures", SettingGroups.Notifications, "Rappel si toujours en cours après",
        "Un événement déjà envoyé et toujours en cours est rappelé aux mêmes systèmes après ce délai, puis à chaque délai écoulé. 0 : jamais.",
        SettingType.Integer, "0", Min: 0, Max: 720, Unit: "h", Order: 56);

    public static readonly SettingDefinition WebhookTimeoutSeconds = new(
        "notifications.webhook.delai", SettingGroups.Notifications, "Webhook : délai d'un essai",
        "Temps laissé à un webhook sortant pour accepter un envoi, à chaque essai.",
        SettingType.Integer, "10", Min: 1, Max: 120, Unit: "s", Order: 60);

    public static readonly SettingDefinition WebhookRetries = new(
        "notifications.webhook.tentatives", SettingGroups.Notifications, "Webhook : nouvelles tentatives",
        "Essais de plus quand un webhook ne répond pas ou renvoie une erreur 5xx ; un refus (4xx) n'est pas retenté.",
        SettingType.Integer, "2", Min: 0, Max: 10, Unit: "fois", Order: 61);

    public static readonly SettingDefinition WebhookPauseSeconds = new(
        "notifications.webhook.pause", SettingGroups.Notifications, "Webhook : pause entre deux essais",
        "Attente avant chaque nouvelle tentative d'un webhook sortant.",
        SettingType.Integer, "5", Min: 0, Max: 300, Unit: "s", Order: 62);

    public static readonly SettingDefinition PersonalWebhookInternalHosts = new(
        "notifications.webhooks-personnels.hotes-internes", SettingGroups.Notifications, "Webhooks personnels : hôtes internes permis",
        "Hôtes du réseau interne (noms exacts, séparés par des virgules) vers lesquels une personne peut faire partir ses notifications ; vide : aucun.",
        SettingType.Text, "", Max: 1000, Order: 63);

    public static readonly SettingDefinition PersonalWebhookDnsSeconds = new(
        "notifications.webhooks-personnels.dns", SettingGroups.Notifications, "Webhooks personnels : délai pour résoudre le nom",
        "Temps laissé au DNS pour résoudre l'hôte d'un webhook personnel (à l'essai et à l'envoi) ; passé ce délai, le nom est refusé sans rien envoyer.",
        SettingType.Integer, "3", Min: 1, Max: 30, Unit: "s", Order: 64);

    public static readonly SettingDefinition BellReadDays = new(
        "notifications.cloche.lues", SettingGroups.Notifications, "Cloche : lignes lues gardées",
        "Jours où une ligne lue reste dans le panneau de la cloche, sous « Lues ».",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "jours", Order: 70);

    public static readonly SettingDefinition BellRefreshSeconds = new(
        "notifications.cloche.intervalle", SettingGroups.Notifications, "Cloche : relue toutes les",
        "Intervalle de relecture de la cloche de l'en-tête ; elle est aussi relue à chaque changement de page.",
        SettingType.Integer, "60", Min: 15, Max: 3600, Unit: "s", Public: true, Order: 71);

    public static readonly SettingDefinition BellSnapshotSeconds = new(
        "notifications.cloche.sources", SettingGroups.Notifications, "Cloche : sources lentes relues toutes les",
        "Intervalle entre deux lectures, en arrière-plan, des sources lentes de la cloche (alertes des clients, rappels de Déménager) ; la cloche sert toujours la dernière lecture.",
        SettingType.Integer, "30", Min: 15, Max: 3600, Unit: "s", Order: 72);

    public static readonly SettingDefinition BellPendingSeconds = new(
        "notifications.cloche.attente", SettingGroups.Notifications, "Cloche : nouvelle lecture quand une source se prépare",
        "Attente avant de relire la cloche quand une de ses sources n'a pas encore fini sa première lecture (après un redémarrage de l'API).",
        SettingType.Integer, "3", Min: 1, Max: 60, Unit: "s", Public: true, Order: 73);

    public static readonly SettingDefinition TestMailboxPort = new(
        "notifications.boite-essai.port", SettingGroups.Notifications, "Messagerie : port web de la boîte d'essai",
        "Port de l'interface web (Mailpit ou MailHog) cherchée sur le serveur SMTP, pour dire que les mails restent dans une boîte d'essai. Seule une adresse privée est sondée.",
        SettingType.Integer, "8025", Min: 1, Max: 65535, Order: 80);

    public static readonly SettingDefinition TestMailboxTimeoutSeconds = new(
        "notifications.boite-essai.delai", SettingGroups.Notifications, "Messagerie : délai de la recherche d'une boîte d'essai",
        "Temps laissé à l'interface web du serveur SMTP pour répondre ; sans réponse, ce n'est pas une boîte d'essai.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "s", Order: 81);

    public static readonly SettingDefinition TestMailboxCacheMinutes = new(
        "notifications.boite-essai.memoire", SettingGroups.Notifications, "Messagerie : réponse de la boîte d'essai gardée",
        "Une recherche de boîte d'essai sert ce temps pour le même serveur et le même port ; un changement des réglages la refait aussitôt.",
        SettingType.Integer, "10", Min: 1, Max: 1440, Unit: "min", Order: 82);
}
