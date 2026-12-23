using Entities.Models;

namespace Entities.Settings;

/// <summary>Read-ahead of the next click and measurement of request durations.</summary>
public static class PerformanceSettings
{
    public static readonly SettingDefinition PrefetchWindowSeconds = new(
        "proxmox.avance.fenetre", SettingGroups.Proxmox, "Lecture d'avance gardée",
        "Ce qu'une page lit d'avance pour le clic suivant (fiche d'une VM, d'un datacenter, d'un nœud) sert pendant ce délai, une seule fois ; toute modification l'oublie. 0 : rien n'est lu d'avance.",
        SettingType.Integer, "30", Min: 0, Max: 300, Unit: "s", Public: true, Order: 76);

    public static readonly SettingDefinition PrefetchPerDatacenter = new(
        "proxmox.avance.paralleles", SettingGroups.Proxmox, "Lectures d'avance à la fois par datacenter",
        "Nombre de fiches lues d'avance en même temps sur un même datacenter.",
        SettingType.Integer, "2", Min: 1, Max: 10, Order: 77);

    public static readonly SettingDefinition PrefetchMaxItems = new(
        "proxmox.avance.elements", SettingGroups.Proxmox, "Fiches lues d'avance par page",
        "Nombre maximal de VM, de datacenters ou de nœuds visibles lus d'avance pour une page.",
        SettingType.Integer, "20", Min: 1, Max: 100, Public: true, Order: 78);

    public static readonly SettingDefinition PrefetchPerCircuit = new(
        "proxmox.avance.par-onglet", SettingGroups.Proxmox, "Lectures d'avance à la fois par onglet",
        "Demandes de lecture d'avance envoyées en même temps par un onglet ouvert.",
        SettingType.Integer, "2", Min: 1, Max: 10, Public: true, Order: 79);

    public static readonly SettingDefinition RequestTimingLog = new(
        "observabilite.durees.journal", SettingGroups.Observabilite, "Durée de chaque requête au journal",
        "Une ligne par requête de l'API (route, statut, durée, appels à Proxmox et leur durée), sans nom de VM ni secret, et une synthèse par route.",
        SettingType.Boolean, "true", Order: 500);

    public static readonly SettingDefinition RequestTimingSummaryMinutes = new(
        "observabilite.durees.synthese", SettingGroups.Observabilite, "Synthèse des durées",
        "Intervalle de la synthèse des durées par route (médiane et 95e centile) écrite au journal.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Order: 501);

    public static readonly SettingDefinition SlowReadMilliseconds = new(
        "observabilite.durees.lente", SettingGroups.Observabilite, "Lecture lente au journal",
        "Une lecture de l'API (GET) plus longue que ce délai écrit une ligne d'avertissement (route, durée, appels à Proxmox), même sans la durée de chaque requête : la partie de page qui fait attendre. 0 : aucune.",
        SettingType.Integer, "500", Min: 0, Max: 60000, Unit: "ms", Order: 502);

    public static readonly SettingDefinition PauseSampleSeconds = new(
        "observabilite.pauses.intervalle", SettingGroups.Observabilite, "Guet des pauses de l'API",
        "Intervalle du guet qui mesure le retard d'une minuterie de l'API (ramasse-miettes, fils occupés) ; 0 : arrêté.",
        SettingType.Integer, "1", Min: 0, Max: 60, Unit: "s", Order: 503);

    public static readonly SettingDefinition PauseThresholdMilliseconds = new(
        "observabilite.pauses.seuil", SettingGroups.Observabilite, "Pause de l'API au journal",
        "Un retard du guet plus long que ce délai écrit une ligne d'avertissement : pauses du ramasse-miettes, taille du tas, fils et travail en attente.",
        SettingType.Integer, "500", Min: 50, Max: 60000, Unit: "ms", Order: 504);
}
