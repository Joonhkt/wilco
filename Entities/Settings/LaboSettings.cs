using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Lab: technical delays (first boot of clones, QEMU agent, scheduler), default quota of a lab role without a configured
///     quota, and mapping of a person to their Guacamole account (RDP in the browser). The functional rules (capacity
///     safeguards, lifetime, extensions, VLAN, quotas set per role, RDP in the browser and its Guacamole group) are set
///     in the Lab settings page.
/// </summary>
public static class LaboSettings
{
    public static readonly SettingDefinition AgentWaitMinutes = new(
        "labo.creation.attente-agent", SettingGroups.Labo, "Attente de l'agent QEMU au premier démarrage",
        "Attente de l'agent QEMU de chaque VM créée (premier démarrage) avant l'état propre. 0 : pas d'attente.",
        SettingType.Integer, "15", Min: 0, Max: 120, Unit: "min", Order: 10);

    public static readonly SettingDefinition AgentPollSeconds = new(
        "labo.creation.sondage-agent", SettingGroups.Labo, "Intervalle des appels à l'agent QEMU",
        "Temps entre deux « agent ping » pendant l'attente du premier démarrage.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", Order: 20);

    public static readonly SettingDefinition StabilizationSeconds = new(
        "labo.creation.stabilisation", SettingGroups.Labo, "Stabilisation avant l'état propre",
        "Temps laissé à Windows pour finir de démarrer avant l'état propre.",
        SettingType.Integer, "120", Min: 0, Max: 1800, Unit: "s", Order: 30);

