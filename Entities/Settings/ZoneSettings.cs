using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Zone connector: verification of the core's signed orders and arming exemptions
///     (Settings › Security). Read by the connector through <c>IConnecteurSettings</c>.
/// </summary>
public static class ZoneSettings
{
    public static readonly SettingDefinition OrderExpirySeconds = new(
        "securite.zone.ordre-validite", SettingGroups.Security, "Validité d'un ordre du cœur",
        "Temps au-delà duquel le connecteur refuse un ordre signé par le cœur.",
        SettingType.Integer, "120", Min: 5, Max: 120, Unit: "s", RequiresRestart: true, Order: 400);

    public static readonly SettingDefinition ClockSkewSeconds = new(
        "securite.zone.decalage-horloge", SettingGroups.Security, "Décalage d'horloge toléré",
        "Avance permise de l'horloge du cœur sur celle du connecteur.",
        SettingType.Integer, "5", Min: 0, Max: 60, Unit: "s", RequiresRestart: true, Order: 405);

    public static readonly SettingDefinition MaxPayloadKb = new(
        "securite.zone.charge-max", SettingGroups.Security, "Taille maximale d'un ordre",
        "Un ordre plus gros est refusé par le connecteur.",
        SettingType.Integer, "256", Min: 16, Max: 4096, Unit: "Ko", RequiresRestart: true, Order: 410);

    public static readonly SettingDefinition MaxOrderNumbers = new(
        "securite.zone.numeros-max", SettingGroups.Security, "Numéros d'ordre retenus",
        "Numéros gardés par le connecteur contre le rejeu ; au-delà, il refuse plutôt que d'oublier.",
        SettingType.Integer, "100000", Min: 1000, Max: 1000000, Unit: "numéros", RequiresRestart: true, Order: 415);

    public static readonly SettingDefinition ConsolePasskey = new(
        "securite.zone.console-passkey", SettingGroups.Security, "Consoles et fichiers en prod : passkey",
        "Ouvrir l'écran ou le terminal d'une VM de production, ou les fichiers d'une de ses sauvegardes, se signe avec une passkey. Sans effet tant que « Armement de la prod par passkey » est désactivé.",
        SettingType.Boolean, "true", Order: 420);

    public static readonly SettingDefinition ProductionPasskey = new(
        "securite.zone.armement-passkey", SettingGroups.Security, "Armement de la prod par passkey",
        "Armer un datacenter de production se signe avec une passkey, pour une portée précise (gestes, nombre, 30 min) ; le code à 4 chiffres reste pour le test et le labo.",
        SettingType.Boolean, "false", Order: 425);

    public static readonly SettingDefinition PasskeyScheduleDays = new(
        "securite.zone.passkey-programmation-jours", SettingGroups.Security, "Portée passkey d'une programmation",
        "Durée la plus longue qu'une passkey peut signer pour une clé API/MCP, ou pour une programmation derrière un connecteur distant ; au-delà, signer à nouveau. Les autres programmations n'ont pas de fin.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "j", Order: 426);

    public static readonly SettingDefinition PasskeyOfflineMinutes = new(
        "securite.zone.passkey-hors-ligne-minutes", SettingGroups.Security, "Coupure du connecteur distant",
        "Après une coupure du tunnel plus longue, le connecteur distant refuse les portées passkey vues avant : elles se signent à nouveau.",
        SettingType.Integer, "60", Min: 5, Max: 10080, Unit: "min", Order: 427);

    public static readonly SettingDefinition PasskeyOrdersPerOperation = new(
        "securite.zone.passkey-ordres-par-operation", SettingGroups.Security, "Écritures par opération d'une clé ou d'un job",
        "Le connecteur distant compte lui-même les écritures de chaque opération d'une clé API/MCP ou d'un lancement de job sous passkey ; au-delà, refusées.",
        SettingType.Integer, "200", Min: 1, Max: 10000, Unit: "écritures", Order: 428);

    public static readonly SettingDefinition VmServices = new(
        "securite.zone.services-vm", SettingGroups.Security, "Services redémarrables dans une VM",
        "Services qu'un geste peut redémarrer dans une VM : clé=service Linux|service Windows, séparés par « ; » (application=monservice|MonService) ; vide : aucun.",
        SettingType.Text, "", Max: 1000, Order: 428);

    public static readonly SettingDefinition PasskeyOrigin = new(
        "securite.zone.passkey-adresse", SettingGroups.Security, "Adresse de {app} pour les passkeys",
        "Adresse HTTPS exacte où {app} est ouvert (https://wilco.example.com) : les passkeys y sont liées ; une adresse IP ne convient pas.",
        SettingType.Text, "", Max: 200, Order: 430);

    public static readonly SettingDefinition ConnecteurLxcScript = new(
        "securite.zone.connecteur-script-lxc", SettingGroups.Security, "Script d'installation LXC du connecteur",
        "Adresse HTTPS du script qui crée le conteneur LXC du connecteur sur un nœud (onglet LXC de « Ajouter une prod ») ; vide : commande pct exec dans un conteneur déjà créé.",
        SettingType.Text, "", Max: 300, Order: 432);

    public static readonly SettingDefinition IdentityRotationDays = new(
        "securite.zone.identite-rotation", SettingGroups.Security, "Durée d'un jeton Proxmox personnel",
        "Fin des jetons que {app} crée à chaque personne sur Proxmox (jeton à la main et jeton automatique) ; renouvelés avant cette date.",
        SettingType.Integer, "90", Min: 7, Max: 365, Unit: "jours", Order: 445);

    public static readonly SettingDefinition IdentityResyncMinutes = new(
        "securite.zone.identite-resynchro", SettingGroups.Security, "Resynchronisation des identités Proxmox",
        "Intervalle entre deux contrôles des personnes et de leurs profils sur Proxmox (arrivées, départs, changements de profil, jetons à renouveler).",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "minutes", Order: 446);

    public static readonly SettingDefinition IdentitySignInMinutes = new(
        "securite.zone.identite-connexion", SettingGroups.Security, "Contrôle des identités Proxmox à la connexion",
        "Une connexion relance le contrôle des identités Proxmox si le dernier date de plus que ce délai.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "minutes", Order: 447);

    public static readonly SettingDefinition IdentityRoleGroups = new(
        "securite.zone.identite-groupes", SettingGroups.Security, "Groupes Proxmox des rôles",
        "Groupe Proxmox d'un rôle quand il n'est pas « wilco-<rôle> » (« Rôle : wilco-groupe », séparés par « ; ») : garde les groupes déjà créés sur les clusters. Vide : wilco-<rôle> pour chaque rôle.",
        SettingType.Text, "", Max: 1000, Order: 448);
    public static readonly SettingDefinition CoreKeyOverlapHours = new(
        "securite.zone.cle-coeur-recouvrement", SettingGroups.Security, "Recouvrement de la clé du cœur",
        "Après un renouvellement de la clé qui signe les ordres, temps pendant lequel les connecteurs acceptent encore l'ancienne.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 450);
}
