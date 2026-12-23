using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Live: rate of the measures pushed to tiles and cards (nodes, VMs, Ceph) and window of the curves at first
///     opening. Same value for the neutral database and for wilco.
/// </summary>
public static class DirectSettings
{
    public static readonly SettingDefinition RhythmSeconds = new(
        "interface.direct.rythme", SettingGroups.Interface, "Rythme du direct",
        "Intervalle de relecture des courbes en direct des tuiles et cartes (nœuds, VM, Ceph), tant qu'une page est ouverte : une mesure par intervalle, 1 s au plus vite, aussi long qu'on veut jusqu'à 1 h. Si une lecture dure plus longtemps, la suivante attend sa fin. Rien n'est enregistré. Remplace le réglage « Trafic par interface et IOPS d'une VM ».",
        SettingType.Integer, "1", Min: 1, Max: 3600, Unit: "s", Public: true, Order: 26);

    public static readonly SettingDefinition DiscMeasures = new(
        "interface.direct.mesures-rond", SettingGroups.Interface, "Mesures dans le rond",
        "Nombre de mesures dessinées dans le rond des tuiles CPU et RAM (fiche VM, nœud) : le rond part vide à l'ouverture de la page et se remplit au fil des mesures reçues, puis glisse. 10 au moins.",
        SettingType.Integer, "10", Min: 10, Max: 60, Public: true, Order: 27);

    public static readonly SettingDefinition DefaultWindow = new(
        "interface.direct.fenetre", SettingGroups.Interface, "Fenêtre par défaut",
        "Durée des petites courbes et du détail à la première ouverture : 5, 15 ou 60 min ; chacun garde ensuite la sienne.",
        SettingType.Choice, "5",
        Choices: [new SettingChoice("5", "5 min"), new SettingChoice("15", "15 min"), new SettingChoice("60", "60 min")],
        Public: true, Order: 28);

    public static readonly SettingDefinition AverageMinutes = new(
        "interface.direct.moyenne", SettingGroups.Interface, "Moyenne du direct",
        "Durée de la moyenne qui remplit la barre des tuiles CPU et RAM quand la courbe en direct est affichée (« moy. 5 min · max 24 h »). Calculée sur les relevés reçus depuis l'ouverture de la page (5 min gardées au plus).",
        SettingType.Integer, "5", Min: 1, Max: 5, Unit: "min", Public: true, Order: 29);

    public static readonly SettingDefinition TileCurveMinutes = new(
        "interface.direct.courbe-tuile", SettingGroups.Interface, "Courbe du direct des tuiles",
        "Durée affichée par la petite courbe « Direct » des tuiles CPU et RAM (fiche VM, nœud, datacenter) : moins d'historique que la fenêtre par défaut des autres courbes. Le détail (clic) garde sa propre fenêtre.",
        SettingType.Integer, "2", Min: 1, Max: 5, Unit: "min", Public: true, Order: 30);
}
