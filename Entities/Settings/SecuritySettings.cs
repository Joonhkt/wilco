using Entities.Models;

namespace Entities.Settings;

/// <summary>Security: arming of production datacenters, VM console, API rate limits.</summary>
public static class SecuritySettings
{
    /// <summary>
    ///     Application address: base of the links in mails, cards and tickets, and of the
    ///     return addresses of sign-ins (OpenID, Entra ID). Empty: the server's PUBLIC_URL variable. Changed through its window only
    ///     (armed, audited, No. 94·75), never through the generic line of Settings.
    /// </summary>
    public static readonly SettingDefinition PublicAddress = new(
        "securite.adresse-application", SettingGroups.Security, "Adresse de l'application",
        "Adresse HTTPS où l'équipe ouvre {app} (https://wilco.example.com) : liens des mails et adresses de retour des connexions ; vide : PUBLIC_URL du serveur.",
        SettingType.Text, "", Max: Services.PublicAddressRules.MaxLength, Order: 1);

    public static readonly SettingDefinition ArmingMinutes = new(
        "securite.armement.duree", SettingGroups.Security, "Durée de l'armement d'un datacenter de production",
        "Durée d'un armement, prolongée tant qu'une opération de la personne tourne.",
        SettingType.Integer, "30", Min: 1, Max: 480, Unit: "min", Public: true, Order: 10);

    // Public: the UI knows whether resuming a job interrupted by a restart still requires arming.
    public static readonly SettingDefinition JobArmingMaxHours = new(
        "securite.armement.job-duree-max", SettingGroups.Security, "Durée maximale de l'armement d'un job",
        "Une opération lancée armée finit sans réarmer, dans cette limite comptée depuis son lancement.",
        SettingType.Integer, "24", Min: 1, Max: 72, Unit: "h", Public: true, Order: 15);

    // Not public: the UI learns it from the requested code.
    public static readonly SettingDefinition ArmingCodeRequired = new(
        "securite.armement.code", SettingGroups.Security, "Code à recopier pour armer",
        "Code à 4 chiffres à recopier pour armer la production. Désactivé : un simple clic.",
        SettingType.Boolean, "true", Order: 20);

    public static readonly SettingDefinition ArmingCodeSeconds = new(
        "securite.armement.code-validite", SettingGroups.Security, "Validité du code d'armement",
        "Temps pour recopier le code ; au-delà, ou après trop d'erreurs, un nouveau code s'affiche.",
        SettingType.Integer, "120", Min: 30, Max: 900, Unit: "s", Order: 30);

