using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Action that the Health page offers on a point, through the window or page that already exists for it.</summary>
public enum HealthSolutionKind
{
    /// <summary>"Add to" window of a scheduled backup, with the VMs of the point ticked.</summary>
    BackupAdd,

    /// <summary>"Back up" window of the VM (already in a scheduled backup), targeted, with arming.</summary>
    BackupNow,

    /// <summary>SSH key script window, with the late nodes ticked.</summary>
    ScriptUpdate,

    /// <summary>"Token rights" window of the datacenter, check launched.</summary>
    TokenRights,

    /// <summary>"Align names" window: the proposed alignment of the node network, tickable lines, arming, then Apply.</summary>
    NetworkAlign,

    /// <summary>
    ///     Action opened on arrival on its page (<see cref="HealthSolutionRules.GoTarget" />, "action" parameter: Ceph events, repositories,
    ///     NTP or DNS of the node) or tool already set on the datacenter (rebalance, CPU profile), or token rights of the PBS.
    /// </summary>
    Go,

    /// <summary>
    ///     "Set up" window (HealthFixDialog): diagnosis read by the API on opening (cause and chosen action), then the form of the action,
    ///     target and arming, a single button with the verb. For any point that does not have a direct action yet.
    /// </summary>
    Fix
}

/// <summary>Offered solution: the action, its label (verb first, hence its color), its tooltip, its icon and its color.</summary>
public sealed record HealthSolution(HealthSolutionKind Kind, string Label, string Hint, string Icon, ActionTone Tone);

/// <summary>
///     "Problem → first simple solution" choice of the Health page: from the stable identifier of the check
///     (<c>HealthFindingDto.Check</c>), the action that already exists in the application, or nothing. The texts are in French (translation
///     keys), the color comes from the verb (<see cref="ActionTones" />). Nothing automatic for a full storage, a lost quorum, etc.
/// </summary>
public static partial class HealthSolutionRules
{
    /// <summary>Identifiers of the <c>HealthCheckIds</c> checks (API) handled here; never rename them.</summary>
    public const string BackupsMissing = "backups-missing";

    public const string Certificate = "certificate";
    public const string WebCertificateSelfSigned = "web-certificate-selfsigned";

    /// <summary>Application address not set (HealthCheckIds.PublicUrlMissing of the API): the button opens its window.</summary>
    public const string PublicUrlMissing = "public-url-missing";

    /// <summary>Entra application shared with another installation: the button opens the connection at the label field.</summary>
    public const string EntraAppShared = "entra-app-shared";

    /// <summary>Link that opens "Connect to Entra ID" at the installation label field.</summary>
    public const string EntraTagLink = "/integrations?entra=tag#int-connexion";
    public const string NodeCertificateDefault = "node-certificate-default";
    public const string WebCertificateExpiry = "web-certificate-expiry";
    public const string NodeStats = "node-stats";
    public const string SdnAudit = "sdn-audit";

    public static readonly HealthSolution BackupAdd = new(HealthSolutionKind.BackupAdd, "Ajouter à une tâche de sauvegarde",
        "Ouvre la fenêtre d'ajout à une sauvegarde programmée, ces VM cochées", CommandIcons.Backup, ActionTone.Blue);

    public static readonly HealthSolution BackupNow = new(HealthSolutionKind.BackupNow, "Sauvegarder maintenant",
        "Ouvre la fenêtre Sauvegarder de la VM (plusieurs VM : l'inventaire, ces VM cochées, panneau Sauvegarder ouvert)", CommandIcons.Backup, ActionTone.Blue);

    public static readonly HealthSolution ScriptUpdate = new(HealthSolutionKind.ScriptUpdate, "Mettre à jour",
        "Une fenêtre : les nœuds en retard cochés, l'armement, puis Mettre à jour", CommandIcons.UpdateScript, ActionTone.Blue);

    public static readonly HealthSolution TokenRights = new(HealthSolutionKind.TokenRights, "Vérifier les droits",
        "Ouvre les droits du jeton de ce datacenter et lance la vérification", CommandIcons.Verify, ActionTone.Blue);

    public static readonly HealthSolution NetworkAlign = new(HealthSolutionKind.NetworkAlign, "Aligner les noms",
        "Propose les noms à aligner : cocher, éditer au besoin, puis Appliquer", "bi-ethernet", ActionTone.Yellow);

    public static readonly HealthSolution CertificatesOpen = new(HealthSolutionKind.Go, "Vérifier les certificats",
        "Ouvre Administration › Certificats : importer un certificat ou activer ACME", CommandIcons.Verify, ActionTone.Blue);

    public static readonly HealthSolution EntraTagSet = new(HealthSolutionKind.Go, "Régler",
        "Ouvre la connexion à Entra ID, au champ de l'étiquette de l'installation", "bi-microsoft", ActionTone.Blue);

    public static readonly HealthSolution PublicAddressSet = new(HealthSolutionKind.Go, "Régler l'adresse",
        "Ouvre Paramètres › Sécurité et la fenêtre de l'adresse de l'application", "bi-link-45deg", ActionTone.Blue);

    /// <summary>Test mailbox of the mail service: the Mail wizard, to set the real server.</summary>
    public static readonly HealthSolution MailSettings = new(HealthSolutionKind.Go, "Régler la messagerie",
        "Ouvre Intégrations et l'assistant Messagerie : le serveur SMTP qui envoie vraiment", "bi-envelope", ActionTone.Blue);

    public static readonly HealthSolution CephEvents = new(HealthSolutionKind.Go, "Nettoyer les événements",
        "Ouvre la page Ceph et la fenêtre qui liste les événements passés, puis les nettoie", "bi-bandaid", ActionTone.Green);

    public static readonly HealthSolution CephResume = new(HealthSolutionKind.Go, "Terminer la maintenance Ceph",
        "Ouvre la page Ceph et la fenêtre qui retire les drapeaux de pause (noout, norebalance)", "bi-play", ActionTone.Green);

    public static readonly HealthSolution NodeUpdate = new(HealthSolutionKind.Go, "Mettre à jour le nœud",
        "Ouvre l'assistant de maintenance du nœud en retard, « Mettre à jour » choisi d'avance", CommandIcons.UpdateScript, ActionTone.Blue);

    public static readonly HealthSolution SdnApply = new(HealthSolutionKind.Go, "Appliquer le SDN",
        "Ouvre l'onglet SDN et la fenêtre Appliquer", "bi-check2-circle", ActionTone.Blue);

    public static readonly HealthSolution JobEnable = new(HealthSolutionKind.Go, "Réactiver la tâche",
        "Ouvre l'onglet Sauvegardes et la confirmation de réactivation de la première tâche désactivée", "bi-toggle-on", ActionTone.Green);

    public static readonly HealthSolution JobEdit = new(HealthSolutionKind.Go, "Modifier la tâche",
        "Ouvre la fenêtre de cette sauvegarde programmée (stockage de fleecing)", "bi-pencil", ActionTone.Blue);

    public static readonly HealthSolution VmUnlock = new(HealthSolutionKind.Go, "Déverrouiller la VM",
        "Ouvre la fiche de la VM et la fenêtre du verrou resté", "bi-unlock", ActionTone.Yellow);

    public static readonly HealthSolution VmRename = new(HealthSolutionKind.Go, "Renommer la VM",
        "Ouvre la fiche de la première VM et la fenêtre Renommer", "bi-pencil", ActionTone.Blue);

