using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Client page "operator view": Semaphore templates of the big buttons (relaunch the application, relaunch the VPN), sequence "Restart /
///     stop / start all", quick access (Guacamole, RDP file, portal), units, availability per day.
/// </summary>
public static class ClientsOperatorSettings
{
    public static readonly SettingDefinition RelaunchTemplate = new(
        "clients.operateur.template-relance", SettingGroups.Clients, "Template Semaphore « Relancer l'application »",
        "Template qui relance les services de l'application d'un client (« Relancer l'application »). Vide : bouton masqué.",
        SettingType.Text, "", Max: 100, Order: 400);

    public static readonly SettingDefinition VpnRelaunchTemplate = new(
        "clients.operateur.template-vpn", SettingGroups.Clients, "Template Semaphore « Relancer le VPN »",
        "Template qui relance le VPN d'un client (bouton du carré VPN). Vide : bouton masqué.",
        SettingType.Text, "", Max: 100, Order: 405);

    public static readonly SettingDefinition StepTimeoutSeconds = new(
        "clients.operateur.attente-vm", SettingGroups.Clients, "Attente de chaque VM de « Tout redémarrer »",
        "Attente maximale de chaque VM pendant « Tout redémarrer », « Tout éteindre » ou « Tout démarrer ».",
        SettingType.Integer, "600", Min: 30, Max: 3600, Unit: "s", Order: 410);

    public static readonly SettingDefinition UnitsVariable = new(
        "clients.operateur.variable-unites", SettingGroups.Clients, "Variable des unités du client",
        "Variable Semaphore du client qui donne son nombre d'unités (carte « Le client »). Absente : « — ».",
        SettingType.Text, "units", Max: 60, Order: 420);

    public static readonly SettingDefinition AvailabilityDays = new(
        "clients.operateur.disponibilite-jours", SettingGroups.Clients, "Jours de disponibilité par service",
        "Jours de disponibilité des services montrés (onglet Contrôles).",
        SettingType.Integer, "30", Min: 7, Max: 90, Unit: "jours", Order: 425);

    public static readonly SettingDefinition AvailabilityGoodPercent = new(
        "clients.operateur.disponibilite-verte", SettingGroups.Clients, "Disponibilité d'un jour : vert",
        "Disponibilité d'un jour à partir de laquelle sa barre est verte.",
        SettingType.Decimal, "99.5", Min: 50, Max: 100, Unit: "%", Public: true, Order: 426);

    public static readonly SettingDefinition AvailabilityFairPercent = new(
        "clients.operateur.disponibilite-orange", SettingGroups.Clients, "Disponibilité d'un jour : orange",
        "Disponibilité à partir de laquelle la barre est orange, rouge en dessous (au plus le seuil vert).",
        SettingType.Decimal, "95", Min: 0, Max: 100, Unit: "%", Public: true, Order: 427);

    public static readonly SettingDefinition AvailabilityMonths = new(
        "clients.operateur.disponibilite-mois", SettingGroups.Clients, "Mois de disponibilité gardés",
        "Mois gardés de la disponibilité moyenne de chaque service (onglet Contrôles, une pastille par mois).",
        SettingType.Integer, "12", Min: 1, Max: 36, Unit: "mois", Order: 428);

    public static readonly SettingDefinition GuacamoleUrl = new(
        "clients.acces.guacamole-url", SettingGroups.Clients, "Adresse de Guacamole pour la fiche client",
        "Adresse de Guacamole (bouton « Guacamole » de la fiche client). Vide : bouton masqué.",
        SettingType.Text, "", Max: 300, Order: 430);

    public static readonly SettingDefinition GuacamoleLink = new(
        "clients.acces.guacamole-lien", SettingGroups.Clients, "Modèle du lien Guacamole d'une VM",
        "Lien Guacamole d'une VM : {base}, {vm}, {ip}, {client}.",
        SettingType.Text, "{base}/#/client/{vm}", Max: 300, Order: 432);

    public static readonly SettingDefinition RdpPort = new(
        "clients.acces.rdp-port", SettingGroups.Clients, "Port RDP des VM des clients",
        "Port écrit dans le fichier .rdp de la fiche client (adresse : première IP de la VM, par l'agent QEMU).",
        SettingType.Integer, "3389", Min: 1, Max: 65535, Order: 434);

    public static readonly SettingDefinition RdpUser = new(
        "clients.acces.rdp-utilisateur", SettingGroups.Clients, "Nom d'utilisateur du fichier RDP",
        "Utilisateur du fichier .rdp (« DOMAINE\\support », {client} = code). Vide : demandé à la connexion.",
        SettingType.Text, "", Max: 100, Order: 436);

    public static readonly SettingDefinition PortalLink = new(
        "clients.acces.portail-lien", SettingGroups.Clients, "Lien du client dans le portail",
        "Adresse de la fiche du client dans le portail ({client} = code). Vide : bouton masqué.",
        SettingType.Text, "", Max: 300, Order: 438);
}
