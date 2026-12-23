using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>Where the option of a tool applies: when computing the preview, or at execution.</summary>
public enum ToolOptionScope
{
    None,
    Preview,
    Apply
}

/// <summary>Group of a tool on the Tools page.</summary>
public enum ToolGroup
{
    /// <summary>Tools of a node: maintenance, adding, evacuation, reintegration, rebalancing, and the Ceph tile.</summary>
    Nodes,

    /// <summary>Operations on several VMs at once.</summary>
    Vms
}

/// <summary>Checkbox of a tool, in the "Options" step of its wizard.</summary>
/// <param name="Id">Identifier (see <see cref="ToolOptionIds" />): what the box fills in the request to the API.</param>
/// <param name="Label">Label of the box.</param>
/// <param name="Scope">When it counts: the preview is recomputed when it changes (Preview), or only at launch (Apply).</param>
/// <param name="Default">Initial value (HA maintenance has its own, depending on the node: see <c>ToolHaMaintenance.Offer</c>).</param>
/// <param name="Short">Short name in the summary of the collapsed step, the label otherwise.</param>
/// <param name="OffLabel">
///     Exclusive choice as two radio buttons (like the timeline of the maintenance wizard) rather than a box: label of the "no" button, that
///     of the "yes" button being <paramref name="Label" />. Null: a checkbox.
/// </param>
/// <param name="OnHint">Under the "yes" button: what it will do.</param>
/// <param name="OffHint">Under the "no" button: what it will do.</param>
/// <param name="OffShort">Summary of the collapsed step when "no" is chosen (nothing is said otherwise).</param>
public sealed record ToolOption(
    string Id,
    string Label,
    ToolOptionScope Scope,
    bool Default = false,
    string? Short = null,
    string? OffLabel = null,
    string? OnHint = null,
    string? OffHint = null,
    string? OffShort = null)
{
    /// <summary>Summary of the collapsed step.</summary>
    public string SummaryLabel => Short ?? Label;

    /// <summary>Presented as two exclusive radio buttons (yes / no).</summary>
    public bool Rounds => OffLabel is not null;
}

/// <summary>
///     Description of a tool for the interface: the equivalent Proxmox commands, the parameters to
///     ask for and the confirmation level. Computation and execution stay on the API side.
/// </summary>
/// <param name="Id">Identifier (see <see cref="ToolIds" />).</param>
/// <param name="Title">Displayed name.</param>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Script">Equivalent Proxmox commands.</param>
/// <param name="Description">What the tool does.</param>
/// <param name="ChoiceLabel">Parameter asked before the preview (source storage, node), null if none.</param>
/// <param name="TargetLabel">Second choice, among those offered by the preview (target storage), null if none.</param>
/// <param name="Options">Checkboxes of the tool ("Options" step of its wizard), none if null.</param>
/// <param name="Parallelism">Steps run in parallel by default.</param>
/// <param name="Danger">Stops, migrates or moves VMs: red confirmation.</param>
/// <param name="Wizard">Separate wizard (maintenance of a node): no VM-by-VM preview, a form of operations to check.</param>
/// <param name="Short">Short name of the tile (Tools page), the displayed name otherwise.</param>
/// <param name="Optimization">
///     Node optimization through the maintenance SSH key ("Optimisations" section of the Tools page): a node-by-node panel
///     (NodeTuningPanel), without a VM-by-VM preview.
/// </param>
/// <param name="Setup">One-page setup (Configure Ceph, CephSetupPanel): no VM-by-VM preview.</param>
/// <param name="Steps">
///     Tool run by the maintenance wizard, timeline reduced to these steps (Evacuate, Reintegrate); null for the
///     maintenance itself (all steps, presets).
/// </param>
/// <param name="Heading">Title of the wizard ("Evacuate."), "Maintenance." otherwise.</param>
/// <param name="Tagline">Short description under the tile title (50 characters at most).</param>
/// <param name="Group">Group of the Tools page.</param>
/// <param name="Window">Single-window tool opened on the Tools page (Change the CPU, CpuBulkDialog): no wizard.</param>
/// <param name="Hub">
///     "Ceph" tile (Nodes group): the only Ceph tile, which asks for the datacenter then the action; no tool of its own, neither launch nor job.
/// </param>
/// <param name="InCeph">Action of the Ceph tile: no tile of its own, it is chosen in the Ceph tile (Configure, Restart, Repair, Pause, OSD, Pools, Free up space).</param>
/// <param name="CephAction">
///     Action of the Ceph page opened by the tile (<c>AppLinks.CephAction</c>) on the chosen datacenter: the windows of the Ceph page
///     are used as is, no wizard or job of its own; offered to whoever has node maintenance, like those windows.
/// </param>
public sealed record ToolInfo(
    string Id,
    string Title,
    string Icon,
    string Script,
    string Description,
    string? ChoiceLabel = null,
    string? TargetLabel = null,
    IReadOnlyList<ToolOption>? Options = null,
    int Parallelism = 3,
    bool Danger = false,
    bool Wizard = false,
    string? Short = null,
    bool Optimization = false,
    bool Setup = false,
    MaintenanceOperations? Steps = null,
    string? Heading = null,
    string? Tagline = null,
    ToolGroup Group = ToolGroup.Vms,
    bool Window = false,
    string? CephAction = null,
    bool Hub = false,
    bool InCeph = false)
{
    /// <summary>Name of the tile of the Tools page: short, the full name staying on hover and in the tool panel.</summary>
    public string TileTitle => Short ?? Title;

    /// <summary>Checkboxes of the tool (empty list if it has none).</summary>
    public IReadOnlyList<ToolOption> AllOptions => Options ?? [];

    /// <summary>"Add a node" tile: opens the add window of the datacenter page after the datacenter is chosen.</summary>
    public bool IsNodeJoin => Id == ToolIds.NodeJoin;

    /// <summary>Tile that opens an existing page or window: no preview to read, no launch of its own.</summary>
    public bool OpensOwnScreen => Hub || IsNodeJoin;

    /// <summary>Action chosen in the Ceph tile.</summary>
    public bool IsCephAction => InCeph;

    /// <summary>Box of this identifier, null if the tool does not have it.</summary>
    public ToolOption? Option(string id) => AllOptions.FirstOrDefault(o => o.Id == id);
}