    public static readonly HealthSolution PbsGc = new(HealthSolutionKind.Go, "Nettoyer le datastore",
        "Ouvre la fiche du PBS et la confirmation du nettoyage (GC) de ce datastore", "bi-recycle", ActionTone.Green);

    public static readonly HealthSolution PbsPrune = new(HealthSolutionKind.Go, "Purger le datastore",
        "Ouvre la fiche du PBS et la simulation de purge de ce datastore", "bi-scissors", ActionTone.Yellow);

    public static readonly HealthSolution DiskMove = new(HealthSolutionKind.Go, "Déplacer les disques",
        "Ouvre l'outil Déplacer les disques d'un stockage, sur ce datacenter", "bi-device-hdd", ActionTone.Neutral);

    public static readonly HealthSolution SetupRepos = new(HealthSolutionKind.Go, "Mettre à jour les dépôts",
        "Ouvre la fenêtre des dépôts du nœud (Configurer l'hôte)", "bi-box-seam", ActionTone.Blue);

    public static readonly HealthSolution SetupClock = new(HealthSolutionKind.Go, "Mettre à jour l'heure",
        "Ouvre la fenêtre NTP du nœud (Configurer l'hôte)", "bi-clock", ActionTone.Blue);

    public static readonly HealthSolution SetupDns = new(HealthSolutionKind.Go, "Mettre à jour le DNS",
        "Ouvre la fenêtre DNS du nœud (Configurer l'hôte)", "bi-signpost-split", ActionTone.Blue);

    public static readonly HealthSolution Maintenance = new(HealthSolutionKind.Go, "Maintenance",
        "Ouvre l'assistant de maintenance de ce nœud, « Redémarrer » choisi d'avance : évacuer, redémarrer, puis ramener les VM", CommandIcons.Maintenance,
        ActionTone.Navy);

    public static readonly HealthSolution Rebalance = new(HealthSolutionKind.Go, "Rééquilibrer la RAM",
        "Ouvre l'outil Rééquilibrer la RAM, sur ce datacenter", "bi-distribute-vertical", ActionTone.Green);

    public static readonly HealthSolution QemuRefresh = new(HealthSolutionKind.Go, "Relancer par migration",
        "Ouvre l'outil Relancer les VM par migration à chaud, sur ce datacenter", "bi-arrow-repeat", ActionTone.Violet);

    public static readonly HealthSolution Governor = new(HealthSolutionKind.Go, "Mettre à jour le profil CPU",
        "Ouvre l'outil Profil CPU des hôtes, sur ce datacenter", "bi-cpu", ActionTone.Blue);

    public static readonly HealthSolution Balloon = new(HealthSolutionKind.Go, "Activer la RAM dynamique",
        "Ouvre la fiche de la première VM et la fenêtre de la RAM dynamique", "bi-memory", ActionTone.Green);

    public static readonly HealthSolution PbsRights = new(HealthSolutionKind.Go, "Vérifier les droits",
        "Ouvre les droits du jeton de ce PBS", CommandIcons.Verify, ActionTone.Blue);

    public static readonly HealthSolution Settle = new(HealthSolutionKind.Fix, "Régler",
        "Cherche la cause, puis propose le geste que {app} fait pour la régler", "bi-wrench-adjustable", ActionTone.Blue);

    /// <summary>All solutions, to check that the color of each comes from the verb of its label.</summary>
    public static IReadOnlyList<HealthSolution> All { get; } =
        [BackupAdd, BackupNow, ScriptUpdate, TokenRights, NetworkAlign, CertificatesOpen, MailSettings, CephEvents, CephResume, NodeUpdate, SdnApply, JobEnable, JobEdit, VmUnlock, VmRename, PbsGc, PbsPrune, DiskMove, SetupRepos, SetupClock, SetupDns, Maintenance, Rebalance, QemuRefresh, Governor, Balloon, PbsRights, Settle];

    /// <summary>
    ///     Second action of a point: "Back up now" next to "Add to a backup job" as long as a VM is not yet in a scheduled backup; it would
    ///     stay without a copy until the job runs. Null elsewhere.
    /// </summary>
    public static HealthSolution? Also(string? check, IReadOnlyCollection<HealthItemDto>? items) =>
        check == BackupsMissing && items is { Count: > 0 } && items.Any(i => i.InJob != true) ? BackupNow : null;

    /// <summary>
    ///     Action of a check based on its items: "Back up now" when all the VMs of a backup point are already in a scheduled backup,
    ///     "Add to a backup job" as soon as one is not (or it is not known).
    /// </summary>
    public static HealthSolution? For(string? check, IReadOnlyCollection<HealthItemDto>? items) =>
        check == BackupsMissing && items is { Count: > 0 } && items.All(i => i.InJob == true) ? BackupNow : For(check);

    /// <summary>
    ///     Verb and icon of the action of the "Set up" window for the points with a single action (the same words as the window button,
    ///     <c>Messages.Sante_Fix_*_Gesture</c>); the others remain "Set up" (<see cref="Settle" />), including "node-offline": its action
    ///     (Power on or Restart through IPMI) depends on a heavy diagnosis that the line does not read, the line says "Set up" until the full
    ///     reading: "Set up" alone makes people hesitate.
    /// </summary>
    private static (string Verb, string Icon)? FixVerb(string? check) => check switch
    {
        "corosync-single-link" or "corosync-missing-link" => (Messages.Sante_Fix_Corosync_Gesture, "bi-diagram-3"),
        "account-2fa" => (Messages.Sante_Fix_Accounts_Gesture, "bi-person-x"),
        "dc-quorum" => (Messages.Sante_Fix_Quorum_Gesture, "bi-power"),
        "quorum-two-nodes" => (Messages.Sante_Fix_TwoNodes_Gesture, "bi-hdd-network"),
        "host-repo-none" or "host-repo-test" or "host-repo-enterprise" or "host-repos-differ" => (Messages.Sante_Fix_Repos_Gesture, "bi-box-seam"),
        "quorum-qdevice" => (Messages.Sante_Fix_QDevice_Gesture, "bi-arrow-repeat"),
        "network-bridge-mtu" => (Messages.Sante_Fix_Mtu_Gesture, "bi-ethernet"),
        "network-port-mtu" => (Messages.Sante_Fix_MtuPort_Gesture, "bi-ethernet"),
        "host-timezones" => (Messages.Sante_Fix_Zones_Gesture, "bi-clock"),
        "node-peak-disk" => (Messages.Sante_Fix_SysClean_Gesture, "bi-trash"),
        "node-boot-space" or "node-kernels" => (Messages.Sante_Fix_Kernels_Gesture, "bi-trash"),
        "node-zfs-arc" => (Messages.Sante_Fix_ZfsArc_Gesture, "bi-memory"),
        "pbs-storage-inactive" => (Messages.Sante_Fix_Pbs_Verb, "bi-shield-check"),
        "disk-lvmthin-metadata" => (Messages.Sante_Fix_Lvm_Gesture, "bi-arrows-angle-expand"),
        "backups-late" or "backups-to-check" => (Messages.Sante_Fix_Backup_Gesture, "bi-cloud-upload"),
        "tasks-failed" => (Messages.Sante_Fix_Tasks_Gesture, "bi-arrow-repeat"),
        "replication-failed" or "replication-late" => (Messages.Sante_Fix_Replication_Gesture, "bi-arrow-repeat"),
        "ha-error" => (Messages.Sante_Fix_Ha_Gesture, "bi-play-circle"),
        "ha-put-back" => (Messages.Sante_Fix_HaPutBack_Gesture, "bi-shield-check"),
        "guest-left-off" => (Messages.Sante_Fix_GuestLeftOff_Gesture, "bi-play-fill"),
        "temp-storage-left" => (Messages.Sante_Fix_TempStorageLeft_Gesture, "bi-x-circle"),
        "ceph-delete-allowed" => (Messages.Sante_Fix_CephDeleteAllowed_Gesture, "bi-lock"),
        "ha-crs-basic" => (Messages.Sante_Fix_Crs_Gesture, "bi-sliders"),
        "ram-reclaim-inflated" => (Messages.Sante_Fix_RamReclaimInflated_Gesture, "bi-arrow-counterclockwise"),
        "backup-fleecing" => (Messages.Sante_Fix_Fleecing_Gesture, "bi-hdd-stack"),
        "ipmi-certificate" => (Messages.Sante_Fix_Ipmi_Gesture, "bi-shield-check"),
        "gatus-down" => (Messages.Sante_Fix_Gatus_Gesture, "bi-arrow-repeat"),
        "storage-full" => (Messages.Sante_Fix_Full_Gesture, "bi-trash"),
        _ => null
    };

