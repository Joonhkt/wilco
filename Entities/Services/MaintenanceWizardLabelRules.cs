using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Labels and icons of the maintenance wizard: timeline, update modes, checks, actions on the whole cluster.</summary>
public static class MaintenanceWizardLabelRules
{
    /// <summary>
    ///     Verdict of the plan, ONE truth with the test and the "Run" button (never "It passes" in green, "Run"
    ///     greyed out and test "Blocked"). A check refuses: "Refused". Otherwise a refusal from the preview without a refusing check
    ///     (<paramref name="blocked" />: nothing to update, nothing to evacuate, another operation in progress): "Blocked", the reason stated. Otherwise
    ///     "It passes", with or without warnings.
    /// </summary>
    public static MaintenanceVerdict Verdict(string? blocked, int refused, int warned) =>
        refused > 0 ? MaintenanceVerdict.Refused
        : !string.IsNullOrWhiteSpace(blocked) ? MaintenanceVerdict.Blocked
        : warned > 0 ? MaintenanceVerdict.Warning
        : MaintenanceVerdict.Ok;

    /// <summary>
    ///     Subtitle of the "Migrated" group: at return, they come back to the node; without KVM on the node, they stay where
    ///     they are, the reason stated.
    /// </summary>
    public static string MigratedFate(string node, bool noKvm) =>
        noKvm ? T("au retour, elles restent où elles sont : KVM indisponible sur {0}", node) : T("au retour, elles reviennent sur {0}", node);

    /// <summary>Does the displayed test result already state the refusal <paramref name="blocked" /> in its title? (reason stated once)</summary>
    public static bool TestSaysIt(ClusterSimulationDto? simulation, string blocked) =>
        simulation is { Status: MaintenanceCheckStatus.Blocking } && !string.IsNullOrEmpty(blocked) && simulation.Summary.Contains(blocked, StringComparison.Ordinal);

    /// <summary>"VM" after a count ("3 + 8 VM", in English "3 + 8 VMs"): the plural of the language.</summary>
    public static string VmWord(long count) => Words.Of(count, T("VM"), T("VM@@pluriel"));

    /// <summary>Title of the verdict: the word of the test ("Blocked") when the preview refuses.</summary>
    public static string VerdictTitle(MaintenanceVerdict verdict) => verdict switch
    {
        MaintenanceVerdict.Refused => T("Refusé"),
        MaintenanceVerdict.Blocked => T("Bloqué"),
        MaintenanceVerdict.Warning => T("Ça passe, avec des avertissements"),
        _ => T("Ça passe")
    };

    /// <summary>Class and icon of the verdict: red for "Refused" as for "Blocked".</summary>
    public static (string Css, string Icon) VerdictLook(MaintenanceVerdict verdict) => verdict switch
    {
        MaintenanceVerdict.Refused or MaintenanceVerdict.Blocked => ("blocking", "bi-x-octagon-fill"),
        MaintenanceVerdict.Warning => ("warning", "bi-exclamation-triangle-fill"),
        _ => ("ok", "bi-check-circle-fill")
    };

    /// <summary>
    ///     Question about the shut-down VMs of a node: "of the host" (a single one), then the names, one per line, "and 3 others" last (never "and 1 other
    ///     and 2 others").
    /// </summary>
    public static string StoppedQuestion(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var question = T("Faut-il migrer les VM éteintes de l'hôte ?");
        var below = ObjectList.BelowCapped(names, 3);
        return below.StartsWith(ObjectList.Separator, StringComparison.Ordinal) ? question + below : $"{question} {below}";
    }

    /// <summary>Intro sentence of the choice: datacenter then server, according to the tool (maintenance, return of VMs, evacuation).</summary>
    public static string ChoiceLead(MaintenanceOperations? steps) => steps switch
    {
        null => T("Choisissez le datacenter, puis le serveur à mettre en maintenance."),
        MaintenancePlanner.ReturnOnly => T("Choisissez le datacenter, puis le serveur dont ramener les VM."),
        _ => T("Choisissez le datacenter, puis le serveur à vider.")
    };

    /// <summary>Subtitle of a datacenter in the list: "production · description".</summary>
    public static string DatacenterHint(DatacenterDto dc) =>
        ToolChoiceHints.Join(dc.Protection == DatacenterProtection.Production ? T("production") : T("test"), dc.Description);