/// <summary>Read-only report, from a script.</summary>
public sealed record ReportInfo(string Tab, string Title, string Icon, string Script, string Description);

public static class ToolCatalog
{
    public static IReadOnlyList<ToolInfo> Tools => _Tools.Value;

    private static readonly Entities.Localization.PerLanguage<IReadOnlyList<ToolInfo>> _Tools = new(() =>
    [
        new(ToolIds.Maintenance, Entities.Localization.Text.T("Maintenance d'un nœud"), "bi-wrench-adjustable-circle", "ha-manager crm-command node-maintenance, qm migrate, apt full-upgrade",
            Entities.Localization.Text.T("Évacuer, mettre à jour et récupérer un nœud en une seule opération, opérations à cocher : préparer (noout Ceph, maintenance HA), évacuer jusqu'à la vraie fin des migrations, mettre à jour (Semaphore, console Proxmox ou à la main), redémarrer et attendre le retour du nœud, contrôler Ceph, ramener les VM."),
            ChoiceLabel: Entities.Localization.Text.T("Nœud"), Parallelism: 2, Danger: true, Wizard: true,
            Tagline: Entities.Localization.Text.T("Évacue, met à jour et réintègre, en une seule opération"), Group: ToolGroup.Nodes),
        new(ToolIds.NodeJoin, Entities.Localization.Text.T("Ajouter un nœud"), "bi-hdd-rack", "pvecm add",
            Entities.Localization.Text.T("Fait entrer un nouveau nœud dans le cluster par la clé SSH de maintenance, en cinq étapes : accès, vérifications, réseau, cluster, matériel. Même fenêtre que le bouton de l'onglet Nœuds de la fiche datacenter."),
            Tagline: Entities.Localization.Text.T("Accès, vérifications, réseau, cluster, matériel"), Group: ToolGroup.Nodes),
        new(ToolIds.ReturnGuests, Entities.Localization.Text.T("Réintégrer un nœud"), "bi-box-arrow-in-left", "qm migrate --online",
            Entities.Localization.Text.T("Ramène sur leur nœud d'origine les VM évacuées par l'outil précédent (mémorisées par l'application), si la RAM le permet."),
            ChoiceLabel: Entities.Localization.Text.T("Nœud à réintégrer"),
            // Offered only if the node is in HA maintenance, then checked by default (ToolHaMaintenance.Offer).
            Options: [new(ToolOptionIds.HaMaintenance, Entities.Localization.Text.T("Sortir le nœud de la maintenance HA"), ToolOptionScope.Apply, Short: Entities.Localization.Text.T("fin de la maintenance HA d'abord"))],
            Parallelism: 1, Danger: true, Wizard: true, Steps: MaintenancePlanner.ReturnOnly, Heading: Entities.Localization.Text.T("Réintégrer"),
            Tagline: Entities.Localization.Text.T("Ramène les VM évacuées sur leur nœud d'origine"), Group: ToolGroup.Nodes),
        new(ToolIds.Rebalance, Entities.Localization.Text.T("Rééquilibrer la RAM"), "bi-distribute-vertical", "qm migrate --online",
            Entities.Localization.Text.T("Propose des migrations à chaud des nœuds les plus chargés vers les moins chargés, jusqu'à ce que chaque nœud soit à moins de 5 points de la moyenne de RAM (réserve gardée sur la cible, contraintes Proxmox respectées)."),
            Parallelism: 1, Danger: true,
            Tagline: Entities.Localization.Text.T("Migre des VM pour égaliser la RAM entre nœuds"), Group: ToolGroup.Nodes),
        new(ToolIds.RamReclaim, Entities.Localization.Text.T("Libérer la RAM des hôtes"), "bi-memory", "sync; echo 1 > /proc/sys/vm/drop_caches ; qm monitor balloon",
            Entities.Localization.Text.T("Compare la RAM que Proxmox compte pour chaque VM à celle que la VM utilise vraiment, puis reprend la différence : cache vidé dans la VM Linux, ballon gonflé puis rendu. La VM garde sa RAM attribuée."),
            Window: true, Tagline: Entities.Localization.Text.T("Reprend la RAM que les VM n'utilisent plus")),
        new(ToolIds.DiskMove, Entities.Localization.Text.T("Déplacer les disques d'un stockage"), "bi-device-hdd", "qm disk move --delete",
            Entities.Localization.Text.T("Déplace vers un autre stockage les disques que vous cochez, VM par VM (VM en marche : à chaud). Seuls les stockages présents sur tous les nœuds concernés sont proposés. Le disque source est supprimé après la copie, pour libérer la place ; une VM à snapshot le garde (Proxmox refuse de le supprimer)."),
            ChoiceLabel: Entities.Localization.Text.T("Stockage source"), TargetLabel: Entities.Localization.Text.T("Stockage cible"),
            Options: [new(ToolOptionIds.Main, Entities.Localization.Text.T("Supprimer le disque source après copie"), ToolOptionScope.Apply, Default: true, Short: Entities.Localization.Text.T("source supprimée"))],
            Parallelism: 1, Danger: true, Short: Entities.Localization.Text.T("Déplacer des disques"),
            Tagline: Entities.Localization.Text.T("Plusieurs VM d'un stockage à un autre")),
        new(ToolIds.CpuBulk, Entities.Localization.Text.T("Changer le CPU"), "bi-cpu", "qm set --cpu --sockets --cores --cpulimit --cpuunits",
            Entities.Localization.Text.T("Type, sockets et cœurs, limite et poids de plusieurs VM, avec l'aperçu VM par VM : à chaud si possible, sinon au prochain redémarrage, ou redémarrage tout de suite."),
            Window: true, Tagline: Entities.Localization.Text.T("Type, cœurs, limite et poids de plusieurs VM")),
        new(ToolIds.Onboot, Entities.Localization.Text.T("Aligner le démarrage automatique"), "bi-power", "qm set --onboot",
            Entities.Localization.Text.T("Met onboot=1 sur les VM en marche et onboot=0 sur les VM arrêtées : après un redémarrage de nœud, on retrouve l'état d'avant."),
            Short: Entities.Localization.Text.T("Démarrage automatique"),
            Tagline: Entities.Localization.Text.T("Démarrage au boot de plusieurs VM")),
        new(ToolIds.Ha, Entities.Localization.Text.T("Mettre les VM sous HA"), "bi-shield-check", "ha-manager add",
            Entities.Localization.Text.T("Ajoute à la haute disponibilité les VM qui n'y sont pas, à l'état « started » si elles tournent, « stopped » sinon. Les VM à disque local ou à périphérique du nœud ne sont pas proposées, celles du labo se cochent à la main ; refusé sur un cluster de 2 nœuds sans QDevice."),
            Tagline: Entities.Localization.Text.T("Plusieurs VM protégées d'un coup")),
        new(ToolIds.OsType, Entities.Localization.Text.T("Corriger le système des VM Linux"), "bi-ubuntu", "qm set --ostype l26",
            Entities.Localization.Text.T("Passe en l26 (Linux 6.x) les VM Linux déclarées « other » ou sans type (reconnues par leur nom ou leur lecteur cloud-init) : pilotes et horloge adaptés. Au choix, redémarre ensuite les VM en marche (le type ne s'applique qu'au prochain démarrage)."),
            Options:
            [
                // The type only applies at the next start: restart the running VMs or not, "Do not restart" by default.
                new(ToolOptionIds.Main, Entities.Localization.Text.T("Redémarrer les VM en marche après la correction"), ToolOptionScope.Preview, Short: Entities.Localization.Text.T("VM en marche redémarrées"),
                    OffLabel: Entities.Localization.Text.T("Ne pas redémarrer"), OnHint: Entities.Localization.Text.T("redémarrage propre par Proxmox, le nouveau type s'applique aussitôt"),
                    OffHint: Entities.Localization.Text.T("le nouveau type s'appliquera au prochain démarrage"), OffShort: Entities.Localization.Text.T("sans redémarrage"))
            ],
            Parallelism: 2, Danger: true, Short: Entities.Localization.Text.T("Système Linux"),
            Tagline: Entities.Localization.Text.T("Corrige le type d'OS des VM Linux")),
        new(ToolIds.CloudInit, Entities.Localization.Text.T("Corriger le lecteur cloud-init"), "bi-disc", "qm set --delete ide<n> --scsi<n> <storage>:cloudinit",
            Entities.Localization.Text.T("Recrée le lecteur cloud-init IDE en SCSI (requis pour les machines q35 récentes) : arrêt propre, retrait de l'IDE, ajout en SCSI, redémarrage."),
            Parallelism: 2, Danger: true, Short: Entities.Localization.Text.T("Lecteur cloud-init"),
            Tagline: Entities.Localization.Text.T("Recrée le lecteur cloud-init de plusieurs VM")),
        new(ToolIds.QemuRefresh, Entities.Localization.Text.T("Relancer les VM par migration à chaud"), "bi-arrow-repeat", "qm migrate --online",
            Entities.Localization.Text.T("Migre à chaud, une VM après l'autre en tournant sur les nœuds, les VM qui tournent encore sur un ancien QEMU après une mise à jour, ou toutes les VM sur Ceph après un changement de clés : le processus QEMU repart sur l'hôte d'arrivée. RAM vérifiée avant chaque migration, Ceph attendu sain. Les VM restent sur leur nouvel hôte."),
            Options: [new(ToolOptionIds.Main, Entities.Localization.Text.T("Toutes les VM sur Ceph"), ToolOptionScope.Preview, Short: Entities.Localization.Text.T("toutes les VM sur Ceph"),
                OffLabel: Entities.Localization.Text.T("QEMU périmé"), OnHint: Entities.Localization.Text.T("après un changement des clés de Ceph"), OffHint: Entities.Localization.Text.T("après une mise à jour de QEMU"),
                OffShort: Entities.Localization.Text.T("QEMU périmé"))],
            Parallelism: 1, Danger: true, Short: Entities.Localization.Text.T("Relancer par migration"),
            Tagline: Entities.Localization.Text.T("Fait repartir QEMU sans arrêter les VM")),
        new(ToolIds.CephHub, Entities.Localization.Text.T("Ceph"), "bi-diagram-3", "pveceph, ceph",
            Entities.Localization.Text.T("Tout Ceph dans une seule tuile : le datacenter, puis l'action à mener (configurer, redémarrer les démons, réparer et vérifier, pause, OSD, pools et quotas, faire de la place, maintenance par zone). Chaque action ouvre la fenêtre ou la page qu'elle a toujours eue."),
            Tagline: Entities.Localization.Text.T("Configurer, redémarrer, réparer, OSD, pools, place"), Group: ToolGroup.Nodes, Hub: true),
        new(ToolIds.CephSetup, Entities.Localization.Text.T("Configurer Ceph"), "bi-diagram-3", Entities.Localization.Text.T("pveceph install, init, mon, mgr et osd"),
            Entities.Localization.Text.T("Installe Ceph, crée moniteurs, managers, un OSD par disque libre et un pool. Tout est coché d'office et se décoche."),
            Danger: true, Setup: true,
            Tagline: Entities.Localization.Text.T("Installe moniteurs, managers, OSD et pool"), Group: ToolGroup.Nodes, InCeph: true),
        new(ToolIds.CephRestart, Entities.Localization.Text.T("Redémarrer Ceph sur un nœud"), "bi-arrow-repeat", "ceph osd ok-to-stop, systemctl restart ceph-*",
            Entities.Localization.Text.T("Redémarre les démons Ceph d'un nœud un par un, sans redémarrer le nœud : moniteur, manager, OSD, puis MDS. Avant chacun, Ceph dit s'il peut s'arrêter ; le MDS actif passe d'abord à un secours ; chaque démon est attendu de retour avant le suivant."),
            Danger: true, Window: true, Short: Entities.Localization.Text.T("Redémarrer Ceph"),
            Tagline: Entities.Localization.Text.T("Démons d'un nœud, un par un, sur l'accord de Ceph"), Group: ToolGroup.Nodes, InCeph: true),
        new(ToolIds.CephRepairTool, Entities.Localization.Text.T("Réparer et vérifier Ceph"), "bi-wrench-adjustable", "ceph pg repair, ceph pg deep-scrub",
            Entities.Localization.Text.T("Ouvre l'onglet PG de la page Ceph : la cohérence de la configuration (monmap, ceph.conf, services des nœuds) avec sa réparation, « Réparer » un PG incohérent, « Vérifier » un PG (deep scrub)."),
            Short: Entities.Localization.Text.T("Réparer / cohérence"),
            Tagline: Entities.Localization.Text.T("PG incohérents, configuration des nœuds"), Group: ToolGroup.Nodes, InCeph: true, CephAction: AppLinks.CephPgAction),
        new(ToolIds.CephPauseTool, Entities.Localization.Text.T("Mettre Ceph en pause"), "bi-pause-circle", "ceph osd set noout, ceph osd set norebalance",
            Entities.Localization.Text.T("Ouvre la fenêtre des flags de la page Ceph : noout et norebalance pendant une intervention, ou leur retrait à la fin."),
            Short: Entities.Localization.Text.T("Pause"),
            Tagline: Entities.Localization.Text.T("noout et norebalance, posés ou retirés"), Group: ToolGroup.Nodes, InCeph: true, CephAction: AppLinks.CephPauseAction),
        new(ToolIds.CephOsdsTool, Entities.Localization.Text.T("Gérer les OSD"), "bi-device-hdd", "pveceph osd create, systemctl stop/start ceph-osd@",
            Entities.Localization.Text.T("Ouvre l'onglet OSD de la page Ceph : arrêter, démarrer, redémarrer, recréer ou retirer un OSD par sa ligne, ajouter plusieurs disques d'un coup."),
            Short: Entities.Localization.Text.T("OSD"),
            Tagline: Entities.Localization.Text.T("Un OSD par sa ligne, ou plusieurs disques"), Group: ToolGroup.Nodes, InCeph: true, CephAction: AppLinks.CephOsdsAction),
        new(ToolIds.CephPoolsTool, Entities.Localization.Text.T("Pools et quotas"), "bi-database", "pveceph pool create/set, ceph osd pool set-quota",
            Entities.Localization.Text.T("Ouvre l'onglet Pools de la page Ceph : créer un pool, modifier ses copies, sa règle et son autoscale, poser son quota."),
            Tagline: Entities.Localization.Text.T("Créer, modifier, poser un quota"), Group: ToolGroup.Nodes, InCeph: true, CephAction: AppLinks.CephPoolsAction),
        new(ToolIds.CephCleanupTool, Entities.Localization.Text.T("Faire de la place sur Ceph"), "bi-trash3", "rbd trash purge, ceph balancer mode upmap, ceph tell mon.N compact",
            Entities.Localization.Text.T("Ouvre « Faire de la place » sur la page Ceph : OSD, pools ou moniteur trop pleins, qui prend la place, puis les gestes proposés avec leur risque (corbeille RBD, rééquilibrage, base et journaux du moniteur)."),
            Short: Entities.Localization.Text.T("Faire de la place"),
            Tagline: Entities.Localization.Text.T("OSD, pools ou moniteur trop pleins"), Group: ToolGroup.Nodes, InCeph: true, CephAction: AppLinks.CephCleanupAction),
        new(ToolIds.CpuGovernor, Entities.Localization.Text.T("Profil CPU des hôtes"), "bi-speedometer2", Entities.Localization.Text.T("cpupower frequency-set, service systemd à la main"),
            Entities.Localization.Text.T("Governor CPU de chaque nœud, lu et réglé par la clé SSH de maintenance : « performance » proposé par défaut (fréquence maximale, latence la plus basse pour des VM), un autre au choix par nœud parmi ceux que son processeur propose. Le réglage est gardé au redémarrage (service systemd posé par le script) ; la page Santé signale un nœud qui n'est pas dans le governor choisi pour lui."),
            Optimization: true),
        new(ToolIds.SubscriptionNag, Entities.Localization.Text.T("Bandeau d'abonnement"), "bi-eye-slash", Entities.Localization.Text.T("pve-nag-buster, sed sur proxmoxlib.js"),
            Entities.Localization.Text.T("Retire le bandeau « pas d'abonnement » de l'interface des nœuds Proxmox VE et des PBS sans abonnement, par la clé SSH de maintenance (fichier d'origine sauvegardé). Réappliqué après chaque mise à jour lancée depuis l'application, la mise à jour de proxmox-widget-toolkit le remettant."),
            Optimization: true)
    ]);

