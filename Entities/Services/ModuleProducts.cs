using Entities.Localization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A product: <c>Id</c> is what the module says of itself, <c>Page</c> the page of the application that shows what it manages, when there is one.</summary>
public sealed record ModuleProduct(string Id, string Name, string Icon, string Family, string Does, ModuleProductPage? Page = null);

public sealed record ModuleProductPage(string Address, string Title);

/// <summary>Products that have a module, by family: a name and an icon, never a right.</summary>
public static class ModuleProducts
{
    public const string Docker = "docker";
    private static readonly string[] _Base = ["proxmox", "pbs", Docker];

    private static readonly PerLanguage<IReadOnlyList<ModuleProduct>> _All = new(() =>
    [
        new("proxmox", "Proxmox", "bi-hdd-rack", T("Hyperviseur"), T("Nœuds, VM et conteneurs"), new ModuleProductPage("/datacenters", T("Datacenters"))),
        new("pbs", "PBS", "bi-archive", T("Sauvegarde"), T("Sauvegardes"), new ModuleProductPage("/pbs", "PBS")),
        new(Docker, "Docker", "bi-box-seam", T("Conteneurs"), T("Piles et conteneurs"), new ModuleProductPage("/docker", "Docker")),
        new("haproxy", "HAProxy", "bi-signpost-split", T("Proxy"), T("Sites et certificats"), new ModuleProductPage("/reverse-proxy", T("Reverse proxy"))),
        new("traefik", "Traefik", "bi-sign-turn-right", T("Proxy"), T("Sites et certificats"), new ModuleProductPage("/reverse-proxy", T("Reverse proxy"))),
        new("pfsense", "pfSense", "bi-bricks", T("Pare-feu, réseau"), T("Règles et tunnels")),
        new("stormshield", "Stormshield", "bi-shield-lock", T("Pare-feu, réseau"), T("Règles et tunnels")),
        new("strongswan", "strongSwan", "bi-key", T("Pare-feu, réseau"), T("Tunnels")),
        new("unifi", "UniFi", "bi-wifi", T("Pare-feu, réseau"), T("Wi-Fi et switchs")),
        new("semaphore", "Semaphore", "bi-play-circle", T("Automatisation"), T("Modèles et tâches")),
        new("terrakube", "Terrakube", "bi-layers", T("Automatisation"), T("Plans OpenTofu")),
        new("guacamole", "Guacamole", "bi-display", T("Accès"), T("Bureaux à distance")),
        new("uptime-kuma", "Uptime Kuma", "bi-activity", T("Supervision"), T("Sondes")),
        new("gatus", "Gatus", "bi-heart-pulse", T("Supervision"), T("Sondes")),
        new("prometheus", "Prometheus", "bi-graph-up", T("Supervision"), T("Mesures")),
        new("loki", "Loki", "bi-journal-text", T("Supervision"), T("Journaux")),
        new("grafana", "Grafana", "bi-bar-chart", T("Supervision"), T("Tableaux")),
        Other
    ]);

    public static IReadOnlyList<ModuleProduct> All => _All.Value;

    /// <summary>A module made by somebody else: picked as null.</summary>
    public static ModuleProduct Other => new("", T("Un autre module"), "bi-plugin", T("Autre"), T("Fait par quelqu'un d'autre"));

    public static ModuleProduct Of(string? id) => All.FirstOrDefault(p => p.Id == id) ?? Other;

    public static ModuleProduct Of(ModuleDto module) => Of(module.Picked ?? module.Product);

    /// <summary>Installed with the application, or picked as such and not installed from the page.</summary>
    public static bool IsBase(ModuleDto module) => module.DockerPlace is null && module.Invitation is null && _Base.Contains(module.Picked);
}
