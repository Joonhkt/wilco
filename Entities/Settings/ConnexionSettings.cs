using Entities.Models;

namespace Entities.Settings;

/// <summary>Sign-in through OpenID Connect and through the directory (Settings › Security › Sign-in).</summary>
public static class ConnexionSettings
{
    public static readonly SettingDefinition ProviderTimeoutSeconds = new(
        "securite.connexion.delai", SettingGroups.Security, "Délai d'un fournisseur de connexion",
        "Temps laissé à un fournisseur OpenID, à Microsoft Graph ou à l'annuaire pour répondre.",
        SettingType.Integer, "10", Min: 2, Max: 60, Unit: "s", Order: 100);

    public static readonly SettingDefinition GraphAttempts = new(
        "securite.connexion.graph-essais", SettingGroups.Security, "Essais d'une lecture Microsoft Graph",
        "Lectures tentées quand Microsoft Graph est limité ou occupé (429, 503), en attendant ce qu'il demande, avant d'abandonner.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Order: 101);

    public static readonly SettingDefinition GraphGroupsCacheMinutes = new(
        "securite.connexion.graph-groupes-cache", SettingGroups.Security, "Mémoire des groupes lus par Microsoft Graph",
        "Plus de 200 groupes Entra ID : le jeton n'en porte pas la liste, Microsoft Graph la donne ; elle est gardée ce temps par personne avant d'être relue.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "min", Order: 102);

    public static readonly SettingDefinition GraphMembersCacheMinutes = new(
        "securite.connexion.graph-membres-cache", SettingGroups.Security, "Mémoire des membres d'un groupe Entra ID",
        "Droits › Groupes reliés : le nombre et la liste des membres lus dans Microsoft Graph sont gardés ce temps avant d'être relus.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Order: 103);

    public static readonly SettingDefinition PendingSignInMinutes = new(
        "securite.connexion.validite", SettingGroups.Security, "Validité d'une connexion en cours",
        "Temps pour revenir du fournisseur après avoir cliqué sur son bouton.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "min", Order: 105);

    public static readonly SettingDefinition PersonRefreshMinutes = new(
        "securite.connexion.relecture", SettingGroups.Security, "Relecture d'une personne de l'annuaire",
        "Une personne de l'annuaire ou d'un fournisseur est relue au plus à cet intervalle : introuvable, elle perd droits et clés API/MCP. Les membres des groupes Entra reliés sont relus aussi.",
        SettingType.Integer, "15", Min: 1, Max: 1440, Unit: "min", Order: 110);

    public static readonly SettingDefinition EmailCodeMinutes = new(
        "securite.compte.code-validite", SettingGroups.Security, "Validité d'un code de vérification d'adresse",
        "Temps pour recopier le code reçu par mail dans Mon compte ; au-delà, en demander un nouveau.",
        SettingType.Integer, "15", Min: 1, Max: 120, Unit: "min", Order: 115);

    public static readonly SettingDefinition EmailCodeAttempts = new(
        "securite.compte.code-essais", SettingGroups.Security, "Essais permis sur un code de vérification",
        "Codes faux acceptés avant qu'il faille en demander un nouveau.",
        SettingType.Integer, "5", Min: 1, Max: 10, Unit: "essais", Order: 116);

    public static readonly SettingDefinition EmailCodeResendSeconds = new(
        "securite.compte.code-renvoi", SettingGroups.Security, "Délai avant de renvoyer un code de vérification",
        "Un code déjà envoyé à la même adresse n'est pas renvoyé avant ce délai (double clic, mail lent) : le code reçu reste le bon. 0 : aucun délai.",
        SettingType.Integer, "30", Min: 0, Max: 300, Unit: "s", Order: 116);

    public static readonly SettingDefinition SecretExpiryWarningDays = new(
        "securite.connexion.secret-avertissement", SettingGroups.Security, "Alerte avant l'expiration du secret Entra ID",
        "Jours avant la date d'expiration du secret d'un fournisseur Entra ID (saisie dans Connexion) où une pastille orange apparaît ; passée la date, elle devient rouge.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 117);

    public static readonly SettingDefinition EntraAppSecretDays = new(
        "securite.connexion.entra-secret-jours", SettingGroups.Security, "Connexion à Entra ID : durée du secret",
        "Durée du secret de l'application créée par « Connexion à Entra ID », rangé chiffré dans le fournisseur ; la relancer en crée un nouveau et retire l'ancien.",
        SettingType.Integer, "365", Min: 30, Max: 730, Unit: "jours", Order: 118);
}
