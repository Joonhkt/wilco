using Entities.Models;

namespace Entities.Settings;

/// <summary>"Load and optimization" report: threshold of the "RAM RRD above allocated" list and thresholds of the recommendations.</summary>
public static class ChargeSettings
{
    // Explicit threshold, 105% by default (a VM's RRD sometimes exceeds the allocated amount by a few points).
    public static readonly SettingDefinition RamAboveAllocated = new(
        "interface.rapports.charge.ram-seuil", SettingGroups.Interface, "Charge : RAM RRD au-dessus de l'allouée",
        "Rapports › Charge et optimisation : une VM est listée à part quand le pic de RAM de la RRD dépasse cette part de la RAM allouée (la valeur n'est jamais corrigée).",
        SettingType.Integer, "105", Min: 100, Max: 1000, Unit: "%", Order: 80);

    // Recommendations: the RAM gap between nodes reuses the Health "RAM gap between nodes" (HealthSettings).
    public static readonly SettingDefinition RecoCephFull = new(
        "interface.rapports.charge.reco.ceph-plein", SettingGroups.Interface, "Charge : Ceph, hôte le plus plein",
        "Rapports › Charge et optimisation › Recommandations : occupation des OSD d'un hôte à partir de laquelle Ceph est signalé, avant l'alerte « nearfull » de Ceph.",
        SettingType.Integer, "70", Min: 30, Max: 95, Unit: "%", Order: 81);

    public static readonly SettingDefinition RecoIowait = new(
        "interface.rapports.charge.reco.attente-es", SettingGroups.Interface, "Charge : attente E/S d'un nœud",
        "Rapports › Charge et optimisation › Recommandations : pic d'attente E/S d'un nœud à partir duquel une recommandation apparaît.",
        SettingType.Integer, "30", Min: 5, Max: 100, Unit: "%", Order: 82);

    public static readonly SettingDefinition RecoVcpuHeadroom = new(
        "interface.rapports.charge.reco.vcpu-marge", SettingGroups.Interface, "Charge : marge de vCPU",
        "Rapports › Charge et optimisation › Recommandations : une VM a trop de vCPU quand elle en a plus que son pic de cœurs utilisés plus cette marge.",
        SettingType.Integer, "25", Min: 0, Max: 200, Unit: "%", Order: 83);

    public static readonly SettingDefinition RecoOsdLatency = new(
        "interface.rapports.charge.reco.latence-osd", SettingGroups.Interface, "Charge : latence d'un OSD",
        "Rapports › Charge et optimisation › Recommandations : latence de commit d'un OSD à partir de laquelle une recommandation apparaît.",
        SettingType.Integer, "20", Min: 1, Max: 1000, Unit: "ms", Order: 84);

    public static readonly SettingDefinition RecoShown = new(
        "interface.rapports.charge.reco.affichees", SettingGroups.Interface, "Charge : recommandations affichées",
        "Rapports › Charge et optimisation › Recommandations : nombre montré d'emblée, les autres derrière « Voir les autres ».",
        SettingType.Integer, "6", Min: 1, Max: 30, Order: 85);

    public static readonly SettingDefinition RecoAiMaxTokens = new(
        "interface.rapports.charge.reco.ia-jetons", SettingGroups.Interface, "Charge : longueur de la réponse de l'IA",
        "Rapports › Charge et optimisation › Demander à l'IA : nombre de jetons au plus dans la réponse (les pistes de tous les axes).",
        SettingType.Integer, "1500", Min: 300, Max: 8000, Unit: "jetons", Order: 86);

    // Capacity: thresholds of the verdicts, of the limiting items, VM groups and business hours.

    public static readonly SettingDefinition CapacityTarget = new(
        "interface.rapports.charge.capacite.cible", SettingGroups.Interface, "Charge : remplissage visé",
        "Rapports › Charge et capacité : remplissage à retrouver ; la quantité manquante est celle qui ramène le p95 sous cette part.",
        SettingType.Integer, "70", Min: 30, Max: 95, Unit: "%", Order: 87);

    public static readonly SettingDefinition CapacityCpuShort = new(
        "interface.rapports.charge.capacite.cpu", SettingGroups.Interface, "Charge : CPU en manque",
        "Rapports › Charge et capacité : threads utilisés au p95, sur les threads de l'hôte, à partir desquels le CPU manque.",
        SettingType.Integer, "80", Min: 30, Max: 100, Unit: "%", Order: 88);

