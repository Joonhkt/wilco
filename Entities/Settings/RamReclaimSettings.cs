using Entities.Models;

namespace Entities.Settings;

/// <summary>"Free host RAM" (Tools › Bulk VMs): cache emptied in the VM, balloon inflated then returned.</summary>
public static class RamReclaimSettings
{
    public static readonly SettingDefinition Parallelism = new(
        "outils.ram.paralleles", SettingGroups.Operations, "Libérer la RAM : VM à la fois par nœud",
        "VM d'un même nœud dont le ballon est gonflé en même temps dans un lancement de l'outil.",
        SettingType.Integer, "2", Min: 1, Max: 8, Unit: "VM", Order: 310);

    public static readonly SettingDefinition CacheLevel = new(
        "outils.ram.vidage", SettingGroups.Operations, "Libérer la RAM : niveau du vidage du cache",
        "Valeur écrite dans /proc/sys/vm/drop_caches d'une VM Linux : 1 le cache de fichiers seul, 3 aussi les métadonnées (plus lent à reconstruire).",
        SettingType.Integer, "1", Min: 1, Max: 3, Order: 311);

    public static readonly SettingDefinition MarginPercent = new(
        "outils.ram.marge", SettingGroups.Operations, "Libérer la RAM : marge gardée dans la VM",
        "Part de la RAM utilisée dans la VM ajoutée à la cible du ballon (doublée pour Windows).",
        SettingType.Integer, "10", Min: 0, Max: 50, Unit: "%", Order: 312);

    public static readonly SettingDefinition MarginMinMb = new(
        "outils.ram.marge-min", SettingGroups.Operations, "Libérer la RAM : marge minimale",
        "Marge gardée au moins dans chaque VM, quelle que soit sa taille.",
        SettingType.Integer, "512", Min: 128, Max: 8192, Unit: "Mo", Order: 313);

    public static readonly SettingDefinition WaitSeconds = new(
        "outils.ram.attente", SettingGroups.Operations, "Libérer la RAM : attente du ballon",
        "Temps laissé au ballon pour atteindre sa cible avant d'être rendu ; sans mouvement dans ce délai, la VM est en échec et son ballon rendu.",
        SettingType.Integer, "60", Min: 10, Max: 600, Unit: "s", Order: 314);

    public static readonly SettingDefinition VmThresholdGb = new(
        "outils.ram.seuil-vm", SettingGroups.Operations, "Libérer la RAM : seuil par VM proposé",
        "VM cochées d'office dans l'analyse : celles qui ont au moins ce volume récupérable (réglable dans la fenêtre).",
        SettingType.Integer, "2", Min: 0, Max: 64, Unit: "Go", Order: 315);

    public static readonly SettingDefinition NodeThresholdGb = new(
        "outils.ram.seuil-noeud", SettingGroups.Operations, "Libérer la RAM : seuil du bouton du nœud",
        "La tuile RAM de la page d'un nœud porte « Libérer » au-dessus de ce volume récupérable.",
        SettingType.Integer, "10", Min: 1, Max: 1024, Unit: "Go", Order: 316);

    public static readonly SettingDefinition DonePercent = new(
        "outils.ram.part-faite", SettingGroups.Operations, "Libérer la RAM : part du prévu pour « faite »",
        "Une VM qui rend moins que cette part du volume prévu est dite partielle, avec « Réessayer ».",
        SettingType.Integer, "80", Min: 10, Max: 100, Unit: "%", Order: 317);

    public static readonly SettingDefinition DriverSilentSeconds = new(
        "outils.ram.pilote-muet", SettingGroups.Operations, "Libérer la RAM : pilote du ballon muet",
        "Une VM dont le pilote du ballon n'a pas envoyé ses mesures depuis ce délai est ignorée à l'analyse (pilote absent ou muet).",
        SettingType.Integer, "60", Min: 10, Max: 3600, Unit: "s", Order: 318);

    public static readonly SettingDefinition AgentTries = new(
        "outils.ram.agent-essais", SettingGroups.Operations, "Libérer la RAM : essais de l'agent au lancement",
        "Fois où l'agent QEMU d'une VM est interrogé au lancement avant de la dire « agent absent ou muet » (un agent Windows lent répond souvent au 2e essai).",
        SettingType.Integer, "3", Min: 1, Max: 10, Order: 318);

    public static readonly SettingDefinition AgentPauseSeconds = new(
        "outils.ram.agent-pause", SettingGroups.Operations, "Libérer la RAM : pause entre deux essais de l'agent",
        "Temps laissé entre deux interrogations de l'agent QEMU au lancement.",
        SettingType.Integer, "3", Min: 1, Max: 30, Unit: "s", Order: 319);

    public static readonly SettingDefinition NodeMeasureSeconds = new(
        "outils.ram.mesure-noeud", SettingGroups.Operations, "Libérer la RAM : attente de la mesure du nœud",
        "Après le lancement, la RAM utilisée du nœud est relue jusqu'à ce qu'elle bouge, au plus ce délai ; « mesure en cours » s'affiche jusque-là.",
        SettingType.Integer, "60", Min: 5, Max: 600, Unit: "s", Order: 320);

    // 60 s cache of VM data.
    public static readonly SettingDefinition FactsKeepSeconds = new(
        "outils.ram.faits-gardes", SettingGroups.Operations, "Libérer la RAM : données des VM gardées",
        "Temps pendant lequel l'analyse reprend les données lues d'une VM (configuration, ballon, agent) ; passé ce délai, la dernière analyse s'affiche aussitôt puis se relit ; le lancement relit toujours. 0 : relire à chaque ouverture.",
        SettingType.Integer, "60", Min: 0, Max: 600, Unit: "s", Order: 321);
    public static readonly SettingDefinition NodeSummaryCacheSeconds = new(
        "outils.ram.resume-noeud", SettingGroups.Operations, "Libérer la RAM : relecture du récupérable d'un nœud",
        "Le récupérable affiché sur la tuile RAM d'un nœud (une lecture par VM) est servi aussitôt, puis relu en fond passé ce délai ; 0 : relu à chaque affichage.",
        SettingType.Integer, "120", Min: 0, Max: 900, Unit: "s", Order: 322);

    // Reads of the analysis (config, status, agent: 3 calls per VM, no bulk call returns the balloon) done several VMs at a time.
    public static readonly SettingDefinition ReadParallelism = new(
        "outils.ram.lectures-paralleles", SettingGroups.Operations, "Libérer la RAM : lectures de l'analyse en parallèle",
        "VM lues en même temps par l'analyse (configuration, ballon, agent) ; plus haut, l'ouverture est plus rapide mais charge davantage le nœud.",
        SettingType.Integer, "16", Min: 1, Max: 32, Unit: "VM", Order: 323);
}
