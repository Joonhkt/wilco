namespace Wilco.Api.Configuration;

/// <summary>
///     API settings ("Wilco" section).
/// </summary>
public sealed class WilcoOptions
{
    public const string SectionName = "Wilco";

    /// <summary>Data folder of the API (Docker volume in production).</summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>
    ///     Folder where theme .zip files are dropped, read when the API starts and on "Reread the folder". Empty: "themes" in the
    ///     data folder (<c>/app/data/themes</c>, in the API volume).
    /// </summary>
    public string? ThemesDirectory { get; set; }

    /// <summary>
    ///     Folder of the theme .zip files shipped with the application (copied next to the API at build), updated at startup. Empty: "shipped-themes"
    ///     next to the API.
    /// </summary>
    public string? ShippedThemesDirectory { get; set; }

    // Delays, thresholds and limits are settings in the database (Entities.Settings, Settings page): the configuration only keeps
    // the bootstrapping.

    /// <summary>Datacenters registered at the first startup of a demo (empty database). Empty in production.</summary>
    public List<Services.DemoDatacenterOptions> DemoDatacenters { get; set; } = [];

    /// <summary>Demo package, present only in the demo image: "Load the demo data" on an empty database.</summary>
    public string DemoPackagePath { get; set; } = Path.Combine("demo", Entities.Services.ConfigurationDemo.FileName);

    /// <summary>Demo: common password of the fictitious people (empty: accounts without a password). Never in production.</summary>
    public string? DemoPassword { get; set; }

    /// <summary>PBS servers registered at the first startup of a demo (empty database). Empty in production.</summary>
    public List<Services.DemoDatacenterOptions> DemoPbsServers { get; set; } = [];

    /// <summary>
    ///     Demo: commands of the maintenance SSH key played by the fake Proxmox (POST nodes/{noeud}/fake-ssh), without an SSH connection.
    ///     Never in production.
    /// </summary>
    public bool SimulatedNodeShell { get; set; }

    /// <summary>
    ///     Server scripts updated at startup (<c>WILCO_SCRIPTS_AUTO</c> of the docker compose, false by default): once after
    ///     startup, each node or PBS with a script older than wilco is updated through the key, without arming (<see cref="Services.ScriptsAutoService" />).
    /// </summary>
    public bool ScriptsAuto { get; set; }

    /// <summary>
    ///     Demo and tests: Docker hosts played in memory (stacks, containers, logs, terminal), without an SSH connection; two VMs where Docker was
    ///     seen are connected when the demo starts. Never in production.
    /// </summary>
    public bool SimulatedDocker { get; set; }

    /// <summary>
    ///     Folder of the zone secrets vault (<see cref="Wilco.Connecteur.Coffre.CoffreFichier" />): volume of the connector
    ///     (<c>/app/connecteur</c> in Docker). Empty: "coffre" in the data folder (dev machine, tests).
    /// </summary>
    public string? VaultDirectory { get; set; }

    /// <summary>Connector image quoted in the <c>enroler</c> command of the "Add a production" wizard (empty: <c>wilco-connecteur:&lt;version&gt;</c>).</summary>
    public string? ConnecteurImage { get; set; }

    /// <summary>
    ///     Rollback to a version from before the vault: at startup, the tokens of the vault are copied back (encrypted with the master
    ///     key) into the database, and each save also writes them there. The vault is not emptied. False in normal times.
    /// </summary>
    public bool VaultBackToDatabase { get; set; }

    /// <summary>
    ///     Identifier of the place of the host that runs wilco, as a module declares it: always a production. Empty: not known, every place of a module is
    ///     then a production.
    /// </summary>
    public string? HostPlace { get; set; }

    /// <summary>
    ///     Opens the linked modules (<see cref="Entities.Services.OpenModules" />). False by default: their routes answer 404, their port does not listen,
    ///     <see cref="FirstLinks" /> is not read and the tunnel refuses them.
    /// </summary>
    public bool ModulesOpen { get; set; }

    /// <summary>Folder with <c>docker</c>, <c>proxmox</c> and <c>pbs</c>, for the first link of the modules installed with wilco. Empty: nothing is read.</summary>
    public string? FirstLinks { get; set; }

    /// <summary>
    ///     Address of the tunnel for these modules, e.g. <c>wss://api:7425/tunnel</c>: they are on a network of the core. Its name goes into the core
    ///     certificate, and its port listens even when that of the productions is closed.
    /// </summary>
    public string? FirstLinksTunnel { get; set; }

    /// <summary>Folder of the vault retained (<see cref="VaultDirectory" />, otherwise "coffre" in the data folder).</summary>
    public string VaultPath => Path.GetFullPath(string.IsNullOrWhiteSpace(VaultDirectory) ? Path.Combine(DataDirectory, "coffre") : VaultDirectory);
}

/// <summary>Authentication mode ("Authentication" section).</summary>
public sealed class AuthenticationModeOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    ///     Empty (default): local accounts, directory and OpenID providers set up in Settings › Security (token signed by
    ///     <see cref="LocalSigningKey" />); "Dev": fixed user, demo image and dev machine only
    ///     (<see cref="Entities.Services.AuthModeRules" />).
    /// </summary>
    public string Mode { get; set; } = "";

    /// <summary>Utilisateur simule en mode Dev.</summary>
    public string DevUser { get; set; } = "dev@local";

    /// <summary>Displayed name of the simulated user in Dev mode (empty: their identifier).</summary>
    public string DevName { get; set; } = "";

    /// <summary>Roles of the simulated user, comma-separated.</summary>
    public string DevRoles { get; set; } = "DevOps";

    /// <summary>
    ///     Entra ID groups (identifiers, comma-separated) of the simulated user in Dev mode: those of the Permissions page that are
    ///     linked to them give the user their roles.
    /// </summary>
    public string DevGroups { get; set; } = "";

    /// <summary>Allow Dev mode outside the Development environment (isolated demo only).</summary>
    public bool AllowDevModeOutsideDevelopment { get; set; }

    /// <summary>Local mode: key shared with the interface (base64, 32 bytes minimum), which signs the call tokens.</summary>
    public string? LocalSigningKey { get; set; }

    /// <summary>
    ///     Identifiers refused for an account of the Permissions page, comma-separated: those of the configuration accounts
    ///     (Authentication:LocalUsers of the interface, which take precedence at sign-in). Fed by LOCAL_ADMIN_USER in the compose file.
    /// </summary>
    public string ReservedLogins { get; set; } = Entities.Services.AccountRules.DefaultReservedLogins;

    public bool IsDev => Entities.Services.AuthModeRules.IsDev(Mode);

    /// <summary>Local accounts, directory and providers: any mode except Dev.</summary>
    public bool IsLocal => !IsDev;
}
