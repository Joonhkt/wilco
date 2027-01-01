namespace Entities.Services;

/// <summary>
///     Help page of the open screen ("?" button of the header): the screen address (without parameters) gives the slug of docs/{slug}.md
///     that describes it, or null when no page matches (help home, screen without a dedicated page). Pure core: the coverage test goes
///     through all the "@page" routes of the application.
/// </summary>
public static class HelpRoutes
{
    /// <summary>Help page of this address ("/fr/vm/web", "/health?x=1"), or null.</summary>
    public static string? SlugOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;
        var path = address;
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
            path = path[..cut];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(s => s.ToLowerInvariant()).ToArray();
        if (segments.Length == 0)
            return "dashboard";

        // Page of a VM or a host (and its stats page, "…/stats"): /{datacenter}/vm/{nom}, /{datacenter}/host/{nom}, /datacenters/{id}/vms/{vmid}; list: /{dc}/inventory.
        if ((segments.Length == 3 || segments is [_, _, _, "stats"]) && segments[1] is "vm" or "host" && segments[0] is not ("lab" or "clients"))
            return "fiche-vm";
        if (segments.Length == 4 && segments[0] == "datacenters" && segments[2] == "vms")
            return "fiche-vm";
        if (segments.Length == 2 && segments[1] == "inventory")
            return "inventaire";

        return segments[0] switch
        {
            "infrastructure" => "espace-infrastructure",
            "inventory" => "inventaire",
            "tools" when segments.Length >= 2 && segments[1] == "app-templates" => "modeles-applications",
            "vm-console" => "fiche-vm",
            "datacenters" when segments.Length >= 3 && segments[2] == "sdn" => "reseau",
            "datacenters" when segments.Length >= 3 && segments[2] == "ceph" => "ceph",
            "datacenters" => "datacenters",
            "ceph" => "ceph",
            "docker" => "docker",
            "pbs" => "pbs",
            "health" => "sante",
            "tasks" or "jobs" or "operations" or "audit" or "trash" => "taches-audit",
            "arming" => "securite",
            "tools" or "updates-packages" => "outils",
            "reports" => "rapports",
            "links" => "liens-proxmox",
            "reverse-proxy" => "reverse-proxy",
            "integrations" => "integrations",
            "configuration" => "configuration",
            "wilco-state" => "etat-wilco",
            "settings" or "administration" or "modules" => "parametres",
            "certificates" => "securite",
            "rights" => "droits",
            "account" => "compte",
            "lab" when segments.Length >= 2 && segments[1] is "settings" or "templates" or "all" => "labo-admin",
            "lab" => "labo",
            "clients" when segments.Length >= 2 && segments[1] is "registry" or "catalog" or "new" => "clients-admin",
            "clients" or "client-console" => "clients",
            _ => Modules.ModuleCatalog.Page("/" + segments[0])?.Help
        };
    }
}
