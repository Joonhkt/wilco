using Entities.Models;

namespace Entities.Settings;

/// <summary>Management dashboard (executives): unit costs, projection assumptions, daily history.</summary>
public static class PilotageSettings
{
    public static readonly SettingDefinition RamCostPerGbMonth = new(
        "pilotage.cout.ram", SettingGroups.Pilotage, "Coût mensuel d'un Go de RAM",
        "Coût complet d'un Go de RAM par mois (achat amorti, hébergement, énergie, maintenance).",
        SettingType.Decimal, "2", Min: 0, Max: 1000, Unit: "€ / Go / mois", Order: 10);

    public static readonly SettingDefinition StorageCostPerTbMonth = new(
        "pilotage.cout.stockage", SettingGroups.Pilotage, "Coût mensuel d'un To de stockage",
        "Coût complet d'un To de stockage par mois : coût de l'infrastructure.",
        SettingType.Decimal, "15", Min: 0, Max: 100000, Unit: "€ / To / mois", Order: 20);

    public static readonly SettingDefinition NodeRamGb = new(
        "pilotage.noeud-type.ram", SettingGroups.Pilotage, "RAM d'un nœud type",
        "RAM du serveur qu'on achèterait : la décision d'achat compte en nœuds de cette taille.",
        SettingType.Integer, "512", Min: 16, Max: 16384, Unit: "Go", Order: 30);

    public static readonly SettingDefinition MinutesSavedPerEnvironment = new(
        "pilotage.roi.minutes-gagnees", SettingGroups.Pilotage, "Minutes gagnées par environnement de labo",
        "Temps de préparation à la main d'un environnement sans le labo : base du retour sur investissement.",
        SettingType.Integer, "90", Min: 0, Max: 10000, Unit: "min", Order: 40);

    public static readonly SettingDefinition HourlyCost = new(
        "pilotage.roi.cout-horaire", SettingGroups.Pilotage, "Coût horaire d'une personne",
        "Coût chargé d'une heure de travail, pour valoriser le temps gagné.",
        SettingType.Decimal, "50", Min: 0, Max: 10000, Unit: "€ / h", Order: 50);

    public static readonly SettingDefinition ExtraPeople = new(
        "pilotage.decision.personnes", SettingGroups.Pilotage, "Personnes de plus (décision d'achat)",
        "Personnes ajoutées dans la décision d'achat ; chaque widget peut le changer.",
        SettingType.Integer, "5", Min: 1, Max: 1000, Unit: "personnes", Order: 60);

    public static readonly SettingDefinition ProjectionWindowDays = new(
        "pilotage.decision.fenetre", SettingGroups.Pilotage, "Période du rythme de croissance",
        "Période dont la tendance de la RAM réservée est prolongée pour dater le plafond du labo.",
        SettingType.Integer, "30", Min: 7, Max: 365, Unit: "jours", Order: 70);

    public static readonly SettingDefinition LaboRamCeilingGb = new(
        "pilotage.labo.plafond-ram", SettingGroups.Pilotage, "Plafond de RAM du labo",
        "RAM du labo sans « RAM totale max » réglée. 0 : RAM du cluster du labo, moins ses autres VM.",
        SettingType.Integer, "0", Min: 0, Max: 1048576, Unit: "Go", Order: 80);

    public static readonly SettingDefinition TopUsers = new(
        "pilotage.top.utilisateurs", SettingGroups.Pilotage, "Personnes dans le top des utilisateurs",
        "Personnes listées par « Top des utilisateurs du labo » (par RAM réservée).",
        SettingType.Integer, "10", Min: 3, Max: 100, Unit: "personnes", Order: 90);

    public static readonly SettingDefinition SnapshotHour = new(
        "pilotage.instantanes.heure", SettingGroups.Pilotage, "Heure de l'instantané quotidien",
        "Heure locale de l'instantané quotidien (pris aussi au démarrage s'il manque).",
        SettingType.Integer, "1", Min: 0, Max: 23, Unit: "h", Order: 100);

    public static readonly SettingDefinition SnapshotRetentionDays = new(
        "pilotage.instantanes.retention", SettingGroups.Pilotage, "Conservation des instantanés",
        "Durée de conservation des instantanés du pilotage.",
        SettingType.Integer, "730", Min: 30, Max: 3650, Unit: "jours", Order: 110);

    public static readonly SettingDefinition HistoryDays = new(
        "pilotage.historique.jours", SettingGroups.Pilotage, "Historique envoyé aux widgets",
        "Jours d'instantanés envoyés aux widgets du pilotage (au moins 90).",
        SettingType.Integer, "90", Min: 90, Max: 366, Unit: "jours", Order: 120);
}
