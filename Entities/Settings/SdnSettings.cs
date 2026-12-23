using Entities.Models;

namespace Entities.Settings;

/// <summary>SDN page: wait for each node after "Apply", delay before the Health alert on forgotten changes.</summary>
public static class SdnSettings
{
    public static readonly SettingDefinition ApplyCheckSeconds = new(
        "sdn.application.attente", SettingGroups.Operations, "SDN : attente de chaque nœud après Appliquer",
        "Délai pour que chaque nœud ait appliqué ses zones SDN, puis l'étape échoue.",
        SettingType.Integer, "120", Min: 10, Max: 3600, Unit: "s", Order: 470);

    public static readonly SettingDefinition PendingWarningHours = new(
        "sdn.sante.non-applique", SettingGroups.Operations, "SDN : changements non appliqués signalés après",
        "Délai après lequel des changements SDN enregistrés mais pas appliqués passent en alerte dans la Santé.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 471);

    public static readonly SettingDefinition FreeIpsWarningPercent = new(
        "sdn.sous-reseaux.libres-seuil", SettingGroups.Operations, "SDN : IP libres sous lesquelles un sous-réseau passe en orange",
        "Part d'adresses libres d'un sous-réseau (onglet Sous-réseaux) sous laquelle la colonne Libres passe en orange.",
        SettingType.Integer, "10", Min: 0, Max: 100, Unit: "%", Order: 472);
}