    public static readonly SettingDefinition ArmingCodeAttempts = new(
        "securite.armement.code-essais", SettingGroups.Security, "Erreurs permises sur le code d'armement",
        "Codes faux acceptés avant qu'un nouveau code soit tiré.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Order: 35);

    public static readonly SettingDefinition ArmingCodeDayAttempts = new(
        "securite.armement.code-essais-jour", SettingGroups.Security, "Codes d'armement faux par clé et par jour",
        "Codes faux acceptés sur 24 h pour une même clé MCP, même si un bon code est saisi entre-temps ; au-delà, seul le lien de la demande arme.",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "essais", Order: 36);

    public static readonly SettingDefinition ConsoleMaxSessionMinutes = new(
        "securite.console.duree-max", SettingGroups.Security, "Durée maximale d'une console",
        "Une console de VM se ferme au bout de ce temps (la rouvrir suffit). Vaut pour les consoles ouvertes ensuite.",
        SettingType.Integer, "480", Min: 1, Max: 1440, Unit: "min", Order: 50);

    public static readonly SettingDefinition ConsoleRightsCheckSeconds = new(
        "securite.console.reverification", SettingGroups.Security, "Revérification des droits pendant une console",
        "Intervalle de revérification des droits pendant une console ; un retrait la ferme.",
        SettingType.Integer, "300", Min: 1, Max: 3600, Unit: "s", Order: 60);

    public static readonly SettingDefinition ConsoleTicketSeconds = new(
        "securite.console.validite-ouverture", SettingGroups.Security, "Validité d'une ouverture de console",
        "Temps laissé au navigateur pour se connecter à la console demandée (session à usage unique, personnelle).",
        SettingType.Integer, "60", Min: 10, Max: 300, Unit: "s", Order: 70);

    public static readonly SettingDefinition ConsolePasskeyMinutes = new(
        "securite.console.passkey-minutes", SettingGroups.Security, "Consoles et fichiers signés : durée",
        "Une signature permet de rouvrir le même écran, le même terminal ou les mêmes fichiers pendant ce temps ; ensuite, l'écran et le terminal se ferment.",
        SettingType.Integer, "60", Min: 1, Max: 480, Unit: "min", Order: 71);

    public static readonly SettingDefinition ConsoleSwitchSeconds = new(
        "securite.console.delai-bascule", SettingGroups.Security, "Délai avant de basculer de VNC à terminal",
        "Temps laissé à un mode de console pour montrer sa première image ou son premier octet ; au-delà, l'autre mode (VNC ou terminal) s'ouvre.",
        SettingType.Integer, "8", Min: 2, Max: 60, Unit: "s", Order: 72);

    public static readonly SettingDefinition ShellMessageKilobytes = new(
        "securite.shell.saisie", SettingGroups.Security, "Shell d'un nœud : taille d'une saisie",
        "Taille maximale d'un message du navigateur vers le shell d'un nœud (collage) ; au-delà, la session est fermée.",
        SettingType.Integer, "64", Min: 4, Max: 1024, Unit: "Ko", Order: 75);

    public static readonly SettingDefinition ShellIdleMinutes = new(
        "securite.shell.inactivite", SettingGroups.Security, "Shell d'un nœud : fermeture sans saisie",
        "Un shell ouvert par la clé de maintenance se ferme après ce temps sans aucune saisie.",
        SettingType.Integer, "30", Min: 1, Max: 1440, Unit: "min", Order: 76);

    public static readonly SettingDefinition ShellMaxPerUser = new(
        "securite.shell.simultanes", SettingGroups.Security, "Shell d'un nœud : sessions par personne",
        "Shells ouverts en même temps par la clé de maintenance, par personne ; au-delà, l'ouverture est refusée.",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "sessions", Order: 77);

    public static readonly SettingDefinition ShellPtyRetryMinutes = new(
        "securite.shell.pty-nouvel-essai", SettingGroups.Security, "Shell d'un nœud : nouvel essai sans login",
        "Après un pseudo-terminal refusé par un nœud (clé à recoller), le shell passe par l'invite de Proxmox pendant ce temps, puis réessaie la clé.",
        SettingType.Integer, "60", Min: 1, Max: 1440, Unit: "min", Order: 78);

    // Read at each recheck (Local mode): an open page follows a disabled account or a changed password.
    public static readonly SettingDefinition SessionRecheckSeconds = new(
        "securite.session.reverification", SettingGroups.Security, "Revérification des pages ouvertes",
        "Compte actif et mot de passe revérifiés pendant qu'une page est ouverte (mode Local) ; un retrait la ferme.",
        SettingType.Integer, "60", Min: 10, Max: 3600, Unit: "s", Public: true, Order: 80);

    // Read by the UI (Local mode), kept one minute: delay before rereading the roles kept in the session cookie.
    public static readonly SettingDefinition SessionRolesRefreshMinutes = new(
        "securite.session.relecture-roles", SettingGroups.Security, "Relecture des rôles d'un compte",
        "Rôles d'un compte local ou externe relus au plus tard après ce délai : un rôle donné ou retiré s'applique sans reconnexion.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Public: true, Order: 81);

    // Read by the UI (Local mode), kept one minute: also applies to sessions already open.
    public static readonly SettingDefinition SessionMaxDays = new(
        "securite.session.duree-max", SettingGroups.Security, "Durée maximale d'une session",
        "Comptée depuis la connexion, même si la session sert sans arrêt ; à l'échéance, il faut se reconnecter (mode Local).",
        SettingType.Integer, "7", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 85);

    // Break-glass account: shorter session, read by the UI like the maximum duration.
    public static readonly SettingDefinition BreakGlassSessionMinutes = new(
        "securite.session.duree-secours", SettingGroups.Security, "Durée d'une session de secours",
        "Comptée depuis la connexion d'un compte de secours, même si la session sert sans arrêt ; à l'échéance, il faut se reconnecter.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Public: true, Order: 85);

    // Anti-bruteforce of the local sign-in (and of the current password in My account): read at each attempt, kept one minute.
    public static readonly SettingDefinition LoginMaxFailures = new(
        "securite.connexion.echecs", SettingGroups.Security, "Échecs avant blocage",
        "Mots de passe faux permis pour un même compte avant de bloquer sa connexion locale.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "essais", Public: true, Order: 86);

    // Separate threshold for an IP address: behind a NAT or a proxy, several people share the address; 0: per account only.
    public static readonly SettingDefinition LoginIpMaxFailures = new(
        "securite.connexion.echecs-ip", SettingGroups.Security, "Échecs avant blocage d'une adresse",
        "Mots de passe faux permis depuis une même adresse, tous comptes confondus ; jamais moins que pour un compte ; 0 : pas de blocage d'adresse.",
        SettingType.Integer, "20", Min: 0, Max: 1000, Unit: "essais", Public: true, Order: 86);

    public static readonly SettingDefinition LoginLockMinutes = new(
        "securite.connexion.blocage", SettingGroups.Security, "Durée du blocage",
        "Connexion refusée pendant ce temps après trop d'échecs, même avec le bon mot de passe.",
        SettingType.Integer, "5", Min: 1, Max: 1440, Unit: "min", Public: true, Order: 87);

    public static readonly SettingDefinition PasswordChangeTicketSeconds = new(
        "securite.mot-de-passe.relecture", SettingGroups.Security, "Délai de reprise après un nouveau mot de passe",
        "Temps laissé à la page qui a changé le mot de passe pour garder sa session ; au-delà, reconnexion.",
        SettingType.Integer, "120", Min: 30, Max: 900, Unit: "s", Public: true, Order: 90);

    // Read when each person's limiter is created: a change applies at the next API restart.
    public static readonly SettingDefinition RateLimitStandard = new(
        "securite.debit.lectures", SettingGroups.Security, "Débit maximal : lectures",
        "Lectures acceptées par personne et par minute (au-delà : 429). Arrête une boucle ou un script.",
        SettingType.Integer, "3000", Min: 100, Max: 100000, Unit: "requêtes / min", RequiresRestart: true, Order: 200);

    public static readonly SettingDefinition RateLimitStrict = new(
        "securite.debit.modifications", SettingGroups.Security, "Débit maximal : modifications",
        "Modifications acceptées par personne et par minute.",
        SettingType.Integer, "300", Min: 10, Max: 10000, Unit: "requêtes / min", RequiresRestart: true, Order: 210);

    public static readonly SettingDefinition RateLimitBulk = new(
        "securite.debit.actions-groupees", SettingGroups.Security, "Débit maximal : actions groupées",
        "Actions groupées et lancements de maintenance acceptés par personne et par minute.",
        SettingType.Integer, "60", Min: 5, Max: 1000, Unit: "requêtes / min", RequiresRestart: true, Order: 220);

    // Read at API startup: the X-Forwarded-* headers filter is mounted once.
    public static readonly SettingDefinition TrustedProxies = new(
        "securite.proxys-de-confiance", SettingGroups.Security, "Proxys de confiance de l'API",
        "Adresses IP ou réseaux (10.20.0.0/16), séparés par des virgules, dont l'API croit l'adresse transmise (X-Forwarded-For) : c'est l'adresse inscrite dans l'audit et comparée aux « adresses permises » d'une clé API/MCP. Vide : le réseau interne de la stack et la boucle locale, pas les autres adresses privées. Rempli : cette liste seule.",
        SettingType.Text, "", Max: 1000, RequiresRestart: true, Order: 240);

    // UI without .env: read by the UI at its startup then read again every 30 s, without restarting.
    public static readonly SettingDefinition WebTrustedProxies = new(
        "securite.proxys-interface", SettingGroups.Security, "Proxys de confiance de l'interface",
        "Adresses IP ou réseaux (10.20.0.0/16), séparés par des virgules, du reverse proxy devant l'interface : seuls eux fixent l'adresse transmise (X-Forwarded-For) inscrite dans l'audit. Vide : la boucle locale seule. Vaut sans redémarrer.",
        SettingType.Text, "", Max: 1000, Order: 241);

    public const string HttpsWilco = "auto";
    public const string HttpsFile = "file";
    public const string HttpsProxy = "off";

    public static readonly SettingDefinition WebHttpsMode = new(
        "securite.https.mode", SettingGroups.Security, "HTTPS de l'interface",
        "Certificat de {app} (auto-signé, ou importé dans Administration › Certificats) ; ou un proxy TLS devant, qui reçoit le HTTPS et parle en HTTP à l'interface. Vaut sans redémarrer.",
        SettingType.Choice, HttpsWilco,
        Choices: [new SettingChoice(HttpsWilco, "Certificat de {app}"), new SettingChoice(HttpsFile, "Mon certificat"), new SettingChoice(HttpsProxy, "Un proxy TLS est devant")], Order: 242);

    public static readonly SettingDefinition WebCertificateNames = new(
        "securite.https.noms", SettingGroups.Security, "Noms du certificat de l'interface",
        "Noms DNS et adresses IP du serveur dans le certificat auto-signé, séparés par des virgules, en plus de l'hôte de l'adresse de l'application et de localhost. Changés : un nouveau certificat est servi aussitôt.",
        SettingType.Text, "", Max: 1000, Order: 243);

    // Read at each creation of an outgoing HTTP client (connectors, notifications, network appliances): applies immediately.
    public static readonly SettingDefinition OutboundResponseMaxMegabytes = new(
        "securite.sorties.reponse-max", SettingGroups.Security, "Taille maximale d'une réponse d'un service externe",
        "Réponse plus grosse refusée (connecteurs, Teams, Odoo, pare-feu, UniFi, reverse proxy) : protège la mémoire de l'API.",
        SettingType.Integer, "32", Min: 1, Max: 1024, Unit: "Mo", Order: 230);

    // Themes: a .zip added by an administrator is an untrusted input, read in memory.
    public static readonly SettingDefinition ThemeMaxMegabytes = new(
        "securite.themes.taille-max", SettingGroups.Security, "Taille maximale d'un thème ajouté",
        "Taille au plus du .zip d'un thème (Paramètres › Interface) et de chacun de ses fichiers : protège la mémoire de l'API.",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "Mo", Order: 231);
}
