using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>Group of the "Advanced" screen of a token's rights: title and domains (<see cref="ApiTokenScopes.Domains" />).</summary>
public sealed record ApiTokenRightsGroup(string Title, IReadOnlyList<string> Domains);

/// <summary>Labels of the rights of an API token: domains, tools, groups of the "Advanced" screen.</summary>
public static class ApiTokenRightsLabels
{
    public static IReadOnlyList<ApiTokenRightsGroup> Groups =>
    [
        new(Text.T("Infrastructure"), ["nodes", "datacenters", "tasks", "vms", "docker", "updates", ApiTokenScopes.Commands, ApiTokenScopes.Apps, "backups"]),
        new(Text.T("Outils, un par un"), [ApiTokenScopes.Tools]),
        new(Text.T("Planificateurs et rapports"), ["planners"]),
        new(Text.T("Réglages et autres"), ["settings", "labo", "clients", "audit", "integrations", "pilotage", "rights", "metrics"])
    ];

    public static string Domain(string id) => ApiTokenScopes.DomainLabel(id);

    public static string Tool(string id) => id switch
    {
        ToolIds.Maintenance => Text.T("Maintenance d'un nœud"),
        ToolIds.Evacuate => Text.T("Évacuer un nœud"),
        ToolIds.ReturnGuests => Text.T("Réintégrer un nœud"),
        ToolIds.Rebalance => Text.T("Rééquilibrer la RAM"),
        ToolIds.QemuRefresh => Text.T("Relancer les VM par migration à chaud"),
        ToolIds.DiskMove => Text.T("Déplacer les disques d'un stockage"),
        ToolIds.Onboot => Text.T("Aligner le démarrage automatique"),
        ToolIds.Ha => Text.T("Mettre les VM sous HA"),
        ToolIds.OsType => Text.T("Corriger le système des VM Linux"),
        ToolIds.CloudInit => Text.T("Corriger le lecteur cloud-init"),
        ToolIds.CephSetup => Text.T("Configurer Ceph"),
        ToolIds.CpuGovernor => Text.T("Profil CPU des hôtes"),
        ToolIds.SubscriptionNag => Text.T("Bandeau d'abonnement"),
        _ => id
    };

    /// <summary>Label of a right (<c>domaine:r</c>, <c>tool.x:w</c>) without its level.</summary>
    public static string Target(string grant)
    {
        // Right without a level ("inventaire"): named as is, the token screen does not crash.
        var level = grant.LastIndexOf(':');
        var target = level < 0 ? grant : grant[..level];
        return target.StartsWith(ApiTokenScopes.ToolPrefix, StringComparison.Ordinal) ? Tool(target[ApiTokenScopes.ToolPrefix.Length..]) : Domain(target);
    }

    public static bool IsWrite(string grant) => grant.EndsWith(":w", StringComparison.Ordinal);
}
