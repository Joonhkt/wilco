namespace Entities.Services;

/// <summary>
///     Plain-language texts of a node service (Services tab): Proxmox returns the description in English and the raw systemd states
///     ("active", "enabled"). Dictionary of the Proxmox services and common states; the rest is shown as is.
/// </summary>
public static class NodeServiceText
{
    private static readonly Dictionary<string, string> _Descriptions = new(StringComparer.Ordinal)
    {
        ["pve-cluster"] = "Le système de fichiers du cluster Proxmox VE",
        ["corosync"] = "Moteur de cluster Corosync",
        ["pvedaemon"] = "Démon de l'API Proxmox VE",
        ["pveproxy"] = "Serveur mandataire de l'API Proxmox VE",
        ["pvestatd"] = "Démon d'état Proxmox VE",
        ["pve-firewall"] = "Pare-feu Proxmox VE",
        ["pvefw-logger"] = "Journal du pare-feu Proxmox VE",
        ["pve-ha-crm"] = "Gestionnaire HA du cluster (CRM)",
        ["pve-ha-lrm"] = "Gestionnaire HA local (LRM)",
        ["pvescheduler"] = "Planificateur Proxmox VE",
        ["spiceproxy"] = "Serveur mandataire SPICE",
        ["qmeventd"] = "Démon d'événements Qemu",
        ["sshd"] = "Serveur SSH",
        ["cron"] = "Tâches planifiées (cron)",
        ["chrony"] = "Synchronisation de l'heure (chrony)",
        ["systemd-timesyncd"] = "Synchronisation de l'heure (systemd)",
        ["syslog"] = "Journal du système",
        ["systemd-journald"] = "Journal du système",
        ["lxcfs"] = "Système de fichiers des conteneurs LXC",
        ["watchdog-mux"] = "Chien de garde Proxmox VE",
        ["postfix"] = "Serveur de courrier Postfix"
    };

    /// <summary>French description of a known service; null if it is not in the dictionary (Proxmox's one is kept).</summary>
    public static string? Description(string? name) => name is not null && _Descriptions.TryGetValue(name, out var text) ? text : null;

    /// <summary>Common systemd state (active-state or unit-state) in French; the raw value if it is not a common one.</summary>
    public static string State(string? state) => state switch
    {
        "active" => "actif",
        "inactive" => "inactif",
        "failed" => "en échec",
        "activating" => "en démarrage",
        "deactivating" => "arrêt",
        "enabled" or "enabled-runtime" => "activé",
        "disabled" => "désactivé",
        "masked" => "masqué par systemd",
        "static" => "statique",
        "not-found" => "introuvable",
        null => "",
        _ => state
    };
}
