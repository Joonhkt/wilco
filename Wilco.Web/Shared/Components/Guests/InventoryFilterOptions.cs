using Entities.Services;
using Entities.Models;
using static Entities.Localization.Text;
using static Entities.Services.InventoryFilterRules;

namespace Wilco.Shared.Components.Guests;

/// <summary>Choices of the Inventory's Status and HA filters, shared with the scheduler's VM picker.</summary>
public static class InventoryFilterOptions
{
    public static IReadOnlyList<SelectOption<string>> Status =>
    [
        new(InventoryFigures.Running, T("En marche")), new(InventoryFigures.Stopped, T("Arrêtées")), new(InventoryFigures.Paused, T("En pause")),
        new(InventoryFigures.PendingConfig, T("Config en attente")) { Hint = T("appliquée au prochain redémarrage") },
        // VMs without a QEMU agent, read by the Network report (no extra reading): option disabled, or agent that does not answer.
        new(InventoryFigures.AgentOff, T("Sans agent QEMU")) { Hint = T("option désactivée") },
        new(InventoryFigures.AgentSilent, T("Agent QEMU muet")) { Hint = T("ne répond pas") }
    ];

    /// <summary>"Recently restarted" option of the Inventory's Status filter, with its threshold in hours in the hint.</summary>
    public static SelectOption<string> RecentlyRestarted(int hours) =>
        new(InventoryFigures.RecentlyRestarted, T("Redémarrée récemment")) { Hint = T("moins de {0} h", hours) };

    public static IReadOnlyList<SelectOption<string>> Ha =>
        [new(HaManaged, T("Sous HA")), new(HaUnmanaged, T("Hors HA")), new(HaError, T("HA en erreur")) { Hint = T("error, fence, recovery") }];
}