    /// <summary>What a timeline operation does (tooltip).</summary>
    public static string Hint(MaintenanceOperations operation) => operation switch
    {
        MaintenanceOperations.Prepare => T("noout sur Ceph"),
        MaintenanceOperations.HaMaintenance =>
            T("maintenance HA du nœud (par la clé SSH de l'application, sinon commande ha-manager à lancer ; validée dès que le nœud est vu en maintenance)"),
        MaintenanceOperations.Evacuate => T("VM et conteneurs vers les autres nœuds, suivis jusqu'à la vraie fin"),
        MaintenanceOperations.Update => T("clé SSH, Semaphore, console Proxmox ou à la main ; paquets en attente avant / après"),
        MaintenanceOperations.Reboot => T("puis attente du retour du nœud"),
        MaintenanceOperations.Shutdown =>
            T("arrêt propre du nœud (shutdown) une fois vide ; l'opération attend son rallumage (IPMI, bouton), validé seul à son retour, puis contrôle et récupère"),
        MaintenanceOperations.Control => T("nœud en ligne (après « Arrêter » : rallumage attendu, validé seul), Ceph HEALTH_OK et PG active+clean, retrait de noout"),
        MaintenanceOperations.BackupHost =>
            T("copie de la configuration du nœud vers le PBS juste avant la mise à jour, seulement s'il y a des paquets, si la sauvegarde de l'hôte est réglée et sans copie récente ; en échec : réessayer ou continuer sans"),
        MaintenanceOperations.HaExit =>
            T("fin de la maintenance HA du nœud (par la clé SSH de l'application, sinon commande ha-manager à lancer ; validée toute seule dès que le nœud n'est plus vu en maintenance) ; la HA peut de nouveau y placer ses VM"),
        _ => T("retour des VM évacuées, redémarrage de celles éteintes (non bloquante)")
    };

    /// <summary>Icon of "Check", always done, at the head of the timeline.</summary>
    public const string VerifyIcon = "bi-list-check";

    /// <summary>
    ///     Icon of a subtask of a maintenance job (the same step icons as migration):
    ///     that of <see cref="StepIcon" />, the only step → icon mapping of the wizard timeline, of
    ///     "The operation" and of the running operation page. null: another tool, or a subtask that is not a timeline step.
    /// </summary>
    public static string? PhaseIcon(JobDto job, JobPhaseDto phase)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(phase);
        if (job.Tool != ToolIds.Maintenance)
            return null;
        var label = JobPhases.ShortLabel(phase);
        if (label == Messages.Maintenance_Op_Checks)
            return VerifyIcon;
        foreach (var operation in MaintenancePlanner.Columns.SelectMany(c => c))
        {
            if (MaintenancePlanner.Label(operation) == label)
                return StepIcon(operation);
        }