    public static IReadOnlyList<ReportInfo> Reports => _Reports.Value;

    private static readonly Entities.Localization.PerLanguage<IReadOnlyList<ReportInfo>> _Reports = new(() =>
    [
        new("pra", Entities.Localization.Text.T("Capacité en cas de panne"), "bi-speedometer", "pvesh get /cluster/resources",
            Entities.Localization.Text.T("Vérifier que les VM d'un nœud en panne peuvent repartir sur les autres : RAM de chaque nœud, perte d'un nœud simulée d'un clic, surallocation CPU / RAM.")),
        new("updates", Entities.Localization.Text.T("Mises à jour"), "bi-arrow-up-circle", "apt update, apt list --upgradable",
            Entities.Localization.Text.T("Nœuds avec des paquets en attente et redémarrages à prévoir : correctifs de sécurité, nouveau noyau, Ceph. La mise à jour se lance avec l'assistant de maintenance.")),
        new("ceph", Entities.Localization.Text.T("Santé de Ceph"), "bi-diagram-3", "ceph status, ceph osd pool set pg_num",
            Entities.Localization.Text.T("Santé du stockage Ceph et placement groups à ajuster par pool : 100 PG par OSD de la règle CRUSH du pool, puissance de 2, 16 minimum, appliqués d'un clic. Statut complet : page Ceph.")),
        new("network", Entities.Localization.Text.T("Réseau et tunnels"), "bi-diagram-2", Entities.Localization.Text.T("schémas réseau draw.io tenus à la main"),
            Entities.Localization.Text.T("Nœuds et PBS de tous les datacenters : adresses, réseaux et passerelle de sortie (VM, nœud, PBS, appareil ajouté ou inconnue), schéma par datacenter, VM par VLAN, ports ouverts déduits de la configuration, tunnels VPN déclarés.")),
        new("services", Entities.Localization.Text.T("Services"), "bi-globe2", Entities.Localization.Text.T("ss / netstat lus par le nœud (agent QEMU, pct exec)"),
            Entities.Localization.Text.T("Ports en écoute de chaque VM en marche, reconnus par leur programme et classés par famille : à vérifier, exposés, nouveaux, disparus. Lus par le nœud, sans trafic vers les VM.")),
        new("vulnerabilities", Entities.Localization.Text.T("Failles"), "bi-shield-exclamation", Entities.Localization.Text.T("versions lues dans les VM, OSV, endoflife.date"),
            Entities.Localization.Text.T("Logiciels des VM en fin de support ou avec une faille connue (OSV, gravité CVSS), par logiciel ou par VM, et que faire. Paquets du système : critiques et hauts seulement.")),
        new("backups", Entities.Localization.Text.T("Sauvegardes"), "bi-archive", Entities.Localization.Text.T("vzdump, planificateur de sauvegardes, PBS"),
            Entities.Localization.Text.T("VM protégées, passages de la semaine, volume écrit, datastores PBS, VM sans sauvegarde récente et plus grosses sauvegardes. Modèles et VM d'un PBS non comptés.")),
        new("installed", Entities.Localization.Text.T("Installé"), "bi-box-seam", Entities.Localization.Text.T("dpkg, rpm et registre Windows lus dans les VM"),
            Entities.Localization.Text.T("Un paquet cherché sur toutes les VM, rangé par version : ses systèmes, ses VM, celles à mettre à jour.")),
        new("availability", Entities.Localization.Text.T("Disponibilité"), "bi-heart-pulse", Entities.Localization.Text.T("vérification de la connexion de chaque datacenter et PBS"),
            Entities.Localization.Text.T("Disponibilité des nœuds, des clusters et des PBS sur 30 jours, 90 jours et 12 mois, avec les coupures : maintenance exclue, période sans mesure dite à part.")),
        new("load", Entities.Localization.Text.T("Charge et optimisation"), "bi-cpu", Entities.Localization.Text.T("Historique de mesures de Proxmox (nœuds et VM), Ceph à la lecture"),
            Entities.Localization.Text.T("Des faits sur la charge, sans recommandation : vCPU et pics, carte de chaleur, VM saturées, RAM par nœud et par VM, hôtes (attente disque, charge, pression) et Ceph. Un bloc par datacenter, zip des données brutes."))
    ]);

