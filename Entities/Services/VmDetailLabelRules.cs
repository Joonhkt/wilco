using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Labels, icons and tooltips of a VM page (header, lock banner, power buttons, CLI help).</summary>
public static class VmDetailLabelRules
{
    /// <summary>The target named in a confirmation: "VM 213 "compta2" on pve1" (CT for a container).</summary>
    public static string Scope(GuestSummary g) => T("{0} {1} « {2} » sur {3}", g.Type == GuestType.Lxc ? "CT" : "VM", g.VmId, g.Name, g.Node);

    /// <summary>
    ///     Why "Detect" (Services) and "Read again" (Software) show nothing: the disabled QEMU agent of a running VM, or the
    ///     reason of the last reading (agent not responding); null: nothing to say (VM stopped, container, reading without error).
    /// </summary>
    public static string? ReadCause(GuestType type, bool running, bool? agent, string? error) =>
        !running ? null
        : type == GuestType.Qemu && agent != true ? T("Agent QEMU désactivé : sans lui, rien ne se lit (onglet Services).")
        : string.IsNullOrWhiteSpace(error) ? null
        : error;

    /// <summary>Tooltip of the state badge: since when the VM has been running, and the current Proxmox lock.</summary>
    public static string StateTitle(GuestSummary g, string? status, string? lockLabel)
    {
        var state = GuestFacts.StatusLabel(status);
        var title = status == "running" && g.UptimeSeconds > 0 ? T("{0} depuis {1}", state, DisplayFormat.Uptime(g.UptimeSeconds)) : state;
        title = TextRules.Capitalize(title);
        return lockLabel is null ? title : $"{title} · {lockLabel}";
    }

    /// <summary>Icon of the lock banner, from the Proxmox lock or the type of the task occupying the VM.</summary>
    public static string LockIcon(string? lockName, string? taskType) => (lockName, taskType) switch
    {
        ("backup", _) or (_, "vzdump") => "bi-archive",
        ("migrate", _) or (_, "qmigrate" or "vzmigrate" or "hamigrate") => "bi-arrow-left-right",
        (_, "qmmove" or "move_volume") => "bi-device-hdd",
        ("snapshot" or "snapshot-delete" or "rollback", _) => "bi-camera",
        _ => "bi-hourglass-split"
    };

    /// <summary>Color of the Backups tab badge according to the age of the last one: <c>ok</c>, <c>warning</c>, <c>critical</c>.</summary>
    public static string BackupTone(HealthSeverity? age) => age switch
    {
        HealthSeverity.Critical => "critical",
        HealthSeverity.Warning => "warning",
        _ => "ok"
    };

    /// <summary>
    ///     Tooltip of the backups badge: the last successful one and the thresholds, or the absence of a backup ("of the container" for a
    ///     <paramref name="container" />).
    /// </summary>
    public static string BackupTitle(DateTimeOffset? last, double warningHours, double criticalHours, bool container = false) => last is { } at
        ? T("Dernière sauvegarde réussie : {0} (verte ; orange après {1:0} h, rouge après {2:0} h, seuils des Paramètres)", DisplayFormat.DateTime(at), warningHours, criticalHours)
        : container
            ? T("Aucune sauvegarde de ce conteneur sur les stockages de son nœud")
            : T("Aucune sauvegarde de cette VM sur les stockages de son nœud");

    /// <summary>Why no backup is expected for this VM (grey badge).</summary>
    public static string NotExpectedTitle(GuestPlanState state) => state switch
    {
        GuestPlanState.Template => T("Modèle : pas de sauvegarde attendue"),
        GuestPlanState.Pbs => T("Serveur PBS : pas de sauvegarde attendue"),
        GuestPlanState.TestVm => T("VM de test (préfixe écarté de la couverture) : pas de sauvegarde attendue"),
        GuestPlanState.Stopped => T("Arrêtée, dans aucune sauvegarde programmée : pas de sauvegarde attendue"),
        _ => T("Hors sauvegarde par son tag : pas de sauvegarde attendue")
    };

    /// <summary>"CLI equivalent" of the page: qm / pct command and its effect.</summary>
    public static IReadOnlyList<(string, string)> CliCommands(GuestType? type, string? node, int vmId)
    {
        var tool = type == GuestType.Lxc ? "pct" : "qm";
        var path = type == GuestType.Lxc ? "lxc" : "qemu";
        node ??= $"<{T("nœud")}>";
        return
        [
            ($"{tool} config {vmId}", T("Configuration (CPU, RAM, disques, réseau).")),
            ($"{tool} status {vmId} --verbose", T("État courant, RAM utilisée, HA.")),
            ($"{tool} start|shutdown|reboot|stop {vmId}", T("Cycle de vie (arrêt propre : --timeout 180).")),
            ($"pvesh get /nodes/{node}/{path}/{vmId}/rrddata --timeframe hour", T("Métriques CPU / RAM / disque / réseau des graphiques."))
        ];
    }

    /// <summary>
    ///     Tooltip of a power button: lock, power task in progress, read-only, or action impossible in the current state;
    ///     null: the button's help.
    /// </summary>
    /// <param name="action">Power button.</param>
    /// <param name="locked">VM locked.</param>
    /// <param name="powerTaskType">Type of the power task shown; null: none.</param>
    /// <param name="viewingAs">"View as" mode (read-only).</param>
    /// <param name="guest">VM page; null: not read.</param>
    public static string? PowerTitle(PowerAction action, bool locked, string? powerTaskType, bool viewingAs, GuestDetailDto? guest) =>
        locked ? GuestLockRules.Tooltip
        : powerTaskType is not null && !GuestSheetRules.AllowedDuringPowerTask(action) ? TextRules.Capitalize(GuestSheetRules.PowerTaskLabel(powerTaskType))
        : viewingAs ? T("Lecture seule (voir comme)")
        : guest?.AllowedActions.Contains(action) == true ? null
        : GuestSheetRules.PowerBlocker(action, guest is { } g ? GuestFacts.EffectiveStatus(g.Summary.Status, g.QmpStatus) : null, guest?.Summary.IsTemplate == true);

    /// <summary>First IPv4 address (to prefill "Connect to Docker"); empty without an address.</summary>
    public static string FirstIpv4(IEnumerable<GuestIpAddress> addresses) =>
        addresses.Select(a => a.Address).FirstOrDefault(a => a.Contains('.', StringComparison.Ordinal)) ?? "";
}
