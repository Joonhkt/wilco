using System.Globalization;

namespace Wilco.Portail;

/// <summary>
///     Settings of the portal screens, read from the configuration ("Portail" section): the portal has no settings database, every
///     threshold or delay is here, never hard-coded in a page.
/// </summary>
public sealed record ReglagesPortail(
    int PortEcrans,
    int SeuilAlertePourcent,
    int DonneesAnciennesSecondes,
    int SessionMinutes,
    string DossierSession,
    string ModeIdentite,
    string? ContactSupport,
    bool DemoAutorisee = false,
    int ValiditeDemandeMinutes = 10,
    int ConservationJours = 30,
    int RemplacementSecondes = 5,
    int KeepAliveSecondes = 20,
    int KeepAliveTimeoutSecondes = 60,
    string Fuseau = "Europe/Paris",
    int SessionMaxMinutes = 480,
    string ProxysDeConfiance = "",
    int ValiditeRestaurationMinutes = 360,
    int PagesParMinute = 120)
{
    public const string ModeDemo = "demo";

    /// <summary>Client directory only (Entra External ID): never the demo, even if allowed.</summary>
    public const string ModeAnnuaire = "externalid";

    /// <summary>Validity duration of a request, like the core setting "Validity of a portal request" (10 min by default).</summary>
    public TimeSpan ValiditeDemande => TimeSpan.FromMinutes(ValiditeDemandeMinutes);

    /// <summary>In-place restore: outcome awaited from the time it was sent before "too old" (6 h by default, never less than the validity).</summary>
    public TimeSpan ValiditeRestauration => TimeSpan.FromMinutes(Math.Max(ValiditeRestaurationMinutes, ValiditeDemandeMinutes));

    /// <summary>How long a finished request is kept before being purged from the portal database.</summary>
    public TimeSpan Conservation => TimeSpan.FromDays(ConservationJours);

    public static ReglagesPortail Lire(IConfiguration config) => new(
        Entier(config["Ecrans:Port"], 8443, 1, 65535),
        Entier(config["Ecrans:SeuilAlerte"], 90, 1, 100),
        Entier(config["Ecrans:DonneesAnciennesSecondes"], 30, 1, 86400),
        Entier(config["Session:Minutes"], 60, 1, 1440),
        config["Session:Dossier"] ?? "/data/session",
        (config["Identite:Mode"] ?? ModeDemo).Trim().ToLowerInvariant(),
        string.IsNullOrWhiteSpace(config["Ecrans:ContactSupport"]) ? null : config["Ecrans:ContactSupport"]!.Trim(),
        string.Equals(config["Identite:DemoAutorisee"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
        Entier(config["Sync:ValiditeDemandeMinutes"], 10, 1, 1440),
        Entier(config["Sync:ConservationJours"], 30, 1, 3650),
        Entier(config["Sync:RemplacementSecondes"], 5, 1, 300),
        Entier(config["Sync:KeepAliveSecondes"], 20, 1, 3600),
        Entier(config["Sync:KeepAliveTimeoutSecondes"], 60, 1, 3600),
        string.IsNullOrWhiteSpace(config["Ecrans:Fuseau"]) ? "Europe/Paris" : config["Ecrans:Fuseau"]!.Trim(),
        // Absolute lifetime of a session (without sliding), at least the sliding lifetime.
        Math.Max(Entier(config["Session:MaxMinutes"], 480, 1, 1440), Entier(config["Session:Minutes"], 60, 1, 1440)),
        // Trusted proxies (reverse proxy in front of the screens): only they set the address counted by the login limit.
        (config["ProxysDeConfiance"] ?? "").Trim(),
        Entier(config["Sync:ValiditeRestaurationMinutes"], 360, 10, 2880),
        // Pages of a logged-in person per minute (home, server page, restore, logout): one session does not slow down the others.
        Entier(config["Ecrans:PagesParMinute"], 120, 10, 6000));

    private static int Entier(string? texte, int defaut, int min, int max) =>
        int.TryParse(texte, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : defaut;
}