    /// <summary>Lab jobs (creation, extension, destruction of an environment).</summary>
    public const string LaboTool = "labo";

    /// <summary>
    ///     Tools outside the catalog that start a job (wilco Jobs tab): their name in the detail of a job and in the "Tool" filter.
    ///     Any new tool run as a job is added here (ClusterSheetMarkupTests checks it).
    /// </summary>
    public static IReadOnlyList<(string Id, string Title)> JobTools => _JobTools.Value;

    private static readonly Entities.Localization.PerLanguage<IReadOnlyList<(string Id, string Title)>> _JobTools = new(() =>
    [
        (LaboTool, Entities.Localization.Text.T("Labo")),
        (ToolIds.AppInstall, Entities.Localization.Text.T("Installer une application")),
        // No longer a tool of the page (the maintenance wizard, "Evacuate" mode, replaces it); old jobs keep their name and filter.
        (ToolIds.Evacuate, Entities.Localization.Text.T("Évacuer un nœud")),
        (ToolIds.Migration, Entities.Localization.Text.T("Migration groupée")),
        (ToolIds.Relocation, Entities.Localization.Text.T("Déménager")),
        (ToolIds.BulkPower, Entities.Localization.Text.T("Action groupée")),
        (ToolIds.ActionPlanner, Entities.Localization.Text.T("Actions programmées")),
        (ToolIds.FirewallProfiles, Entities.Localization.Text.T("Profils de pare-feu")),
        (ToolIds.BulkHa, Entities.Localization.Text.T("HA groupée")),
        (ToolIds.BulkSnapshot, Entities.Localization.Text.T("Snapshot groupé")),
        (ToolIds.BulkAgent, Entities.Localization.Text.T("Agent invité")),
        (ToolIds.BulkProtection, Entities.Localization.Text.T("Protection groupée")),
        (ToolIds.NewVm, Entities.Localization.Text.T("Nouvelle VM")),
        (ToolIds.Clone, Entities.Localization.Text.T("Clonage")),
        (ToolIds.NewLxc, Entities.Localization.Text.T("Nouveau LXC")),
        (ToolIds.HelperScript, Entities.Localization.Text.T("Script Helper-Scripts")),
        (ToolIds.GuestPackages, Entities.Localization.Text.T("Paquets")),
        (ToolIds.BulkGuestPackages, Entities.Localization.Text.T("Paquets en masse")),
        (ToolIds.PackagesSnapshotDelete, Entities.Localization.Text.T("Snapshots des paquets")),
        (ToolIds.SnapshotRollbackDelete, Entities.Localization.Text.T("Retour au snapshot et suppression")),
        (ToolIds.BulkSnapshotRollback, Entities.Localization.Text.T("Retour au dernier snapshot")),
        (ToolIds.BulkSnapshotDelete, Entities.Localization.Text.T("Suppression du dernier snapshot")),
        (ToolIds.NewStack, Entities.Localization.Text.T("Nouvelle pile Docker")),
        (ToolIds.ComposeApply, Entities.Localization.Text.T("Appliquer compose.yaml")),
        (ToolIds.StackCopy, Entities.Localization.Text.T("Copie d'une pile Docker")),
        (ToolIds.DockerClean, Entities.Localization.Text.T("Nettoyage d'un hôte Docker")),
        (ToolIds.DockerRevert, Entities.Localization.Text.T("Retour à la version d'avant d'une pile Docker")),
        (ToolIds.CloudTemplate, Entities.Localization.Text.T("Template cloud-init")),
        (ToolIds.CloudModel, Entities.Localization.Text.T("Modèle cloud-init")),
        (ToolIds.ReadyTemplate, Entities.Localization.Text.T("Modèle prêt à l'emploi")),
        (ToolIds.IsoEject, Entities.Localization.Text.T("Éjecter les ISO")),
        (ToolIds.IsoMove, Entities.Localization.Text.T("Déplacer des ISO")),
        (ToolIds.StorageReclaim, Entities.Localization.Text.T("Libérer un stockage")),
        (ToolIds.RepositoriesSafe, Entities.Localization.Text.T("Dépôts des nœuds")),
        (ToolIds.QDeviceAdd, Entities.Localization.Text.T("Ajouter un QDevice")),
        (ToolIds.CorosyncLinkEdit, Entities.Localization.Text.T("Modifier un lien corosync")),
        (ToolIds.CorosyncLinkRemove, Entities.Localization.Text.T("Retirer un lien corosync")),
        (ToolIds.CephOsd, Entities.Localization.Text.T("OSD Ceph")),
        (ToolIds.CephSites, Entities.Localization.Text.T("Sites Ceph")),
        (ToolIds.CephScrub, Entities.Localization.Text.T("Vérifier Ceph (deep scrub)")),
        (ToolIds.CephAlign, Entities.Localization.Text.T("Aligner Ceph")),
        (ToolIds.CephRestart, Entities.Localization.Text.T("Redémarrer Ceph")),
        (ToolIds.CephPoolCreate, Entities.Localization.Text.T("Nouveau pool Ceph")),
        (ToolIds.CephPoolEdit, Entities.Localization.Text.T("Modifier un pool Ceph")),
        (ToolIds.CephCrushRuleCreate, Entities.Localization.Text.T("Nouvelle règle CRUSH")),
        (ToolIds.CephCrushRuleEdit, Entities.Localization.Text.T("Modifier une règle CRUSH")),
        (ToolIds.CephCrushRuleDelete, Entities.Localization.Text.T("Supprimer une règle CRUSH")),
        (ToolIds.CephCleanup, Entities.Localization.Text.T("Faire de la place sur Ceph")),
        (ToolIds.CephPoolDestroy, Entities.Localization.Text.T("Détruire un pool Ceph")),
        (ToolIds.CephFsDestroy, Entities.Localization.Text.T("Détruire un CephFS")),
        (ToolIds.StoragePurge, Entities.Localization.Text.T("Purger un stockage")),
        (ToolIds.CephFsCreate, Entities.Localization.Text.T("Nouveau CephFS")),
        (ToolIds.Docker, "Docker"),
        (ToolIds.NodeAdd, Entities.Localization.Text.T("Ajout d'un nœud")),
        (ToolIds.NodeHaTest, Entities.Localization.Text.T("Test HA d'un nouveau nœud")),
        (ToolIds.NodeRemove, Entities.Localization.Text.T("Retrait d'un nœud")),
        (ToolIds.GuestDelete, Entities.Localization.Text.T("Suppression de VM")),
        (ToolIds.GuestRestore, Entities.Localization.Text.T("Restauration")),
        (ToolIds.ContainerConvert, Entities.Localization.Text.T("Conversion de conteneur")),
        (ToolIds.PbsGroups, Entities.Localization.Text.T("Sauvegardes PBS")),
        (ToolIds.PbsRestoreTest, Entities.Localization.Text.T("Test de restauration")),
        (ToolIds.PbsUpgrade, Entities.Localization.Text.T("Mise à jour du PBS")),
        (ToolIds.PbsDatastore, Entities.Localization.Text.T("Nouveau datastore PBS")),
        (ToolIds.LockWait, Entities.Localization.Text.T("Opération en attente")),
        (ToolIds.ClusterPower, Entities.Localization.Text.T("Arrêt et remise en route du cluster")),
        (ToolIds.ClusterCertificates, Entities.Localization.Text.T("Certificats des nœuds")),
        (ToolIds.ClusterNodeScripts, Entities.Localization.Text.T("Script SSH et bandeau")),
        (ToolIds.StorageAdd, Entities.Localization.Text.T("Ajout d'un stockage")),
        (ToolIds.Sdn, "SDN"),
        (ToolIds.NetworkAlign, Entities.Localization.Text.T("Alignement des noms réseau")),
        (ToolIds.FirmwareUpdate, Entities.Localization.Text.T("Firmwares d'un nœud")),
        (ToolIds.ReportRead, Entities.Localization.Text.T("Relecture d'un rapport")),
        (ToolIds.VulnerabilityScan, Entities.Localization.Text.T("Scan des failles")),
        (ToolIds.ServicesDetect, Entities.Localization.Text.T("Détection des services")),
        (ToolIds.ClientRun, Entities.Localization.Text.T("Tâche d'un client")),
        (ToolIds.ClientNetwork, Entities.Localization.Text.T("Réseau d'un client")),
    ]);

    /// <summary>Actions of the Ceph tile, in display order (maintenance by zone, which is not a catalog tool, comes last).</summary>
    public static IReadOnlyList<ToolInfo> CephActions => Tools.Where(t => t.IsCephAction).ToList();

    public static ToolInfo? Find(string? id) => Tools.FirstOrDefault(t => t.Id == id);

    /// <summary>Name of a tool run as a job: that of the catalog, otherwise of <see cref="JobTools" />, otherwise its identifier.</summary>
    public static string JobToolName(string tool) => Find(tool)?.Title ?? JobTools.Where(t => t.Id == tool).Select(t => t.Title).FirstOrDefault() ?? tool;
}