    /// <summary>
    ///     Point whose only known cause is root@pam without 2FA: no action (root's 2FA is set up with a phone), the window only has an
    ///     explanation. The button of the point is then not "Set up" (<see cref="SettleOf" /> returns null).
    /// </summary>
    public static bool IsExplainOnly(string? check, IReadOnlyCollection<HealthItemDto>? items) =>
        check == "account-2fa" && items is { Count: > 0 } && items.All(i => i.Label.StartsWith("root@", StringComparison.Ordinal));

    /// <summary>
    ///     "Set up" button of a point without a direct action: the verb of its action when it is unique ("Add the link"), otherwise "Set up";
    ///     null for a point without an action (<see cref="IsExplainOnly" />), which only gets "Explain".
    /// </summary>
    public static HealthSolution? SettleOf(string? check, IReadOnlyCollection<HealthItemDto>? items)
    {
        if (IsExplainOnly(check, items))
            return null;
        if (FixVerb(check) is not { } fix)
            return Settle;
        return new HealthSolution(HealthSolutionKind.Fix, fix.Verb, Settle.Hint, fix.Icon, ActionTones.OfLabel(fix.Verb) ?? Settle.Tone);
    }

    /// <summary>What the line of a point shows once its diagnosis is read: the verb of the action, the greyed verb with the reason, or "Explain" alone.</summary>
    /// <summary>"I/O wait of a node" check (HealthCheckIds.NodeIoWait): "Cap I/O" is added to "Migrate".</summary>
    public const string IoWaitCheck = "node-iowait";

    public enum RowGesture
    {
        Verb,
        Blocked,
        ExplainOnly
    }

    /// <summary>
    ///     The point needs the API diagnosis to know whether its button is a feasible action (otherwise "Disable the accounts" and "Set up" would
    ///     open an "Explain" window without an action): neither a direct action, nor information only, nor root@pam alone (already "Explain").
    /// </summary>
    public static bool NeedsDiagnosis(string? check, IReadOnlyCollection<HealthItemDto>? items) =>
        IsRebalance(check) || (For(check, items) is null && Explanation(check) is not null && !IsInformationOnly(check) && !IsExplainOnly(check, items));

    /// <summary>
    ///     RAM points of a node (instant or peak) whose action is to migrate a VM: without a node that has room, the line offers the
    ///     "Free host RAM" tool on this node (rule: the alert carries the button that fixes it).
    /// </summary>
    public static bool ReleasesRamWhenStuck(string? check) => check is "node-ram" or "node-peak-ram";

