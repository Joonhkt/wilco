namespace Wilco.Api.Services;

/// <summary>
///     Settings of the Clients space of the demo and the tests: the catalog has no default template, environment or channel
///     name; these are the names of the fake Semaphore, the fake Terrakube and the fake services (the Semaphore variables of the fake keep
///     the catalog defaults: "app_version", "app_url", "units").
/// </summary>
internal static class ClientDemoSettings
{
    public static IReadOnlyDictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["clients.datacenters"] = "Metz",
        ["clients.versions.canaux"] = "Stable:gray:1;Bêta:orange:2",
        ["clients.maj.modele"] = "Mettre à jour",
        ["clients.operateur.template-relance"] = "Relancer les services",
        ["clients.operateur.template-vpn"] = "Relancer le tunnel VPN",
        ["clients.controles.template-vpn"] = "Contrôler le tunnel VPN",
        ["clients.controles.template-pare-feu"] = "Lire les règles du pare-feu",
        ["clients.controles.template-restauration"] = "Essai de restauration",
        ["clients.controles.environnement-modele"] = ".reference",
        ["clients.controles.variables-ignorees"] =
            "client_*,pool,vlan,vms,app_version,app_url,units,public_ips,nat_rules,whitelist,vpn_*,maintenance_window,contacts",
        ["clients.deploiement.environnement"] = ".regles",
        ["clients.reseau.template-semaphore"] = "Réseau d'un environnement",
        ["clients.reseau.organisation-terrakube"] = "demo",
        ["clients.reseau.modele-terrakube"] = "Plan, approbation, application",
        ["clients.paquets.template-semaphore"] = "Installer un paquet",
        ["clients.paquets.template-verification"] = "Contrôler un paquet",
        ["clients.controles.familles-services"] = "API=api;Base=mariadb,mysql,sql,base,db;Web=app,web,http"
    };
}
