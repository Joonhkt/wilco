using Entities.Models;

namespace Entities.Settings;

/// <summary>Docker: proposed folder of the stacks, SSH timeouts, parallel reads, log lines.</summary>
public static class DockerSettings
{
    public static readonly SettingDefinition StacksDir = new(
        "operations.docker.dossier", SettingGroups.Operations, "Docker : dossier des piles",
        "Dossier des piles Compose proposé à la connexion d'un hôte Docker.",
        SettingType.Text, "/opt/stacks", Max: 250, Order: 103);

    public static readonly SettingDefinition ConnectSeconds = new(
        "operations.docker.connexion", SettingGroups.Operations, "Docker : délai de connexion",
        "Délai de connexion SSH à un hôte Docker.",
        SettingType.Integer, "10", Min: 2, Max: 120, Unit: "s", Order: 103);

    public static readonly SettingDefinition ActionMinutes = new(
        "operations.docker.action", SettingGroups.Operations, "Docker : durée d'une action",
        "Durée maximale d'une action sur une pile ou un conteneur (mise à jour comprise).",
        SettingType.Integer, "15", Min: 1, Max: 120, Unit: "min", Order: 103);

    public static readonly SettingDefinition Parallel = new(
        "operations.docker.simultanes", SettingGroups.Operations, "Docker : hôtes lus à la fois",
        "Hôtes Docker lus en même temps par la page Docker.",
        SettingType.Integer, "6", Min: 1, Max: 20, Unit: "hôtes", Public: true, Order: 103);

    public static readonly SettingDefinition BackgroundSeconds = new(
        "operations.docker.lecture-fond", SettingGroups.Operations, "Docker : relecture en fond",
        "Intervalle de relecture des hôtes Docker en fond : les pages Docker montrent la dernière lecture sans attendre SSH.",
        SettingType.Integer, "60", Min: 15, Max: 3600, Unit: "s", Order: 103);

    public static readonly SettingDefinition LogLines = new(
        "operations.docker.journaux", SettingGroups.Operations, "Docker : lignes des journaux",
        "Dernières lignes montrées à l'ouverture des journaux d'une pile ou d'un conteneur.",
        SettingType.Integer, "200", Min: 10, Max: 5000, Unit: "lignes", Order: 103);

    public static readonly SettingDefinition FileKilobytes = new(
        "operations.docker.fichier", SettingGroups.Operations, "Docker : taille d'un fichier",
        "Taille maximale de compose.yaml ou de .env enregistrés depuis {app}.",
        SettingType.Integer, "256", Min: 16, Max: 4096, Unit: "Ko", Order: 103);

    public static readonly SettingDefinition OutputMegabytes = new(
        "operations.docker.lecture-max", SettingGroups.Operations, "Docker et SSH : taille d'une lecture",
        "Taille maximale lue par commande sur un hôte Docker ou un nœud en SSH (compose.yaml, .env, liste des conteneurs) ; au-delà, la lecture est coupée.",
        SettingType.Integer, "4", Min: 1, Max: 64, Unit: "Mo", Order: 103);

    public static readonly SettingDefinition WebProbeSeconds = new(
        "operations.docker.web-essai", SettingGroups.Operations, "Docker : essai d'une interface web",
        "Délai d'essai d'un port publié (https puis http) pour savoir s'il a une interface web à ouvrir.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "s", Order: 103);

    public static readonly SettingDefinition UpdateCheckSeconds = new(
        "operations.docker.maj-delai", SettingGroups.Operations, "Docker : délai de la recherche de mises à jour",
        "Délai accordé au registre pour répondre, par image, quand on cherche les mises à jour d'un hôte Docker (rien n'est tiré ni redémarré).",
        SettingType.Integer, "20", Min: 2, Max: 120, Unit: "s", Order: 103);

    public static readonly SettingDefinition WebProbeMinutes = new(
        "operations.docker.web-relecture", SettingGroups.Operations, "Docker : relecture des interfaces web",
        "Durée pendant laquelle le résultat de l'essai d'un port publié est gardé avant d'être refait.",
        SettingType.Integer, "30", Min: 1, Max: 1440, Unit: "min", Order: 103);

    public static readonly SettingDefinition MessageKilobytes = new(
        "operations.docker.message", SettingGroups.Operations, "Docker : taille d'une saisie",
        "Taille maximale d'un message du navigateur vers le terminal d'un conteneur (collage) ; au-delà, la session est fermée.",
        SettingType.Integer, "64", Min: 4, Max: 1024, Unit: "Ko", Order: 103);

    /// <summary>
    ///     Private network allowed for the "URL" of a new stack: empty, the whole private network is refused (loopback and link-local
    ///     always are), the Internet stays allowed.
    /// </summary>
    public static readonly SettingDefinition ComposeAllowed = new(
        "operations.docker.adresses-permises", SettingGroups.Operations, "Docker : adresses privées permises",
        "Noms d'hôte ou réseaux (CIDR) du réseau privé où lire le compose.yaml d'une nouvelle pile, séparés par des virgules. Vide : tout le réseau privé est refusé ; Internet reste permis.",
        SettingType.Text, "", Max: 1000, Order: 103);
}