    /// <summary>Inventory link of a point (VMs ticked) with the "Back up" panel open (<c>preset=backup</c>): back up in two clicks.</summary>
    public static string WithBackupPanel(string inventoryLink)
    {
        ArgumentNullException.ThrowIfNull(inventoryLink);
        return inventoryLink.Contains("preset=", StringComparison.Ordinal)
            ? inventoryLink
            : inventoryLink + (inventoryLink.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "preset=" + InventoryPresetRules.Backup;
    }

    /// <summary>Points that lead to the "Rebalance the RAM" tool: the action only makes sense if the tool offers at least one migration.</summary>
    public static bool IsRebalance(string? check) =>
        check is "node-swap" or "node-ram-assigned" or "capacity-n1" or "capacity-ram-imbalance";

    /// <summary>
    ///     Reason that greys out "Rebalance the RAM": the tool (same computation as the action, <c>RebalancePlanner</c>) offers no migration.
    ///     Null when it offers at least one. A mass action in progress on the cluster (<paramref name="massGestureBusy" />, refusal of the tool
    ///     with the name of the action) takes precedence: the greyed button says what must be waited for.
    /// </summary>
    public static string? RebalanceBlocker(int proposedMoves, string? massGestureBusy = null) =>
        !string.IsNullOrWhiteSpace(massGestureBusy) ? massGestureBusy : proposedMoves > 0 ? null : Messages.Sante_Fix_Rebalance_Nothing;

    /// <summary>
    ///     Sentence under "Set up root 2FA" for the other accounts without 2FA (the action only covers root): the inactive accounts button if
    ///     there are any and if <paramref name="canAct" /> (the profile can use it), otherwise "to be done in Proxmox". Null outside this action
    ///     or without another account.
    /// </summary>
    public static string? OtherAccountsNote(HealthFixDto? diagnosis, bool canAct) => diagnosis is { RootTotp: true, OtherAccountsCount: > 0 } d
        ? string.Format(CultureInfo.CurrentCulture, d.OtherAccounts && canAct ? Messages.Sante_Fix_RootTotp_OthersInactive : Messages.Sante_Fix_RootTotp_OthersProxmox, d.OtherAccountsCount)
        : null;

    /// <summary>
    ///     Button of the line according to the diagnosis: not read yet = the verb; no action = "Explain" (the reason as a tooltip); action
    ///     stopped by a reason (no network for the corosync link, missing right) = the greyed verb, as in the window.
    /// </summary>
    public static RowGesture RowGestureOf(HealthFixDto? diagnosis) => diagnosis switch
    {
        null => RowGesture.Verb,
        { Existing: true, Blocker: null } => RowGesture.Verb,
        { Gesture: null } => RowGesture.ExplainOnly,
        // Corosync window present: a refused or silent address is fixed inside it (another network, another address); the blocker is still stated in the window.
        { Blocker: not null, Corosync: not null } => RowGesture.Verb,
        { Blocker: not null } => RowGesture.Blocked,
        _ => RowGesture.Verb
    };

    /// <summary>
    ///     Button of the line named after the action that the window opens, once the diagnosis is read: "3 accounts without 2FA" including
    ///     root@pam opens "Set up root 2FA", a node powered on but silent "Restart through IPMI" (verb, icon and color of the diagnosis).
    ///     Without a diagnosis, or without an action, the button keeps the verb of <see cref="FixVerb" />.
    /// </summary>
    public static HealthSolution RowSolutionOf(HealthSolution settle, HealthFixDto? diagnosis) =>
        diagnosis is { Gesture: { Length: > 0 } gesture }
            ? settle with { Label = gesture, Icon = diagnosis.Icon ?? settle.Icon, Tone = ActionTones.OfLabel(gesture) ?? settle.Tone }
            : settle;

    /// <summary>
    ///     Second action of a point, next to the first on the line: it opens the same "Set up" window with this choice
    ///     (<paramref name="Choice" />, diagnosed again by the API). "Enforce" in yellow, "Add" in blue.
    /// </summary>
    public sealed record SecondGesture(string Label, string Hint, string Icon, ActionTone Tone, string Choice);

    /// <summary>Second action: 2FA enforced on the realm for accounts without 2FA, node added to the storage for fleecing.</summary>
    public static SecondGesture? SecondGestureOf(string? check) => check switch
    {
        "account-2fa" => new("Imposer la 2FA au domaine", "Exige un second facteur de tous les comptes du domaine (admin infra, armé)", "bi-shield-lock",
            ActionTone.Yellow, "realm"),
        "backup-fleecing" => new("Ajouter le nœud au stockage", "Garde le stockage de fleecing et l'ajoute aux nœuds qui ne le voient pas", "bi-plus-lg",
            ActionTone.Blue, "add-node"),
        _ => null
    };

    /// <summary>Address of an action (or useful page of the point) and its tooltip (text in French, translation key).</summary>
    public sealed record GoLink(string Url, string Hint);

    private const string AlertsAnchor = "#ceph-alerts-title";
    private const string SetupAnchor = "#np-setup";

    /// <summary>
    ///     The action of a check, with the verb of its label; null when the application has no simple one: the point then has "Set up"
    ///     (<see cref="Settle" />). The actions open an existing window, from Health or on arrival on their page.
    /// </summary>
    public static HealthSolution? For(string? check) => check switch
    {
        BackupsMissing => BackupAdd,
        NodeSshScriptRules.HealthCheck => ScriptUpdate,
        NodeStats or SdnAudit => TokenRights,
        WebCertificateSelfSigned or WebCertificateExpiry or NodeCertificateDefault => CertificatesOpen,
        PublicUrlMissing => PublicAddressSet,
        EntraAppShared => EntraTagSet,
        "test-mailbox" => MailSettings,
        "network-names" => NetworkAlign,
        "ceph.recent_crash" => CephEvents,
        "ceph-noout" or "ceph-flags" => CephResume,
        "host-versions" or "node-updates" => NodeUpdate,
        "sdn-pending" => SdnApply,
        "backup-job-disabled" => JobEnable,
        "vm-locked" => VmUnlock,
        "vm-duplicate-name" => VmRename,
        "vm-qemu-outdated" => QemuRefresh,
        "pbs-gc" => PbsGc,
        "pbs-datastore-full" or "pbs-full-soon" => PbsPrune,
        "capacity-not-relocatable" => DiskMove,
        "host-clock" or "ceph.mon_clock_skew" => SetupClock,
        "node-reboot" => Maintenance,
        "host-dns" or "host-dns-differ" => SetupDns,
        "node-swap" or "node-ram-assigned" or "capacity-n1" or "capacity-ram-imbalance" => Rebalance,
        "governor" => Governor,
        BalloonRules.HealthCheck => Balloon,
        "pbs-access" => PbsRights,
        _ => null
    };

    /// <summary>Function required by the screen opened by an action ("link") and its scope: the whole datacenter (<see cref="WholeDatacenter" />) or VMs in it.</summary>
    public sealed record GoRight(string Capability, bool WholeDatacenter);

    /// <summary>
    ///     Function that the action opened by a link requires to act once arrived (the API checks it too): without it, the landing page ignores
    ///     the action and says nothing, so the action is hidden. Null: the right is decided elsewhere (node, PBS, certificates…) or the page is
    ///     read-only.
    /// </summary>
    public static GoRight? RightOfGo(HealthSolution solution) =>
        solution == CephResume || solution == CephEvents ? new(Capabilities.NodesMaintenance, true)
        : solution == Rebalance || solution == QemuRefresh || solution == Governor ? new(Capabilities.Tools, true)
        : solution == Balloon ? new(Capabilities.VmConfig, false)
        : null;

    /// <summary>
    ///     Set of roles required by an action opened by a link outside a datacenter (the API checks it too): without it, the button leads to
    ///     "Access denied", so it is hidden. Null: right decided by <see cref="RightOfGo" /> or elsewhere.
    /// </summary>
    public static string? RolesOfGo(HealthSolution solution) =>
        solution == PublicAddressSet || solution == EntraTagSet ? UserRoles.ManageSettings
        : solution == MailSettings ? UserRoles.ManageIntegrations
        : solution == CertificatesOpen ? UserRoles.ManageCertificates
        : null;

    /// <summary>Information points (action "none"): explained, without a "Set up" window.</summary>
    public static bool IsInformationOnly(string? check) => check is "capacity-n1-configured" or "disk-encryption" or "ceph-network-encryption" or "host-vhost-regions";

    /// <summary>Hardware action for a missing corosync link, stated in the explanation and in the "Add the link" window.</summary>
    public const string CorosyncHardware = "Côté matériel : une 2e carte réseau et un câble vers un autre commutateur que celui du premier lien.";

    /// <summary>
    ///     "Explain": why the point matters (what it risks), in one line written here (French text, translation key). Never an instruction: the
    ///     action is done by wilco ("Set up" window, <see cref="HealthSolutionKind.Fix" />). Null for an unknown check; every API check has one
    ///     (test).
    /// </summary>
    public static IReadOnlyList<string>? Explanation(string? check) => check switch
    {
        "dc-unreachable" or "entry-point" or "pbs-unreachable" => ["Sans réponse du serveur, {app} ne voit plus son état et ne peut plus agir dessus."],
        "entry-point-single" => ["Sans autre porte d'entrée, redémarrer le nœud d'entrée coupe l'accès de {app}."],
        "dc-quorum" => ["Sans quorum, le cluster se fige : plus de démarrage, de migration ni de changement de configuration."],
        "quorum-two-nodes" or "quorum-qdevice" => ["À deux votes, la perte d'un nœud fait perdre le quorum : le cluster se fige."],
        "corosync-single-link" or "corosync-missing-link" => [CorosyncHardware], // the risk is stated once, in the detail of the point
        "corosync-link-down" => ["Un lien corosync coupé laisse le cluster sans secours : la panne du dernier lien isole les nœuds."],
        "disk-not-backed-up" => ["Un disque hors sauvegarde ne revient pas à la restauration : la VM restaurée l'a vide ou sans lui."],
        "snapshot-old" => ["Un snapshot ancien grossit sans cesse, alourdit le stockage et bloque certaines migrations."],
        "prod-no-isolation" => ["Le connecteur de la production tourne dans la stack du cœur : une faille du cœur atteint ses accès."],
        "connector-silent" => ["Un connecteur muet ne reçoit plus d'ordres : aucune écriture ne part vers ses datacenters."],
        "link-certificate" => ["Un certificat de lien échu ferme le lien : le connecteur ou le portail ne répond plus."],
        "report-history-failed" => ["Un passage non écrit laisse un trou dans l'historique des rapports."],
        "tasks-stopped-departure" => ["Une programmation sans auteur ne part plus : tant qu'elle n'est pas reprise, elle ne s'exécute pas."],
        "audit-chain-broken" => ["Une chaîne d'audit rompue signale un journal modifié : l'historique n'est plus fiable."],
        "audit-not-written" => ["Une ligne d'audit perdue ne se retrouve pas : ces actions n'ont plus de preuve."],
        "automatic-tasks-waiting" => ["Tant que personne ne les autorise, les hôtes n'ont pas de copie la nuit et les corrections sûres ne partent pas."],
        "vault-rescue-missing" => ["Sans code de secours, un coffre perdu emporte ses secrets et la clé qui prouve le journal d'audit."],
        "audit-key-changed" => ["Avec une autre clé, les lignes signées avant ne prouvent plus que le journal est intact."],
        "portal-silent" => ["Un portail muet garde sa dernière vue : les personnes des clients voient des états qui vieillissent."],
        "portal-push-too-big" => ["Une vue trop grosse pour un message part allégée, ou plus du tout : le client voit moins, ou rien, au portail."],
        "token-expiry" => ["Une fois le jeton expiré, plus rien ne passe : renouvelez-le avant la date."],
        "node-offline" => ["Un nœud hors ligne ne fait plus tourner ses VM ; seules celles en HA repartent ailleurs."],
        "host-subscription" => ["Sans abonnement actif, le dépôt entreprise refuse les mises à jour : plus de correctifs de sécurité."],
        "node-cpu" or "node-iowait" or "node-peak-cpu" or "node-peak-ram" or "node-peak-disk" => ["Un nœud saturé ralentit toutes ses VM ; un pic passager est sans gravité."],
        "node-boot-space" or "node-kernels" => ["Sans place pour un nouveau noyau, la mise à jour s'arrête en plein milieu : « No space left on device »."],
        "node-zfs-arc" => ["Le cache ZFS rend sa RAM trop lentement : les VM en manquent et le nœud paraît plein."],
        "capacity-n1-configured" => ["En RAM configurée, la perte d'un nœud ne serait pas absorbée : le rapport de capacité détaille les nœuds."],
        "host-timezones" => ["Des fuseaux différents décalent les journaux et les tâches planifiées d'un nœud à l'autre."],
        "account-2fa" => ["Un compte sans second facteur s'ouvre avec son seul mot de passe."],
        "service-failed" => ["Un service arrêté ou en échec ne fait plus son travail : le nœud perd cette fonction jusqu'à sa relance."],
        "node-reboot" => ["Le nœud tourne sur l'ancien noyau ou d'anciens paquets : les correctifs attendent le redémarrage."],
        "sdn-pending" => ["Un changement SDN non appliqué n'existe pas pour les nœuds : une VM créée sur ce VNet n'a pas de réseau."],
        "node-updates" => ["Un nœud qui accumule les paquets en attente garde des failles corrigées ailleurs."],
        "host-versions" => ["Des versions différentes entre nœuds gênent les migrations et laissent des failles corrigées ailleurs."],
        "host-repo-none" or "host-repo-test" or "host-repo-enterprise" or "host-repos-differ" or "host-clock" or "host-dns" or "host-dns-differ" => ["Dépôts, heure ou DNS différents d'un nœud à l'autre : mises à jour, certificats et noms ne suivent plus."],
        "network-bridge-mtu" or "network-port-mtu" or "network-names" => ["Une MTU ou des noms d'interface différents coupent le réseau d'une VM après sa migration."],
        "shared-storage-inactive" => ["Stockage partagé inactif sur ce nœud : les VM, disques et sauvegardes qui y sont ne sont plus accessibles."],
        "pbs-storage-inactive" => ["Stockage PBS inactif sur ce nœud : ses VM n'y sont plus sauvegardées."],
        "disk-zfs" or "disk-smart" or "disk-wearout" => ["Un disque usé ou en erreur peut lâcher : les données du pool sont alors en danger.", "Côté matériel : le disque se repère en baie (numéro de série, voyant) avant son remplacement."],
        "disk-lvmthin-metadata" => ["Métadonnées pleines : elles bloquent toutes les écritures du pool, et les VM se figent."],
        "ceph-network-encryption" => ["Entre sites, la réplication de Ceph passe en clair sur le lien ; « secure » la chiffre, au prix d'un peu de CPU."],
        "disk-encryption" => ["Un disque non chiffré reste lisible s'il est volé ou mis au rebut ; le chiffrement du disque est le plus rapide."],
        "storage-full" => ["Un stockage plein bloque les écritures : les VM qui y ont leurs disques peuvent se figer."],
        "ha-error" => ["Une ressource HA en erreur n'est plus protégée : elle ne repart plus seule ailleurs."],
        "ha-put-back" => ["VM sortie du HA pour une réparation ou une migration, pas remise : plus protégée."],
        "temp-storage-left" => ["Resté d'une restauration coupée : il ne sert plus, et garde un jeton PBS dans Proxmox."],
        "guest-left-off" => ["Éteinte par {app} pendant une opération qui ne l'a pas redémarrée : son service est coupé."],
        "ha-crs-basic" => ["En « basic », la HA répartit par nombre de VM, sans la RAM. « static » compte la RAM et le CPU réservés."],
        "ram-reclaim-inflated" => ["Ballon resté gonflé par « Libérer la RAM » : la VM n'a pas toute sa RAM tant qu'il n'est pas rendu."],
        "portal-accounts" => ["Un geste du portail ne part qu'avec le compte Proxmox de son client : sans lui, le geste est refusé."],
        "pool-change-loss" => ["VM passée dans un autre pool : des personnes ou des clés ne la voient plus. Le journal (92·84) dit qui."],
        "app-package-withdrawn" => ["L'archive servie n'est plus celle vérifiée : plus aucune installation tant qu'elle n'est pas revérifiée."],
        "wall-link-creator-idle" => ["Lien d'écran mural ouvert sans connexion : son créateur peut être parti sans que l'application le sache."],
        "tasks-failed" => ["Des tâches ont échoué : l'opération voulue n'a pas été faite."],
        "backups-late" => ["Sans sauvegarde récente, une panne fait perdre les données depuis la dernière."],
        "backups-to-check" => ["Sa seule sauvegarde est peut-être celle d'une autre VM du même n° : rien ne prouve qu'elle se restaure."],
        "backup-job-disabled" or "backup-fleecing" => ["Tâche désactivée : ses VM ne sont plus sauvegardées. Fleecing sans stockage : la sauvegarde échoue."],
        "vm-locked" => ["VM verrouillée : plus de sauvegarde ni de changement."],
        "vm-qemu-outdated" => ["Ces VM tournent sur l'ancien QEMU : ses correctifs ne s'appliquent qu'après une migration ou un redémarrage."],
        "replication-failed" or "replication-late" => ["Réplication en échec ou en retard : la copie sur l'autre nœud est ancienne."],
        "vm-duplicate-name" => ["Deux VM du même nom se confondent dans les sauvegardes, les rapports et les recherches."],
        "node-ram" or "node-swap" or "node-ram-assigned" or "capacity-n1" or "capacity-ram-imbalance" => ["Un nœud trop chargé en RAM ne peut plus accueillir les VM d'un nœud qui tombe."],
        "capacity-not-relocatable" => ["Disques en local : ces VM ne peuvent ni migrer ni repartir ailleurs si leur nœud tombe."],
        BalloonRules.HealthCheck => ["Ces VM gardent toute leur RAM : l'hôte ne peut pas la reprendre quand il en manque."],
        "governor" => ["Le profil CPU des nœuds n'est pas celui voulu : la latence ou la consommation en pâtit."],
        "host-vhost-regions" => ["Trop peu de régions mémoire vhost : une VM peut refuser une carte réseau ou un ajout de RAM à chaud.", "Non appliquée : echo 'options vhost max_mem_regions=N' > /etc/modprobe.d/vhost.conf ; update-initramfs -u ; reboot."],
        "ipmi-unreachable" => ["La carte de gestion ne répond plus : impossible de rallumer l'hôte à distance le jour où il tombe.", "Côté matériel : alimentation de la carte, câble réseau et voyant du port à contrôler."],
        "ipmi-certificate" => ["Autre certificat que celui retenu : connexion refusée avant l'envoi du mot de passe.", "IPMI remplacé ou certificat renouvelé : « Accepter le nouveau certificat ». Sinon, cherchez l'imposteur."],
        "web-certificate-selfsigned" => ["Aucune autorité n'a signé le certificat de {app} : les navigateurs affichent un avertissement.", "Importer un certificat ou activer ACME, dans Administration › Certificats."],
        NodeCertificateDefault => ["Le certificat par défaut n'est signé par aucune autorité connue : les navigateurs affichent un avertissement.", "Importer un certificat ou activer ACME, dans Administration › Certificats."],
        "reverse-proxy-api-open" => ["Le tableau de bord et l'API de Traefik sont ouverts à tout le réseau : n'importe qui y lit les routes.", "Retirer api.insecure, ou protéger l'API par un compte : marche à suivre dans l'aide."],
        "web-certificate-expiry" => ["Le certificat de {app} expire bientôt : les navigateurs refuseront la connexion."],
        "portail-annuaire-secret" => ["À sa fin, les clients ne peuvent plus se connecter au portail.", "Renouveler le secret dans Paramètres › Sécurité › Portail client : l'ancien reste valable 24 h, sans coupure."],
        "test-mailbox" => ["Les mails de {app} restent dans la boîte d'essai : aucune personne ne les reçoit, c'est voulu pour un essai."],
        "public-url-missing" => ["Sans adresse publique, mails et cartes Teams partent sans lien : personne ne peut ouvrir l'objet en un clic.", "Renseigner PUBLIC_URL dans le fichier .env (https://<hôte>:8443), puis redémarrer {app}."],
        "gatus-down" => ["{app} ne lit plus l'API de Gatus : les états des sondes sont inconnus.", "Gatus est arrêté, ou son adresse a changé : « Relire » dit si la lecture est revenue."],
        "ceph-status" => ["Ceph signale un problème : selon sa gravité, les données sont moins protégées."],
        "ceph-osd" or "ceph-slow-osd" or "ceph.bluestore_slow_op_alert" => ["Un OSD arrêté ou lent réduit la redondance et ralentit toutes les VM du pool."],
        "ceph-noout" or "ceph-noout-old" or "ceph-flags" => ["Un drapeau de pause resté posé empêche Ceph de rétablir la redondance."],
        "ceph-delete-allowed" => ["Tant qu'elle est permise, un pool Ceph se détruit d'une seule commande, avec tous ses disques."],
        "ceph-pool-quota" => ["Quand le quota d'un pool est atteint, Ceph refuse ses écritures : les VM du pool se figent."],
        "ceph-capacity" or "ceph-pool-sites" => ["Un pool presque plein ou mal placé perd sa protection : Ceph peut passer en lecture seule."],
        "ceph.recent_crash" => ["Des événements Ceph passés restent affichés : ils masquent les nouvelles alertes."],
        not null when check.StartsWith("ceph.", StringComparison.Ordinal) => ["Ceph signale une alerte active : la redondance des données peut être réduite."],
        "pbs-datastore-full" or "pbs-full-soon" => ["Un datastore plein fait échouer les sauvegardes suivantes."],
        "pbs-gc" or "pbs-job" => ["Un job PBS en échec : la place n'est pas rendue ou les sauvegardes ne sont plus vérifiées."],
        "pbs-access" => ["Le jeton du PBS n'a pas tous les droits : {app} ne voit qu'une partie des sauvegardes."],
        "pbs-size-drop" => ["Sauvegarde bien plus petite que la précédente : disque vide, VM cassée ou chiffrement."],
        "pbs-owner" => ["Des sauvegardes ont un autre propriétaire : le jeton ne peut ni les élaguer ni les restaurer."],
        BackupsMissing => ["Ces VM n'ont aucune sauvegarde programmée : une panne les perdrait."],
        NodeSshScriptRules.HealthCheck => ["Le script de la clé SSH est ancien : les gestes récents de {app} sur l'hôte échouent."],
        NodeStats or SdnAudit => ["Le jeton du datacenter manque de droits : une partie des informations reste invisible."],
        Certificate => ["Le certificat du nœud expire bientôt : navigateurs et clients refuseront la connexion."],
        _ => Modules.ModuleCatalog.HealthExplanation(check)
    };

    /// <summary>
    ///     Lines of the "Set up" window below the cause: the explanation from the core, otherwise the detail of the point: the window is never
    ///     without text. Empty only without an explanation or a detail; the window then keeps the title of the point.
    /// </summary>
    public static IReadOnlyList<string> ExplanationOrDetail(string? check, string? detail) =>
        Explanation(check) is { Count: > 0 } lines ? lines : string.IsNullOrWhiteSpace(detail) ? [] : [detail];

    private enum GoPlace
    {
        None, CephResume, BackupEnable, Infrastructure, NodeUpdates, NodeSetup, NodeNetwork, NodeStorage, NodeDisks, Storages, Ha, Tasks, Backups, BackupJob,
        Guest, FirstGuest, SdnApply, Maintenance, Rebalance, QemuRefresh, DiskMove, Governor, Ceph, CephAlerts, Pbs, PbsJobs, PbsRights, Link, Certificate, Certificates, PublicAddress, Mail, EntraTag
    }

    private static GoPlace GoKind(string check) => check switch
    {
        "dc-unreachable" or "entry-point" or "entry-point-single" or "pbs-unreachable" => GoPlace.Infrastructure,
        "node-reboot" => GoPlace.Maintenance,
        "host-versions" or "node-updates" => GoPlace.NodeUpdates,
        "sdn-pending" => GoPlace.SdnApply,
        "host-repo-none" or "host-repo-test" or "host-repo-enterprise" or "host-repos-differ" => GoPlace.NodeSetup,
        "host-clock" or "ceph.mon_clock_skew" => GoPlace.NodeSetup,
        "host-dns" or "host-dns-differ" => GoPlace.NodeSetup,
        Certificate => GoPlace.Certificate,
        WebCertificateSelfSigned or WebCertificateExpiry or NodeCertificateDefault => GoPlace.Certificates,
        PublicUrlMissing => GoPlace.PublicAddress,
        EntraAppShared => GoPlace.EntraTag,
        "test-mailbox" => GoPlace.Mail,
        "network-bridge-mtu" or "network-port-mtu" or "network-names" or "corosync-missing-link" => GoPlace.NodeNetwork,
        "pbs-storage-inactive" => GoPlace.NodeStorage,
        "disk-zfs" or "disk-smart" or "disk-wearout" or "disk-lvmthin-metadata" => GoPlace.NodeDisks,
        "storage-full" or "temp-storage-left" => GoPlace.Storages,
        "ha-error" or "ha-put-back" => GoPlace.Ha,
        "tasks-failed" => GoPlace.Tasks,
        "backups-late" or "backups-to-check" => GoPlace.Backups,
        "backup-job-disabled" => GoPlace.BackupEnable,
        "backup-fleecing" => GoPlace.BackupJob,
        "guest-left-off" or "vm-locked" or "replication-failed" or "replication-late" => GoPlace.Guest,
        "vm-duplicate-name" or BalloonRules.HealthCheck => GoPlace.FirstGuest,
        "node-ram" or "node-swap" or "node-ram-assigned" or "capacity-n1" or "capacity-ram-imbalance" => GoPlace.Rebalance,
        "capacity-not-relocatable" => GoPlace.DiskMove,
        "governor" => GoPlace.Governor,
        "vm-qemu-outdated" => GoPlace.QemuRefresh,
        "ceph-status" => GoPlace.Ceph,
        "ceph-noout" or "ceph-flags" => GoPlace.CephResume,
        "ceph-osd" or "ceph-slow-osd" or "ceph-capacity" or "ceph-pool-sites" or "ceph-pool-quota" or "ceph-delete-allowed" => GoPlace.Ceph,
        "ceph.recent_crash" or "ceph.bluestore_slow_op_alert" => GoPlace.CephAlerts,
        not null when check.StartsWith("ceph.", StringComparison.Ordinal) => GoPlace.Ceph,
        "pbs-datastore-full" or "pbs-full-soon" => GoPlace.Pbs,
        "pbs-gc" or "pbs-job" => GoPlace.PbsJobs,
        "pbs-access" => GoPlace.PbsRights,
        "pbs-owner" or "pbs-size-drop" or "automatic-tasks-waiting" => GoPlace.Link,
        _ => GoPlace.None
    };

    /// <summary>
    ///     Where the "Set up" of a point leads: exact page, tab or anchor, according to its link ("Leads to"), its object and the links of its
    ///     items (the datacenter, node or PBS are read from them, never recomputed). Null: the solution exists but the target cannot be read
    ///     (the button disappears).
    /// </summary>
    public static GoLink? GoTarget(string? check, string? link, string? subject, IEnumerable<string?> itemLinks, string? datacenterId = null)
    {
        var place = check is null ? GoPlace.None : GoKind(check);
        if (place == GoPlace.None)
            return null;
        var items = itemLinks.Where(l => l is not null).Select(l => l!).ToList();
        var dc = Dc(link) ?? items.Select(Dc).FirstOrDefault(d => d is not null) ?? datacenterId;
        var node = NodeOf(link, items, place is GoPlace.NodeDisks or GoPlace.Certificate ? subject : null, dc);
        var pbs = PbsOf(link);
        string? Dcs(string tail) => dc is null ? null : $"/datacenters/{dc}{tail}";
        string? Nodes(string tail) => node is null ? null : $"/datacenters/{node.Value.Dc}/nodes/{node.Value.Node}{tail}";
        (string? url, string hint) = place switch
        {
            // Certificate never accepted: straight to the form that shows it.
            GoPlace.Infrastructure when link is not null && link.StartsWith("/infrastructure?edit=", StringComparison.Ordinal) =>
                (link, "Infrastructure : comparez l'empreinte du certificat, puis épinglez-la"),
            GoPlace.Infrastructure => (link is not null && link.StartsWith("/pbs/", StringComparison.Ordinal) ? "/infrastructure?tab=pbs" : "/infrastructure",
                "Infrastructure : l'adresse et les URL de secours se corrigent là"),
            GoPlace.Maintenance => (node is null ? null : $"/tools?dc={node.Value.Dc}&tool={ToolIds.Maintenance}&choice={node.Value.Node}&ops={MaintenancePlanner.PresetReboot}",
                "Assistant de maintenance du nœud : évacuer, redémarrer, ramener les VM"),
            // Several late nodes (different versions): a single "The whole cluster" run, one node at a time.
            GoPlace.NodeUpdates when check == "host-versions" && dc is not null && items.Count > 1 =>
                (MaintenancePlanner.WizardPath(dc, MaintenancePlanner.ClusterChoice), "Assistant de maintenance, Tout le cluster : mettre à jour, un nœud à la fois"),
            GoPlace.NodeUpdates => (node is null ? null : MaintenancePlanner.WizardPath(node.Value.Dc, node.Value.Node, MaintenancePlanner.PresetUpdate),
                "Assistant de maintenance du nœud en retard : mettre à jour"),
            GoPlace.NodeSetup => (Nodes($"?action=setup&check={SetupCode(check!)}{SetupAnchor}"), "Fiche du nœud, Configurer l'hôte : dépôts, NTP, DNS"),
            GoPlace.SdnApply => (Dcs("?tab=" + AppLinks.SdnTab + "&action=apply"), "Onglet SDN : la fenêtre Appliquer"),
            GoPlace.Certificate => (Nodes("?action=renew"), "Fiche du nœud : Renouveler le certificat"),
            GoPlace.Certificates => ("/certificates", "Administration › Certificats"),
            GoPlace.PublicAddress => (PublicAddressRules.SettingsLink, "Paramètres › Sécurité : l'adresse de l'application"),
            GoPlace.EntraTag => (EntraTagLink, "Intégrations : la connexion à Entra ID, étiquette de l'installation"),
            GoPlace.Mail => ("/integrations?assistant=smtp", "Intégrations : l'assistant Messagerie"),
            GoPlace.NodeNetwork => (Nodes("?tab=network"), "Onglet Réseau du nœud"),
            GoPlace.NodeStorage => (Nodes("?tab=storage"), "Onglet Stockages du nœud"),
            GoPlace.NodeDisks => (Nodes("?tab=disks"), "Onglet Disques du nœud"),
            GoPlace.Storages => (Dcs("?tab=storages"), "Onglet Stockages du datacenter"),
            GoPlace.Ha => (Dcs("?tab=ha"), "Onglet HA du datacenter"),
            GoPlace.Tasks => (AppLinks.FailedTasks, "Page Tâches, les échecs"),
            GoPlace.Backups => (Dcs("?tab=backups"), "Onglet Sauvegardes du datacenter"),
            GoPlace.BackupJob => (Dcs("?tab=backups" + (string.IsNullOrEmpty(subject) ? "" : $"&job={Uri.EscapeDataString(subject)}&action=edit")),
                "Onglet Sauvegardes, la fenêtre de cette tâche"),
            GoPlace.BackupEnable => (dc is null || FirstJob(items) is not { } firstJob ? null : $"/datacenters/{dc}?tab=backups&job={Uri.EscapeDataString(firstJob)}&action=enable",
                "Onglet Sauvegardes : réactiver la première tâche désactivée"),
            GoPlace.Guest => (link is not null && GuestLink().IsMatch(link) ? link : null, "Fiche de la VM"),
            GoPlace.FirstGuest => (items.FirstOrDefault(l => GuestLink().IsMatch(l)) is { } first
                    ? first + (check == BalloonRules.HealthCheck ? "?action=balloon" : "?action=rename") + NextQuery(VmIds(items))
                    : null,
                check == BalloonRules.HealthCheck ? "Fiche de la première VM : RAM dynamique" : "Fiche de la première VM : à renommer"),
            GoPlace.Rebalance => (dc is null ? null : $"/tools?dc={dc}&tool={ToolIds.Rebalance}", "Outil Rééquilibrer la RAM"),
            GoPlace.DiskMove => (dc is null ? null : $"/tools?dc={dc}&tool={ToolIds.DiskMove}{VmsQuery(items)}", "Outil Déplacer les disques d'un stockage"),
            GoPlace.Governor => (dc is null ? null : $"/tools?dc={dc}&tool={ToolIds.CpuGovernor}", "Outil Profil CPU des hôtes"),
            GoPlace.QemuRefresh => (dc is null ? null : $"/tools?dc={dc}&tool={ToolIds.QemuRefresh}", "Outil Relancer les VM par migration à chaud"),
            GoPlace.Ceph => (Dcs("?tab=" + AppLinks.CephTab), "Page Ceph"),
            GoPlace.CephResume => (Dcs("?tab=" + AppLinks.CephTab + "&action=resume"), "Page Ceph : Terminer la maintenance"),
            GoPlace.CephAlerts => (Dcs("?tab=" + AppLinks.CephTab + "&action=events" + AlertsAnchor), "Page Ceph, Alertes : Effacer les événements passés"),
            GoPlace.Pbs => (pbs is null ? null : $"/pbs/{pbs}" + StoreAction(check, subject), "Fiche du PBS : élaguer, puis relancer le GC"),
            GoPlace.PbsJobs => (pbs is null ? null : check == "pbs-gc" && !string.IsNullOrEmpty(subject) ? $"/pbs/{pbs}" + StoreAction(check, subject) : $"/pbs/{pbs}?tab=jobs", "Onglet Jobs du PBS"),
            GoPlace.PbsRights => (pbs is null ? null : $"/pbs/{pbs}?rights=1", "Fiche du PBS, droits du jeton"),
            _ => (link, "Page du point")
        };
        return url is null ? null : new GoLink(url, hint);
    }

    /// <summary>
    ///     "&amp;next=102,103": the following VMs of a point with several VMs, which the page chains one by one once the action is done; empty
    ///     for a single VM.
    /// </summary>
    private static string NextQuery(IReadOnlyList<int> guests) =>
        guests.Count > 1 ? "&next=" + string.Join(',', guests.Skip(1).Select(n => n.ToString(CultureInfo.InvariantCulture))) : "";

    /// <summary>
    ///     Page of the next VM of a point with several VMs: "/datacenters/{dc}/vms/{n°}?action=…" with the rest of the list, or null when
    ///     "next" is empty or unreadable (the chain stops). Only digits are kept.
    /// </summary>
    public static string? NextGuestUrl(string datacenterId, string? action, string? next, IEnumerable<string>? taken = null)
    {
        if (string.IsNullOrEmpty(action) || string.IsNullOrWhiteSpace(next))
            return null;
        var ids = next.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => n.All(char.IsAsciiDigit)).ToList();
        if (ids.Count == 0)
            return null;
        var names = taken is null ? "" : string.Join(',', TakenNames(string.Join(',', taken)));
        return $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{ids[0]}?action={Uri.EscapeDataString(action)}"
            + (ids.Count > 1 ? "&next=" + string.Join(',', ids.Skip(1)) : "")
            + (names.Length > 0 ? "&taken=" + names : "");
    }