    public static readonly SettingDefinition VmIdAttempts = new(
        "labo.creation.essais-vmid", SettingGroups.Labo, "Essais de numéro de VM au clonage",
        "Essais au plus si le numéro de VM proposé est pris entre-temps.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Order: 40);

    public static readonly SettingDefinition AddressSeconds = new(
        "labo.adresses.delai", SettingGroups.Labo, "Délai de lecture de l'adresse IP d'une VM",
        "Temps laissé à l'agent QEMU pour donner l'IP d'une VM du labo.",
        SettingType.Integer, "3", Min: 1, Max: 30, Unit: "s", Order: 50);

    // Without this cache, the home page and the page of an environment would reread the agent of each powered-on VM at each opening.
    public static readonly SettingDefinition AddressKeepSeconds = new(
        "labo.adresses.gardees", SettingGroups.Labo, "Adresses IP des VM gardées",
        "Temps pendant lequel l'accueil du labo et la page d'un environnement reprennent l'adresse IP lue d'une VM. 0 : relire à chaque ouverture.",
        SettingType.Integer, "30", Min: 0, Max: 300, Unit: "s", Order: 51);

    public static readonly SettingDefinition AddressParallel = new(
        "labo.adresses.paralleles", SettingGroups.Labo, "Adresses IP lues en même temps",
        "VM dont l'agent QEMU est interrogé en même temps pour son adresse IP.",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "VM", Order: 52);

    public static readonly SettingDefinition AddressMissSeconds = new(
        "labo.adresses.echec", SettingGroups.Labo, "Agent muet : pause avant de relire",
        "Temps pendant lequel l'accueil du labo et la page d'un environnement ne relisent pas l'agent QEMU d'une VM qui vient de rester muette (VM qui démarre). 0 : relire à chaque ouverture.",
        SettingType.Integer, "15", Min: 0, Max: 300, Unit: "s", Order: 53);

    public static readonly SettingDefinition SchedulerSeconds = new(
        "labo.planificateur.intervalle", SettingGroups.Labo, "Intervalle du planificateur du labo",
        "Intervalle du planificateur du labo (extinctions, expirations, rappels).",
        SettingType.Integer, "60", Min: 15, Max: 900, Unit: "s", Order: 60);

    public static readonly SettingDefinition DeletionRetryHours = new(
        "labo.suppression.nouvel-essai", SettingGroups.Labo, "Nouvel essai d'une suppression planifiée en échec",
        "Délai avant que le planificateur retente la suppression d'un environnement échu dont la suppression a échoué.",
        SettingType.Integer, "6", Min: 1, Max: 168, Unit: "h", Order: 65);

    public static readonly SettingDefinition DecidedRequests = new(
        "labo.demandes.historique", SettingGroups.Labo, "Demandes de prolongation traitées affichées",
        "Demandes traitées montrées dans l'historique des prolongations.",
        SettingType.Integer, "100", Min: 10, Max: 1000, Unit: "demandes", Order: 70);

    public static readonly SettingDefinition MaxPersonalSnapshots = new(
        "labo.snapshots.perso-max", SettingGroups.Labo, "Snapshots perso par environnement",
        "Snapshots perso au plus par environnement, en plus de l'état propre.",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "snapshots", Public: true, Order: 80);

    public static readonly SettingDefinition MaxPersonalKeys = new(
        "labo.cles.perso-max", SettingGroups.Labo, "Clés SSH personnelles par personne",
        "Clés SSH personnelles au plus par personne ; au-delà, l'ajout est refusé (elles partent toutes dans chaque VM Linux créée).",
        SettingType.Integer, "20", Min: 1, Max: 100, Unit: "clés", Order: 85);

    public static readonly SettingDefinition ReminderRetryMinutes = new(
        "labo.rappels.nouvel-essai", SettingGroups.Labo, "Nouvel essai d'un rappel non remis",
        "Délai avant de retenter un rappel d'expiration non remis.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 90);

    // Quota of a role that grants "Use the Lab" without a quota set in the Lab settings (custom role, "Grant
    // extensions"…). Bounds = those of a configured quota (LaboValidator.Quota). Public: the quotas page shows them and goes back to them.
    public static readonly SettingDefinition DefaultQuotaEnvironments = new(
        "labo.quota-defaut.environnements", SettingGroups.Labo, "Quota par défaut d'un rôle sans quota réglé",
        "Environnements permis par rôle sans quota réglé (un quota réglé l'emporte). 0 : aucun.",
        SettingType.Integer, "2", Min: 0, Max: 20, Unit: "environnements", Public: true, Order: 100);

    public static readonly SettingDefinition DefaultQuotaMemoryGb = new(
        "labo.quota-defaut.ram", SettingGroups.Labo, "Quota par défaut d'un rôle sans quota réglé : RAM",
        "RAM réservée au plus (toutes les VM, allumées ou non) pour un rôle du labo sans quota réglé.",
        SettingType.Integer, "16", Min: 0, Max: 512, Unit: "Go", Public: true, Order: 110);

    public static readonly SettingDefinition DefaultQuotaDays = new(
        "labo.quota-defaut.duree", SettingGroups.Labo, "Quota par défaut d'un rôle sans quota réglé : durée",
        "Durée maximale d'un environnement pour un rôle sans quota réglé.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 120);

    // Sizes of a single VM ("New environment"): vCPU and RAM of S, M and L, instead of those of the template.
    public static readonly SettingDefinition SmallCores = new(
        "labo.taille.s.vcpu", SettingGroups.Labo, "Taille S : vCPU", "vCPU d'une VM seule de taille S.",
        SettingType.Integer, "2", Min: 1, Max: 64, Unit: "vCPU", Public: true, Order: 140);

    public static readonly SettingDefinition SmallMemoryGb = new(
        "labo.taille.s.ram", SettingGroups.Labo, "Taille S : RAM", "RAM d'une VM seule de taille S.",
        SettingType.Integer, "2", Min: 1, Max: 512, Unit: "Go", Public: true, Order: 145);

    public static readonly SettingDefinition MediumCores = new(
        "labo.taille.m.vcpu", SettingGroups.Labo, "Taille M : vCPU", "vCPU d'une VM seule de taille M.",
        SettingType.Integer, "2", Min: 1, Max: 64, Unit: "vCPU", Public: true, Order: 150);

    public static readonly SettingDefinition MediumMemoryGb = new(
        "labo.taille.m.ram", SettingGroups.Labo, "Taille M : RAM", "RAM d'une VM seule de taille M.",
        SettingType.Integer, "4", Min: 1, Max: 512, Unit: "Go", Public: true, Order: 155);

    public static readonly SettingDefinition LargeCores = new(
        "labo.taille.l.vcpu", SettingGroups.Labo, "Taille L : vCPU", "vCPU d'une VM seule de taille L.",
        SettingType.Integer, "4", Min: 1, Max: 64, Unit: "vCPU", Public: true, Order: 160);

    public static readonly SettingDefinition LargeMemoryGb = new(
        "labo.taille.l.ram", SettingGroups.Labo, "Taille L : RAM", "RAM d'une VM seule de taille L.",
        SettingType.Integer, "8", Min: 1, Max: 512, Unit: "Go", Public: true, Order: 165);

    /// <summary>Guacamole account of a person: their e-mail address.</summary>
    public const string GuacamoleAccountEmail = "email";

    /// <summary>Guacamole account of a person: their username (local account) or the part of their address before "@".</summary>
    public const string GuacamoleAccountLogin = "identifiant";

    // Default "e-mail": Guacamole plugged into Entra ID (OpenID Connect extension) names its accounts by the "email" claim
    // (openid-username-claim-type, default value), the address the application reads in the person's identity. "Username"
    // targets a Guacamole backed by an AD / LDAP directory (sAMAccountName). Public: the lab settings page shows the rule in use.
    public static readonly SettingDefinition GuacamoleAccount = new(
        "labo.guacamole.compte", SettingGroups.Labo, "Compte Guacamole d'une personne",
        "Compte Guacamole qui reçoit la connexion d'une VM du labo : adresse e-mail ou identifiant (avant « @ »).",
        SettingType.Choice, GuacamoleAccountEmail,
        Choices: [new SettingChoice(GuacamoleAccountEmail, "Adresse e-mail"), new SettingChoice(GuacamoleAccountLogin, "Identifiant")], Public: true,
        Order: 130);

    // Adjustable color threshold: 85% by default, nothing changes on screen.
    public static readonly SettingDefinition GaugeWarningPercent = new(
        "labo.jauges.orange", SettingGroups.Labo, "Jauges du Labo en orange",
        "Part du plafond (RAM du cluster, d'un nœud, du labo) à partir de laquelle une jauge du Labo passe en orange ; au-delà du plafond, elle est rouge.",
        SettingType.Integer, "85", Min: 1, Max: 100, Unit: "%", Public: true, Order: 170);

    // Fixed IP and VLAN of the profile: neutral by default (DHCP, VLAN of the Lab settings).
    public static readonly SettingDefinition FixedIp = new(
        "labo.reseau.ip-fixe", SettingGroups.Labo, "Labo : IP fixe des VM",
        "Chaque VM d'un environnement reçoit une IP fixe (cloud-init), prise parmi les libres de la plage « IP des VM » de Nouvelle VM, sur le VNet du VLAN de la personne. Désactivé : DHCP.",
        SettingType.Boolean, "false", Public: true, Order: 175);

    public static readonly SettingDefinition ProfileVlans = new(
        "labo.reseau.vlan-profils", SettingGroups.Labo, "Labo : VLAN selon le profil",
        "VLAN des VM d'un environnement selon le rôle de la personne : « Rôle : VLAN », séparés par « ; » (« OperateurInfra : 120 ; SupportClient : 130 »). Le premier rôle de la liste que la personne a s'applique ; un VLAN par environnement l'emporte. Vide : VLAN des Réglages du labo.",
        SettingType.Text, "", Max: 500, Order: 176);

    public static readonly SettingDefinition AdminExtensionUncapped = new(
        "labo.prolongation.admin-sans-plafond", SettingGroups.Labo, "Labo : prolongation d'un admin sans plafond de durée",
        "Activé : un administrateur prolonge un environnement au-delà de la durée maximale du profil de son propriétaire. Désactivé : le plafond du profil vaut pour lui aussi.",
        SettingType.Boolean, "false", Order: 177);

    // The same person cannot request then grant their own extension, unless an administrator allows it here.
    public static readonly SettingDefinition SelfGrantExtension = new(
        "labo.prolongation.accord-par-soi", SettingGroups.Labo, "Labo : accorder sa propre demande de prolongation",
        "Activé : la personne qui a demandé une prolongation peut l'accorder elle-même (si elle a la fonction « Accorder les prolongations »). Désactivé : un autre administrateur doit la décider.",
        SettingType.Boolean, "false", Order: 178);
}
