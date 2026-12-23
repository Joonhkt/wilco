using Entities.Models;

namespace Entities.Settings;

/// <summary>"{app} status" page: thresholds of the marks and of the alerts, cache of the audit chain (Settings › Security).</summary>
public static class EtatWilcoSettings
{
    public static readonly SettingDefinition MuteAfterSeconds = new(
        "securite.etat.muet", SettingGroups.Security, "Connecteur muet après",
        "Un connecteur dont le tunnel est coupé depuis ce temps passe en « muet » : trait rouge, alerte de l'État et de la Santé.",
        SettingType.Integer, "120", Min: 10, Max: 3600, Unit: "s", Order: 445);

    // Silent portal: the broken link could only be seen on the diagram, without an alert.
    public static readonly SettingDefinition PortalMuteAfterMinutes = new(
        "securite.etat.portail-muet", SettingGroups.Security, "Portail muet après",
        "Un portail sans échange réussi avec le cœur depuis ce temps (vue non poussée ou non accusée) passe en « muet » : alerte de l'État et de la Santé.",
        SettingType.Integer, "5", Min: 1, Max: 1440, Unit: "min", Order: 447);

    public static readonly SettingDefinition SlowPingMs = new(
        "securite.etat.lent", SettingGroups.Security, "Lien lent au-delà de",
        "Un lien (base, portail) qui répond plus lentement passe en orange dans le schéma de l'État.",
        SettingType.Integer, "500", Min: 10, Max: 10000, Unit: "ms", Order: 450);

    public static readonly SettingDefinition CertificateDays = new(
        "securite.etat.certificat", SettingGroups.Security, "Certificat de lien : alerte sous",
        "Le certificat d'un connecteur ou du portail qui expire dans moins de jours que cela déclenche une alerte.",
        SettingType.Integer, "14", Min: 1, Max: 90, Unit: "jours", Order: 455);

    public static readonly SettingDefinition ChainCacheMinutes = new(
        "securite.etat.chaine", SettingGroups.Security, "Vérification de la chaîne d'audit",
        "La chaîne d'audit est relue au plus souvent à cet intervalle (la page et la Santé en lisent le dernier résultat).",
        SettingType.Integer, "10", Min: 1, Max: 1440, Unit: "min", Order: 460);

    public static readonly SettingDefinition RefreshSeconds = new(
        "securite.etat.rafraichir", SettingGroups.Security, "Rafraîchissement de la page État",
        "La page État de {app} se relit toute seule à cet intervalle.",
        SettingType.Integer, "10", Min: 2, Max: 300, Unit: "s", Order: 465);
}