    /// <summary>
    ///     "&amp;taken=web-2,db-2": the names that the renaming chain has just given, not yet in the Proxmox list (which keeps the old name for
    ///     a few seconds): the next VM suggests none of them. Only valid VM names (letters, digits, dot, dash) are kept.
    /// </summary>
    public static IReadOnlyList<string> TakenNames(string? taken) =>
        TextRules.CommaList(taken)
            .Where(n => n.Length <= 63 && n.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"&amp;vms=114,115": the VMs of the point's items (links to their page), preselected in the tool; empty without VMs.</summary>
    private static string VmsQuery(IEnumerable<string> items)
    {
        var ids = items.Select(l => GuestLink().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Take(100).ToList();
        return ids.Count == 0 ? "" : "&vms=" + string.Join(',', ids);
    }

    /// <summary>"?store=…&amp;action=gc|prune": the datastore of the point and the action opened on arrival on the PBS sheet; empty without a datastore.</summary>
    private static string StoreAction(string? check, string? subject) => string.IsNullOrEmpty(subject) ? ""
        : $"?store={Uri.EscapeDataString(subject)}&action={(check == "pbs-gc" ? "gc" : "prune")}";

    /// <summary>Task ("job" parameter of the first item link that carries one).</summary>
    private static string? FirstJob(IEnumerable<string> items) => items.Select(l => JobQuery().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value is { } v ? Uri.UnescapeDataString(v) : null;

    [GeneratedRegex(@"[?&]job=([^&#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex JobQuery();

    /// <summary>"Set up the host" line of a host consistency check: repositories, NTP or DNS.</summary>
    private static string SetupCode(string check) => check switch
    {
        "host-clock" or "ceph.mon_clock_skew" => "clock",
        "host-dns" or "host-dns-differ" => "dns",
        _ => "repos"
    };

    /// <summary>Datacenter of a link: "/datacenters/{dc}…", or the "dc" parameter (inventory, reports, tools).</summary>
    private static string? Dc(string? link) => link is null ? null
        : DatacenterLink().Match(link) is { Success: true } m ? m.Groups[1].Value
        : DatacenterQuery().Match(link) is { Success: true } q ? q.Groups[1].Value : null;

    private static string? PbsOf(string? link) => link is not null && PbsLink().Match(link) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Node of the point: its link, otherwise the first item link that is one, otherwise the "nœud/objet" of the object (disks).</summary>
    private static (string Dc, string Node)? NodeOf(string? link, IEnumerable<string> items, string? subject, string? datacenter)
    {
        foreach (var candidate in new[] { link }.Concat(items))
        {
            if (candidate is not null && NodeLink().Match(candidate) is { Success: true } m)
                return (m.Groups[1].Value, m.Groups[2].Value);
        }

        if (subject is { Length: > 0 } && datacenter is { } dc && subject.Split('/')[0] is { Length: > 0 } name)
            return (dc, Uri.EscapeDataString(name));
        return null;
    }

    /// <summary>Numbers of the VMs mentioned by the items of a point ("/datacenters/{id}/vms/{n°}" links), without duplicates, in order.</summary>
    public static IReadOnlyList<int> VmIds(IEnumerable<string?> itemLinks) => itemLinks
        .Select(link => link is null ? null : GuestLink().Match(link))
        .Where(m => m is { Success: true })
        .Select(m => int.Parse(m!.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
        .Distinct().ToList();

    [GeneratedRegex(@"^/datacenters/[^/?#]+/vms/(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex GuestLink();

    [GeneratedRegex(@"^/datacenters/([^/?#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex DatacenterLink();

    [GeneratedRegex(@"^/[^?#]*\?(?:[^#]*&)?dc=([^&#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex DatacenterQuery();

    [GeneratedRegex(@"^/datacenters/([^/?#]+)/nodes/([^/?#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NodeLink();

    [GeneratedRegex(@"^/pbs/([^/?#]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PbsLink();
}
