using Entities.Models;

namespace Entities.Settings;

/// <summary>Reverse proxy page: last reading kept, timeout of a reading, trial of the ports of an unreadable proxy.</summary>
public static class ReverseProxySettings
{
    public static readonly SettingDefinition RefreshSeconds = new(
        "interface.reverse-proxy.relecture", SettingGroups.Interface, "Reverse proxy : lecture gardée",
        "Durée pendant laquelle la page Reverse proxy montre la dernière lecture des proxys avant de les relire. « Relire » relit aussitôt.",
        SettingType.Integer, "300", Min: 30, Max: 86400, Unit: "s", Order: 90);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "interface.reverse-proxy.delai", SettingGroups.Interface, "Reverse proxy : délai d'une lecture",
        "Durée maximale de la lecture d'un proxy (API de Traefik, SSH d'un HAProxy) ; au-delà, « configuration illisible ».",
        SettingType.Integer, "15", Min: 3, Max: 120, Unit: "s", Order: 91);

    public static readonly SettingDefinition IgnoredHosts = new(
        "interface.reverse-proxy.ecartes", SettingGroups.Interface, "Reverse proxy : adresses jamais déclarées seules",
        "Adresses que la détection ne déclare plus (séparées par des virgules) : un proxy supprimé y est ajouté. En retirer une la laisse redétecter. Pleine, les plus anciennes sont retirées.",
        SettingType.Text, "", Max: 2000, Order: 93);

    public static readonly SettingDefinition PortProbeSeconds = new(
        "interface.reverse-proxy.essai-ports", SettingGroups.Interface, "Reverse proxy : essai des ports",
        "Délai d'essai des ports 80 et 443 d'un proxy illisible (ce que {app} voit quand même).",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "s", Order: 92);

    public static readonly SettingDefinition WriteUser = new(
        "interface.reverse-proxy.compte-ecriture", SettingGroups.Interface, "Reverse proxy : compte d'écriture",
        "Compte SSH de {app} sur le serveur d'un proxy pour ajouter, modifier, retirer un site (clé de {app}, commandes par sudo). Vide : modification coupée.",
        SettingType.Text, Constants.Product.Id, Max: 32, Order: 95);

    public static readonly SettingDefinition TraefikStaticConfig = new(
        "interface.reverse-proxy.traefik-statique", SettingGroups.Interface, "Reverse proxy : configuration de Traefik",
        "Fichier de configuration statique de Traefik, lu pour trouver le dossier des fichiers (providers.file.directory) où {app} écrit ses sites.",
        SettingType.Text, "/etc/traefik/traefik.yml", Max: 200, Order: 96);

    public static readonly SettingDefinition WriteMaxKiB = new(
        "interface.reverse-proxy.taille-ecriture", SettingGroups.Interface, "Reverse proxy : taille d'un fichier écrit",
        "Taille maximale d'un fichier écrit par le script root de {app} sur le proxy (site Traefik, haproxy.cfg) ; au-delà, refusé sans rien changer. Pris en compte au prochain « Connecter ».",
        SettingType.Integer, "1024", Min: 16, Max: 65536, Unit: "Ko", Order: 98);

    public static readonly SettingDefinition ApplyWaitSeconds = new(
        "interface.reverse-proxy.attente-ecriture", SettingGroups.Interface, "Reverse proxy : attente d'un changement",
        "Après l'écriture d'un site sur Traefik, durée d'attente de son routeur ; au-delà ou en erreur, l'ancien fichier est remis.",
        SettingType.Integer, "20", Min: 5, Max: 120, Unit: "s", Order: 97);

    public static readonly SettingDefinition CollapseAbove = new(
        "interface.reverse-proxy.groupes-replies", SettingGroups.Interface, "Reverse proxy : groupes repliés au-delà de",
        "Vue graphique : au-delà de ce nombre de sites d'un proxy, les sites d'une même application sont repliés en une ligne et le flux défile.",
        SettingType.Integer, "12", Min: 1, Max: 1000, Unit: "sites", Order: 94);
}