        return null;
    }

    /// <summary>Icon of a step of the step-by-step plan ("The operation"): the same, "Check" for the checks.</summary>
    public static string PlanIcon(MaintenanceOperations operation) => operation == MaintenanceOperations.None ? VerifyIcon : StepIcon(operation);

    /// <summary>Icon of the circle of a timeline operation.</summary>
    public static string StepIcon(MaintenanceOperations operation) => operation switch
    {
        MaintenanceOperations.Prepare => "bi-pause-circle-fill",
        MaintenanceOperations.HaMaintenance => "bi-cone-striped",
        MaintenanceOperations.Evacuate => "bi-box-arrow-right",
        MaintenanceOperations.Update => "bi-arrow-down-circle-fill",
        MaintenanceOperations.Reboot => "bi-arrow-clockwise",
        MaintenanceOperations.Shutdown => "bi-power",
        MaintenanceOperations.Control => "bi-clipboard-check",
        MaintenanceOperations.BackupHost => "bi-cloud-arrow-up",
        MaintenanceOperations.HaExit => "bi-cone",
        _ => "bi-box-arrow-in-left"
    };

    /// <summary>Tooltip of the planned manual actions: HA maintenance, update by hand, exit from HA maintenance.</summary>
    public static string ManualTitle(IReadOnlyList<MaintenanceOperations> manual) =>
        T("Actions manuelles (l'opération attend « C'est fait », ou constate seul que c'est fait) : ") + string.Join(Words.Semicolon, manual.Select(operation => operation switch
        {
            MaintenanceOperations.HaMaintenance => T("mise en maintenance HA du nœud (commande ha-manager, Proxmox ne l'expose pas dans son API ; validée seule dès que le nœud est vu en maintenance)"),
            MaintenanceOperations.Update => T("mise à jour du nœud à la main"),
            _ => T("sortie de maintenance HA (validée seule dès que le nœud n'est plus vu en maintenance)")
        }));

    /// <summary>Full name of an update mode.</summary>
    public static string ModeName(MaintenanceUpdateMode mode) => mode switch
    {
        MaintenanceUpdateMode.Ssh => T("Clé SSH de l'application"),
        MaintenanceUpdateMode.Semaphore => "Semaphore (Ansible)",
        MaintenanceUpdateMode.Console => T("Console Proxmox (comme le bouton « Upgrade »)"),
        _ => T("À la main")
    };

    /// <summary>Short name of an update mode ("Auto" choice).</summary>
    public static string ModeShort(MaintenanceUpdateMode mode) => mode switch
    {
        MaintenanceUpdateMode.Ssh => T("clé SSH"),
        MaintenanceUpdateMode.Semaphore => "Semaphore",
        MaintenanceUpdateMode.Console => T("console"),
        _ => T("à la main")
    };

    /// <summary>Choice of the update mode: "Auto" (first available) then each mode, greyed out if unavailable.</summary>
    public static IReadOnlyList<SelectOption<MaintenanceUpdateMode?>> ModeOptions(MaintenanceUpdateMode auto, IEnumerable<MaintenanceUpdateModeDto> modes) =>
    [
        new(null, T("{0} (auto)", ModeShort(auto))) { Hint = T("premier mode disponible : {0}", ModeName(auto)) },
        .. modes.Select(mode => new SelectOption<MaintenanceUpdateMode?>(mode.Mode, ModeName(mode.Mode))
        {
            Hint = mode.Available ? mode.Description : T("indisponible · {0}", mode.Description),
            Disabled = !mode.Available
        })
    ];

    /// <summary>Icon of a preview check.</summary>
    public static string CheckIcon(MaintenanceCheckStatus status) => status switch
    {
        MaintenanceCheckStatus.Ok => "bi-check-circle-fill",
        MaintenanceCheckStatus.Info => "bi-info-circle-fill",
        MaintenanceCheckStatus.Warning => "bi-exclamation-triangle-fill",
        _ => "bi-x-octagon-fill"
    };

    /// <summary>Class of a row of the cluster simulation.</summary>
    public static string SimulationClass(MaintenanceCheckStatus status) => status switch
    {
        MaintenanceCheckStatus.Blocking => "mw-sim-bad",
        MaintenanceCheckStatus.Warning => "mw-sim-warn",
        MaintenanceCheckStatus.Info => "mw-sim-info",
        _ => "mw-sim-ok"
    };

    /// <summary>Icon of a row of the cluster simulation.</summary>
    public static string SimulationIcon(MaintenanceCheckStatus status) => status switch
    {
        MaintenanceCheckStatus.Blocking => "bi-x-circle-fill",
        MaintenanceCheckStatus.Warning => "bi-exclamation-triangle-fill",
        MaintenanceCheckStatus.Info => "bi-info-circle-fill",
        _ => "bi-check-circle-fill"
    };

    /// <summary>What an action on the whole cluster does.</summary>
    public static string ClusterActionHint(ClusterMaintenanceAction action) => action switch
    {
        ClusterMaintenanceAction.Reboot => T("Vide chaque serveur, le redémarre, ramène les VM. Sans mise à jour"),
        ClusterMaintenanceAction.MoveOnly => T("Vide chaque serveur puis ramène ses VM. Ni mise à jour ni redémarrage"),
        _ => T("Vide chaque serveur, met à jour, redémarre si besoin, ramène les VM")
    };

    /// <summary>Subtitle of a cluster server according to the action: restart, empty, or update.</summary>
    public static string ClusterActionSub(ClusterMaintenanceAction action, ClusterUpdateNodeDto node) => action switch
    {
        ClusterMaintenanceAction.Reboot => RebootSub(node),
        ClusterMaintenanceAction.MoveOnly => node switch
        {
            { Online: false } => T("hors ligne"),
            { HaMaster: true } => T("à vider, en dernier (maître HA)"),
            _ => T("à vider")
        },
        _ => ClusterNodeSub(node)
    };

    /// <summary>Subtitle of a server to update: offline, unreadable, up to date, or packages and restart.</summary>
    public static string ClusterNodeSub(ClusterUpdateNodeDto node) =>
        !node.Online ? T("hors ligne")
        : node.Error is not null ? T("mises à jour illisibles")
        : node.UpToDate ? T("à jour, passé")
        : ToolChoiceHints.Join(node.Packages > 0 ? Words.N(node.Packages, T("paquet"), T("paquets")) : null,
            node.RebootRequired || node.KernelUpdatePending ? T("redémarrage") : null);

    /// <summary>Subtitle of a server to restart.</summary>
    public static string RebootSub(ClusterUpdateNodeDto node) => node switch
    {
        { Online: false } => T("hors ligne"),
        { Rebooted: true } => T("déjà redémarré : passé"),
        { HaMaster: true } => T("à redémarrer, en dernier (maître HA)"),
        _ => T("à redémarrer")
    };
}

/// <summary>Verdict of a node's maintenance plan (<see cref="MaintenanceWizardLabelRules.Verdict" />).</summary>
public enum MaintenanceVerdict
{
    /// <summary>It passes.</summary>
    Ok,

    /// <summary>It passes, with warnings.</summary>
    Warning,

    /// <summary>A check refuses the launch.</summary>
    Refused,

    /// <summary>The preview refuses the launch without a refusing check (nothing to do, another operation in progress).</summary>
    Blocked
}
