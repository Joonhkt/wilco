using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     AI: "Explain" an alert of the Health page or a failed task. The API key is entered in the "Claude API key" card
///     of the Health theme (encrypted in the database, never sent back); without a key, the button does not appear.
/// </summary>
public static class AiSettings
{
    public static readonly SettingDefinition Enabled = new(
        "ia.active", SettingGroups.Health, "IA : explications",
        "Bouton « Expliquer » sur les alertes, si une clé d'API Claude est saisie.",
        SettingType.Boolean, "true", Order: 900);

    public static readonly SettingDefinition Model = new(
        "ia.modele", SettingGroups.Health, "IA : modèle",
        "Modèle Claude qui explique les alertes.",
        SettingType.Text, "claude-opus-5-5", Max: 64, Order: 910);

    public static readonly SettingDefinition MaxTokens = new(
        "ia.longueur", SettingGroups.Health, "IA : longueur maximale",
        "Longueur maximale d'une explication.",
        SettingType.Integer, "1024", Min: 256, Max: 4096, Unit: "jetons", Order: 920);

    public static readonly SettingDefinition CacheHours = new(
        "ia.cache", SettingGroups.Health, "IA : explications gardées",
        "Durée pendant laquelle une même alerte reçoit la même explication, sans nouvel appel.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 930);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "ia.delai", SettingGroups.Health, "IA : délai de réponse",
        "Temps laissé à l'IA pour répondre, puis « IA injoignable ».",
        SettingType.Integer, "60", Min: 10, Max: 300, Unit: "s", Order: 940);

    public static readonly SettingDefinition Retries = new(
        "ia.essais", SettingGroups.Health, "IA : « Ça ne marche pas »",
        "Nouvelles solutions demandées au plus pour une même explication, puis le texte à copier pour une autre IA ou le support.",
        SettingType.Integer, "3", Min: 0, Max: 5, Order: 950, Public: true);

    public static readonly SettingDefinition ConversationDays = new(
        "ia.conversations.jours", SettingGroups.Health, "IA : conversations gardées",
        "Durée de l'historique des explications (onglet Conversations de Tâches), visible par son auteur seul.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 960, Public: true);
}