    public static readonly SettingDefinition CapacityRamShort = new(
        "interface.rapports.charge.capacite.ram", SettingGroups.Interface, "Charge : RAM en manque",
        "Rapports › Charge et capacité : RAM utilisée au p95, sur la RAM de l'hôte, à partir de laquelle la RAM manque.",
        SettingType.Integer, "75", Min: 30, Max: 100, Unit: "%", Order: 89);

    public static readonly SettingDefinition CapacityStorageShort = new(
        "interface.rapports.charge.capacite.stockage", SettingGroups.Interface, "Charge : stockage en manque",
        "Rapports › Charge et capacité : stockage occupé à partir duquel les disques manquent.",
        SettingType.Integer, "80", Min: 30, Max: 100, Unit: "%", Order: 90);

    public static readonly SettingDefinition CapacityIowait = new(
        "interface.rapports.charge.capacite.iowait", SettingGroups.Interface, "Charge : IOwait d'un nœud",
        "Rapports › Charge et capacité : attente E/S au p95 à partir de laquelle les disques d'un nœud sont lents.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "%", Order: 91);

    public static readonly SettingDefinition CapacityContention = new(
        "interface.rapports.charge.capacite.contention", SettingGroups.Interface, "Charge : contention CPU",
        "Rapports › Charge et capacité : pression CPU (PSI « some ») au p95 à partir de laquelle un nœud est en contention.",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "%", Order: 92);

    public static readonly SettingDefinition CapacityTrendDays = new(
        "interface.rapports.charge.capacite.tendance", SettingGroups.Interface, "Charge : historique d'une tendance",
        "Rapports › Charge et capacité : durée de mesures en deçà de laquelle la date de remplissage n'est pas donnée (« tendance inconnue »).",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "jours", Order: 93);

    public static readonly SettingDefinition CapacityBuildVcpu = new(
        "interface.rapports.charge.capacite.build", SettingGroups.Interface, "Charge : vCPU d'un build",
        "Rapports › Charge et capacité : une VM du groupe dev compte comme un build quand elle utilise plus de vCPU que ce nombre.",
        SettingType.Integer, "3", Min: 1, Max: 128, Unit: "vCPU", Order: 94);

    public static readonly SettingDefinition CapacityUndersizedPercent = new(
        "interface.rapports.charge.capacite.sous-dim", SettingGroups.Interface, "Charge : VM sous-dimensionnée, seuil",
        "Rapports › Charge et capacité : part des vCPU utilisée au-delà de laquelle une VM compte ses heures chargées.",
        SettingType.Integer, "80", Min: 50, Max: 100, Unit: "%", Order: 95);

    public static readonly SettingDefinition CapacityUndersizedHours = new(
        "interface.rapports.charge.capacite.sous-dim-heures", SettingGroups.Interface, "Charge : VM sous-dimensionnée, durée",
        "Rapports › Charge et capacité : heures chargées par mois au-delà desquelles une VM est sous-dimensionnée.",
        SettingType.Integer, "10", Min: 1, Max: 720, Unit: "h", Order: 96);

    public static readonly SettingDefinition CapacityAnomalyPercent = new(
        "interface.rapports.charge.capacite.anomalie", SettingGroups.Interface, "Charge : VM en anomalie, seuil",
        "Rapports › Charge et capacité : part des vCPU utilisée qui, tenue sans interruption, signale une anomalie probable.",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Order: 97);

    public static readonly SettingDefinition CapacityAnomalyHours = new(
        "interface.rapports.charge.capacite.anomalie-heures", SettingGroups.Interface, "Charge : VM en anomalie, durée",
        "Rapports › Charge et capacité : durée d'affilée au seuil d'anomalie au-delà de laquelle la VM est signalée.",
        SettingType.Integer, "6", Min: 1, Max: 168, Unit: "h", Order: 98);

    public static readonly SettingDefinition CapacityBurstPercent = new(
        "interface.rapports.charge.capacite.rafales", SettingGroups.Interface, "Charge : VM plafonnée en rafales",
        "Rapports › Charge et capacité : part des vCPU utilisée qui compte comme le plafond lors des rafales.",
        SettingType.Integer, "98", Min: 50, Max: 100, Unit: "%", Order: 99);

    public static readonly SettingDefinition CapacitySwapMib = new(
        "interface.rapports.charge.capacite.swap", SettingGroups.Interface, "Charge : swap d'un hôte",
        "Rapports › Charge et capacité : swap utilisé au pic au-delà duquel un hôte est signalé.",
        SettingType.Integer, "0", Min: 0, Max: 65536, Unit: "Mio", Order: 100);

    public static readonly SettingDefinition CapacityDevPatterns = new(
        "interface.rapports.charge.capacite.groupe-dev", SettingGroups.Interface, "Charge : VM du groupe dev",
        "Rapports › Charge et capacité : motifs de nom des VM de développement, séparés par des virgules (* : n'importe quels caractères). Vide : aucune.",
        SettingType.Text, "", Max: 500, Order: 101);

    public static readonly SettingDefinition CapacityCiPatterns = new(
        "interface.rapports.charge.capacite.groupe-ci", SettingGroups.Interface, "Charge : VM du groupe ci",
        "Rapports › Charge et capacité : motifs de nom des VM d'intégration continue, séparés par des virgules (* : n'importe quels caractères). Vide : aucune.",
        SettingType.Text, "", Max: 500, Order: 102);

    public static readonly SettingDefinition CapacityWorkStart = new(
        "interface.rapports.charge.capacite.heures-debut", SettingGroups.Interface, "Charge : début des heures ouvrées",
        "Rapports › Charge et capacité : heure locale où commencent les heures ouvrées.",
        SettingType.Integer, "8", Min: 0, Max: 23, Unit: "h", Order: 103);

    public static readonly SettingDefinition CapacityWorkEnd = new(
        "interface.rapports.charge.capacite.heures-fin", SettingGroups.Interface, "Charge : fin des heures ouvrées",
        "Rapports › Charge et capacité : heure locale où finissent les heures ouvrées (exclue).",
        SettingType.Integer, "19", Min: 1, Max: 24, Unit: "h", Order: 104);

    public static readonly SettingDefinition CapacityWorkDays = new(
        "interface.rapports.charge.capacite.jours-ouvres", SettingGroups.Interface, "Charge : jours ouvrés",
        "Rapports › Charge et capacité : jours des heures ouvrées, 1 pour lundi à 7 pour dimanche, séparés par des virgules.",
        SettingType.Text, "1,2,3,4,5", Max: 20, Order: 105);

    public static readonly SettingDefinition CapacityPower = new(
        "interface.rapports.charge.capacite.alimentation", SettingGroups.Interface, "Charge : alimentation, seuil",
        "Rapports › Charge et capacité : part de la capacité des blocs d'alimentation que le pic de consommation ne doit pas dépasser.",
        SettingType.Integer, "85", Min: 10, Max: 100, Unit: "%", Order: 106);

    public static readonly SettingDefinition CapacityContentionTop = new(
        "interface.rapports.charge.capacite.contention-vm", SettingGroups.Interface, "Charge : VM en contention affichées",
        "Rapports › Charge et capacité : nombre de VM les plus en contention CPU (p95 de la pression PSI) montrées dans la section Contention.",
        SettingType.Integer, "10", Min: 1, Max: 100, Order: 107);

    public static readonly SettingDefinition CephSampleMinutes = new(
        "interface.rapports.charge.capacite.ceph-echantillon", SettingGroups.Interface, "Charge : relevé des latences Ceph",
        "Rapports › Charge et capacité : temps entre deux relevés des latences des OSD (Proxmox ne donne que l'instantané ; le p95 est calculé sur les relevés).",
        SettingType.Integer, "10", Min: 1, Max: 120, Unit: "min", Order: 108);

    public static readonly SettingDefinition CephSampleHours = new(
        "interface.rapports.charge.capacite.ceph-historique", SettingGroups.Interface, "Charge : historique des latences Ceph",
        "Rapports › Charge et capacité : durée pendant laquelle les relevés de latence des OSD sont gardés en mémoire (perdus au redémarrage de l'API).",
        SettingType.Integer, "168", Min: 1, Max: 720, Unit: "h", Order: 109);

    public static readonly SettingDefinition CapacityReferenceHistory = new(
        "interface.rapports.charge.capacite.references", SettingGroups.Interface, "Charge : références gardées",
        "Rapports › Charge et capacité : références « avant / après » gardées par datacenter, l'active comprise ; les plus anciennes sont effacées.",
        SettingType.Integer, "5", Min: 1, Max: 50, Order: 110);

    public static readonly SettingDefinition EtaDefault = new(
        "interface.rapports.charge.duree-prevue", SettingGroups.Interface, "Charge : durée prévue du chargement",
        "Rapports › Charge et optimisation : durée annoncée par la barre de chargement tant que l'API n'a encore jamais construit ce rapport (ensuite, médiane des 5 dernières lectures).",
        SettingType.Integer, "15", Min: 1, Max: 600, Unit: "s", Order: 111);
}
