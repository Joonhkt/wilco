using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Settings set by the first-installation assistant (address, HTTPS, UI proxies, remote connectors): everything is in the database,
///     nothing left in an environment file. Read by the UI (HTTPS, proxies) and the API (tunnel); changed later in Settings › Security.
/// </summary>
public static class InstallationSettings
{
    /// <summary>Values of <see cref="SecuritySettings.WebHttpsMode" />: those of <see cref="Services.TlsMode" />, written in lowercase.</summary>
    public const string HttpsAuto = SecuritySettings.HttpsWilco;

    public const string HttpsFile = SecuritySettings.HttpsFile;
    public const string HttpsOff = SecuritySettings.HttpsProxy;

    public static readonly SettingDefinition TunnelOpen = new(
        "securite.tunnel.ouvert", SettingGroups.Security, "Connecteurs d'autres sites : écoute ouverte",
        "Ouvre l'écoute (port 7424) où se branchent les connecteurs installés sur d'autres sites. Fermée : seuls les Proxmox joignables d'ici sont lus.",
        SettingType.Boolean, "false", RequiresRestart: true, Order: 330);

    public static readonly SettingDefinition TunnelAddress = new(
        "securite.tunnel.adresse", SettingGroups.Security, "Connecteurs d'autres sites : adresse du tunnel",
        "Adresse que les connecteurs distants joignent (wss://hôte:7424/tunnel) ; déduite de l'adresse de l'application.",
        SettingType.Text, "", Max: 300, RequiresRestart: true, Order: 340);

    // Public: the dashboard knows whether it shows the card (Public = readable without the settings right).
    public static readonly SettingDefinition GettingStartedClosed = new(
        "interface.pour-commencer.ferme", SettingGroups.Interface, "Carte « Pour commencer » fermée",
        "Cachée du tableau de bord quand elle est cochée ; décochez pour la revoir.",
        SettingType.Boolean, "false", Public: true, Order: 900);
}
