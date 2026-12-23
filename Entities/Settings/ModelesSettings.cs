using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Cloud-init templates (ISO and images › Templates): tracked images and their number, automatic refresh (day, time,
///     catch-up), old template kept, date of the images read again.
/// </summary>
public static class ModelesSettings
{
    public static readonly SettingDefinition Images = new(
        "operations.modeles.images", SettingGroups.Operations, "Cloud-init : images proposées",
        "Les images proposées à la création d'une VM. Le n° du modèle est donné d'office, le même sur chaque datacenter.",
        SettingType.Text, "debian-12=9201, ubuntu-2404=9202, rocky-9=9203", Max: 500, Order: 100);

    public static readonly SettingDefinition AutoRefresh = new(
        "operations.modeles.rafraichir", SettingGroups.Operations, "Cloud-init : modèles rafraîchis seuls",
        "Une image plus récente est téléchargée et le modèle recréé sous le même n°, au jour et à l'heure réglés. Datacenters de test seulement : en production, d'un clic avec l'armement.",
        SettingType.Boolean, "true", Order: 101);

    public static readonly SettingDefinition Day = new(
        "operations.modeles.jour", SettingGroups.Operations, "Cloud-init : jour du rafraîchissement",
        "Jour du rafraîchissement automatique.",
        SettingType.Choice, "0",
        Choices:
        [
            new SettingChoice("1", "Lundi"), new SettingChoice("2", "Mardi"), new SettingChoice("3", "Mercredi"), new SettingChoice("4", "Jeudi"),
            new SettingChoice("5", "Vendredi"), new SettingChoice("6", "Samedi"), new SettingChoice("0", "Dimanche")
        ], Order: 102);

    public static readonly SettingDefinition Hour = new(
        "operations.modeles.heure", SettingGroups.Operations, "Cloud-init : heure du rafraîchissement",
        "Heure du rafraîchissement automatique (heure du serveur).",
        SettingType.Integer, "4", Min: 0, Max: 23, Unit: "h", Order: 103);

    public static readonly SettingDefinition CatchUpHours = new(
        "operations.modeles.rattrapage", SettingGroups.Operations, "Cloud-init : rafraîchissement manqué lancé pendant",
        "API arrêtée à l'heure du rafraîchissement : il part à son redémarrage dans ce délai, jamais après.",
        SettingType.Integer, "6", Min: 1, Max: 72, Unit: "h", Order: 104);

    public static readonly SettingDefinition KeepDays = new(
        "operations.modeles.ancien", SettingGroups.Operations, "Cloud-init : ancien modèle gardé",
        "Un modèle rafraîchi est d'abord copié sous un autre n°, supprimé après ce délai.",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "j", Order: 105);

    public static readonly SettingDefinition FeedHours = new(
        "operations.modeles.relecture", SettingGroups.Operations, "Cloud-init : date des images relue toutes les",
        "Date de la dernière image publiée, lue sur le site officiel.",
        SettingType.Integer, "12", Min: 1, Max: 168, Unit: "h", Order: 106);

    public static readonly SettingDefinition FeedTimeoutSeconds = new(
        "operations.modeles.delai-lecture", SettingGroups.Operations, "Cloud-init : délai de lecture d'une date",
        "Temps laissé au site officiel pour donner la date de sa dernière image ; au-delà, elle reste inconnue.",
        SettingType.Integer, "10", Min: 2, Max: 60, Unit: "s", Order: 107);

    /// <summary>
    ///     QEMU agent in new VMs: storage where the node script puts the agent snippet, added as "cicustom: vendor="
    ///     to VMs created from a Linux cloud-init template. Empty for the database (nothing is put).
    /// </summary>
    public static readonly SettingDefinition SnippetsStorage = new(
        "operations.modeles.stockage-snippets", SettingGroups.Operations, "Templates : stockage des snippets",
        "Stockage (contenu « snippets ») où l'agent QEMU est posé pour les VM créées depuis un modèle cloud-init Linux. Vide : rien n'est posé.",
        SettingType.Text, "", Max: 64, Order: 108);

    /// <summary>Free user-data of a VM: maximum size of the "#cloud-config" pasted in the Cloud-init window (the node script limits it to 64 KB).</summary>
    public static readonly SettingDefinition UserDataMaxKb = new(
        "operations.modeles.user-data-max", SettingGroups.Operations, "Cloud-init : taille du user-data libre",
        "Taille au plus du #cloud-config collé dans la fenêtre Cloud-init d'une VM.",
        SettingType.Integer, "16", Min: 1, Max: 64, Unit: "Ko", Order: 109);

    /// <summary>Ready-to-use templates: publishers of the official cloud images, one line each (<see cref="Services.ReadyTemplateRules.ParseSources" />).</summary>
    public static readonly SettingDefinition ReadySources = new(
        "operations.modeles.pret.sources", SettingGroups.Operations, "Prêt à l'emploi : images cloud officielles",
        "Une ligne par système, séparées par « ; » : id, nom, index, image, sommes, compte, agent (1 s'il est inclus), séparés par des espaces ({v} version, {c} nom de code Debian). Versions lues sur l'index, somme vérifiée par le nœud.",
        SettingType.Text, Services.ReadyTemplateRules.DefaultSources, Max: 1500, Order: 110);

    public static readonly SettingDefinition ReadyVersions = new(
        "operations.modeles.pret.versions", SettingGroups.Operations, "Prêt à l'emploi : versions proposées par système",
        "Nombre de versions les plus récentes proposées pour chaque système.",
        SettingType.Integer, "2", Min: 1, Max: 5, Order: 111);

    public static readonly SettingDefinition ReadyAgentWaitSeconds = new(
        "operations.modeles.pret.attente-agent", SettingGroups.Operations, "Prêt à l'emploi : attente de l'agent QEMU",
        "Temps laissé à l'agent QEMU d'une copie démarrée pour répondre, avant son nettoyage.",
        SettingType.Integer, "180", Min: 30, Max: 900, Unit: "s", Order: 112);

    public static readonly SettingDefinition ReadyWindowsMinutes = new(
        "operations.modeles.pret.windows-duree", SettingGroups.Operations, "Prêt à l'emploi : installation de Windows, au plus",
        "Installation sans surveillance, outils, cloudbase-init et sysprep : au-delà, l'étape finit en échec et la VM reste à voir dans sa console.",
        SettingType.Integer, "150", Min: 20, Max: 360, Unit: "min", Order: 113);

    public static readonly SettingDefinition ReadyWindowsIdleMinutes = new(
        "operations.modeles.pret.windows-immobile", SettingGroups.Operations, "Prêt à l'emploi : installation de Windows immobile",
        "Windows qui n'écrit presque plus sur son disque pendant cette durée attend à l'écran (édition, clé, langue) : l'étape finit en échec sans attendre la durée maximale. 0 : pas de surveillance.",
        SettingType.Integer, "20", Min: 0, Max: 120, Unit: "min", Order: 119);

    public static readonly SettingDefinition ReadyWindowsIdleMb = new(
        "operations.modeles.pret.windows-immobile-mo", SettingGroups.Operations, "Prêt à l'emploi : écriture d'une installation de Windows active",
        "En dessous de ce volume écrit sur le disque pendant la durée « installation de Windows immobile », l'installation est vue comme arrêtée.",
        SettingType.Integer, "50", Min: 1, Max: 10000, Unit: "Mo", Order: 119);

    public static readonly SettingDefinition ReadyAnswerPurgeMinutes = new(
        "operations.modeles.pret.purge-reponse", SettingGroups.Operations, "Prêt à l'emploi : recherche des ISO de réponse restées",
        "Toutes les N minutes (et au démarrage), les ISO de réponse Windows (mot de passe administrateur) restées sur un stockage au-delà de la durée de l'installation sont supprimées (veto d'armement, audit).",
        SettingType.Integer, "60", Min: 10, Max: 1440, Unit: "min", Order: 118);

    public static readonly SettingDefinition ReadyLinuxDiskGb = new(
        "operations.modeles.pret.linux-disque", SettingGroups.Operations, "Prêt à l'emploi : disque d'un modèle Linux",
        "Taille du disque d'un modèle fait depuis une image cloud : le disque de l'image est agrandi jusque-là.",
        SettingType.Integer, "20", Min: 4, Max: 2048, Unit: "Go", Order: 117);

    public static readonly SettingDefinition ReadyWindowsDiskGb = new(
        "operations.modeles.pret.windows-disque", SettingGroups.Operations, "Prêt à l'emploi : disque d'un modèle Windows",
        "Taille du disque d'un modèle Windows installé depuis une ISO.",
        SettingType.Integer, "60", Min: 32, Max: 2048, Unit: "Go", Order: 114);

    public static readonly SettingDefinition CloudbaseUrl = new(
        "operations.modeles.pret.cloudbase-url", SettingGroups.Operations, "Prêt à l'emploi : adresse de cloudbase-init",
        "Installeur MSI téléchargé par Windows pendant l'installation ; sa signature Cloudbase Solutions est vérifiée.",
        SettingType.Text, "https://cloudbase.it/downloads/CloudbaseInitSetup_Stable_x64.msi", Max: 500, Order: 115);

    public static readonly SettingDefinition CloudbaseSha256 = new(
        "operations.modeles.pret.cloudbase-sha256", SettingGroups.Operations, "Prêt à l'emploi : somme SHA-256 de cloudbase-init",
        "Somme attendue de l'installeur, vérifiée en plus de sa signature. Vide : signature seule.",
        SettingType.Text, "", Max: 64, Order: 116);
}
