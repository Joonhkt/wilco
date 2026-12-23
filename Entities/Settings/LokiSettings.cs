using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Loki (optional): node logs read from a Loki fed by rsyslog (through promtail or Alloy); without an address, or if Loki
///     answers badly, the Logs page reads at the source as before. The credential (password or token) is not set here: it goes to the vault.
/// </summary>
public static class LokiSettings
{
    public static readonly SettingDefinition Url = new(
        "operations.loki.adresse", SettingGroups.Observabilite, "Loki : adresse",
        "Adresse de base de Loki (« http://loki:3100 »). Vide : les journaux des nœuds sont lus à la source. VM et conteneurs restent lus à la source.",
        SettingType.Text, "", Max: 256, Order: 10);

    public static readonly SettingDefinition OrgId = new(
        "operations.loki.locataire", SettingGroups.Observabilite, "Loki : locataire",
        "Valeur de l'en-tête X-Scope-OrgID, si Loki sépare ses locataires. Vide : aucun en-tête.",
        SettingType.Text, "", Max: 64, Order: 11);

    public static readonly SettingDefinition Auth = new(
        "operations.loki.authentification", SettingGroups.Observabilite, "Loki : authentification",
        "Aucune, identifiant et mot de passe (Basic) ou jeton (Bearer). Le secret est rangé au coffre, jamais affiché.",
        SettingType.Choice, "none",
        Choices: [new SettingChoice("none", "Aucune"), new SettingChoice("basic", "Identifiant et mot de passe"), new SettingChoice("bearer", "Jeton")],
        Order: 12);

    public static readonly SettingDefinition Username = new(
        "operations.loki.identifiant", SettingGroups.Observabilite, "Loki : identifiant",
        "Identifiant de l'authentification Basic ; son mot de passe est au coffre.",
        SettingType.Text, "", Max: 128, Order: 13);

    public static readonly SettingDefinition HostLabel = new(
        "operations.loki.etiquette-noeud", SettingGroups.Observabilite, "Loki : étiquette du nœud",
        "Nom de l'étiquette Loki qui porte le nom du nœud (celui de Proxmox). Défaut « host ».",
        SettingType.Text, "host", Max: 64, Order: 14);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "operations.loki.delai", SettingGroups.Observabilite, "Loki : délai de réponse",
        "Au-delà, la lecture bascule sur la lecture à la source pour le nœud concerné.",
        SettingType.Integer, "10", Min: 2, Max: 60, Unit: "s", Order: 15);
}
