using Entities.Models;

namespace Entities.Settings;

/// <summary>Mail of a backup run: sending, recipients, template, frequency.</summary>
public static class MailSauvegardeSettings
{
    public const string ModeAll = "tous";
    public const string ModeProblems = "problemes";

    public static readonly SettingDefinition Enabled = new(
        "sauvegardes.mail.actif", SettingGroups.Backups, "Mail de sauvegarde : envoyé",
        "Un mail par passage d'une sauvegarde programmée (bilan en objet, lien vers la page du passage), par la messagerie.",
        SettingType.Boolean, "true", Order: 300);

    public static readonly SettingDefinition Mode = new(
        "sauvegardes.mail.quand", SettingGroups.Backups, "Mail de sauvegarde : quand",
        "À chaque passage, ou seulement s'il y a un avertissement, un échec ou un passage non lancé.",
        SettingType.Choice, ModeAll,
        Choices: [new SettingChoice(ModeAll, "À chaque passage"), new SettingChoice(ModeProblems, "Seulement s'il y a un problème")], Order: 305);

    public static readonly SettingDefinition Recipients = new(
        "sauvegardes.mail.destinataires", SettingGroups.Backups, "Mail de sauvegarde : destinataires",
        "Adresses séparées par des virgules. Vide : les destinataires de la messagerie.",
        SettingType.Text, "", Max: 1000, Order: 310);

    public static readonly SettingDefinition Template = new(
        "sauvegardes.mail.modele", SettingGroups.Backups, "Mail de sauvegarde : modèle HTML",
        "HTML du mail avec ses champs, par exemple {{sauvegarde}}, {{bilan}}, {{a_regarder}} et {{lien}}. Vide : le modèle par défaut.",
        SettingType.Text, "", Max: 2000, Order: 315);

    public static readonly SettingDefinition CheckMinutes = new(
        "sauvegardes.mail.intervalle", SettingGroups.Backups, "Mail de sauvegarde : passages regardés toutes les",
        "Intervalle de la recherche des passages terminés à envoyer.",
        SettingType.Integer, "10", Min: 1, Max: 240, Unit: "min", Order: 320);

    public static readonly SettingDefinition WindowHours = new(
        "sauvegardes.mail.fenetre", SettingGroups.Backups, "Mail de sauvegarde : passages récents seulement",
        "Seuls les passages finis (ou prévus) depuis ce délai sont envoyés : pas de rattrapage d'anciens passages au démarrage.",
        SettingType.Integer, "12", Min: 1, Max: 168, Unit: "h", Order: 325);

    public static readonly SettingDefinition AiMaxTokens = new(
        "sauvegardes.mail.ia-longueur", SettingGroups.Backups, "Mail de sauvegarde : longueur d'un modèle proposé par l'IA",
        "Jetons au plus de la réponse quand l'IA propose un modèle HTML (un modèle complet en demande 2000 à 4000).",
        SettingType.Integer, "6000", Min: 1000, Max: 32000, Unit: "jetons", Order: 330);
}
