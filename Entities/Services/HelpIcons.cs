using Entities.Constants;

namespace Entities.Services;

/// <summary>
///     Icons of the help table of contents (tiles of the pages and of the "Where to start" steps): one Bootstrap icon per page of docs/,
///     the same as the sidebar or palette entry that opens the described screen when there is one. A step to an anchor may have its own
///     ("labo#mon-labo"). Every page of the table of contents has its icon (checked by a test).
/// </summary>
public static class HelpIcons
{
    /// <summary>Icon of a page without a dedicated icon.</summary>
    public const string Default = "bi-file-earmark-text";

    // Pages from here, then the help of the module pages (Entities/Modules: the icon of the page).
    private static readonly Dictionary<string, string> _Pages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Home of each help: the icon of the space, as in the sidebar selector.
        ["espace-infrastructure"] = SpaceIcon(Spaces.Infrastructure),
        ["espace-labo"] = SpaceIcon(Spaces.Labo),
        ["espace-clients"] = SpaceIcon(Spaces.Clients),
        ["modeles-applications"] = "bi-box-arrow-down",
        // Infrastructure: setting up.
        ["installation"] = "bi-rocket-takeoff-fill",
        ["premiers-pas"] = "bi-compass-fill",
        ["securite"] = "bi-shield-lock-fill",
        ["droits"] = "bi-person-badge-fill",
        ["parametres"] = "bi-sliders",
        ["integrations"] = "bi-plug-fill",
        // Infrastructure : utiliser.
        ["dashboard"] = "bi-speedometer2",
        ["datacenters"] = "bi-buildings-fill",
        ["pilotage"] = "bi-bar-chart-fill",
        ["sante"] = "bi-heart-pulse-fill",
        ["inventaire"] = "bi-hdd-stack-fill",
        ["creer-une-vm"] = "bi-plus-square-fill",
        ["docker"] = "bi-box-seam-fill",
        ["journaux"] = "bi-journals",
        ["fiche-vm"] = "bi-terminal-fill",
        ["outils"] = "bi-tools",
        ["rapports"] = "bi-clipboard-data-fill",
        ["reseau"] = "bi-diagram-2-fill",
        ["reverse-proxy"] = "bi-signpost-split-fill",
        ["ceph"] = "bi-diagram-3-fill",
        ["pbs"] = "bi-archive-fill",
        ["taches-audit"] = "bi-list-check",
        ["liens-proxmox"] = "bi-link-45deg",
        // Infrastructure: when something goes wrong.
        ["depannage"] = "bi-life-preserver",
        ["secours"] = "bi-safe-fill",
        ["developpement"] = "bi-code-slash",
        // Lab and Customers.
        ["labo"] = "bi-book-fill",
        ["labo-mcp"] = "bi-robot",
        ["mcp-outils"] = "bi-grid-3x3-gap",
        ["mcp-changelog"] = "bi-journal-text",
        ["labo-admin"] = "bi-gear-fill",
        ["clients"] = "bi-book-fill",
        ["clients-admin"] = "bi-gear-fill",
        // For everyone.
        ["fonctions"] = "bi-list-ul",
        ["navigation"] = "bi-keyboard-fill",
        ["compte"] = "bi-person-circle",
        ["themes"] = "bi-palette",
        ["numeros"] = "bi-hash",
        ["configuration"] = "bi-box-arrow-in-down",
        ["etat-wilco"] = "bi-diagram-3",
        ["architecture"] = "bi-diagram-2",
        ["metriques"] = "bi-activity"
    }.Concat(Modules.ModuleCatalog.Pages.Concat(Modules.ModuleCatalog.AdministrationPages.Select(a => a.Page)).Where(p => p.Help is not null)
        .Select(p => KeyValuePair.Create(p.Help!, p.Icon))).DistinctBy(p => p.Key).ToDictionary(StringComparer.Ordinal);

    /// <summary>"Where to start" steps that target an anchor of a guide: the icon of the described screen.</summary>
    private static readonly Dictionary<string, string> _Anchors = new(StringComparer.Ordinal)
    {
        ["labo#mon-labo"] = "bi-grid-fill",
        ["labo#creer-un-environnement"] = "bi-plus-square-fill",
        ["labo#se-connecter"] = "bi-display-fill",
        ["labo#snapshots-perso"] = "bi-camera-fill",
        ["clients#laccueil"] = "bi-house-fill",
        ["clients#la-fiche-dun-client"] = "bi-person-vcard-fill",
        ["clients#acces-rapides"] = "bi-box-arrow-up-right",
        ["clients#operations"] = "bi-play-circle-fill",
        ["clients#historique"] = "bi-clock-history",
        ["clients#reproduire-au-labo"] = "bi-eyedropper"
    };

    /// <summary>Pages that have a dedicated icon.</summary>
    public static IReadOnlyCollection<string> Pages => _Pages.Keys;

    /// <summary>Icon of a page, or of an anchor of the page when it has one; otherwise <see cref="Default" />.</summary>
    public static string Of(string slug, string? anchor = null) =>
        anchor is not null && _Anchors.TryGetValue($"{slug}#{anchor}", out var icon) ? icon : _Pages.GetValueOrDefault(slug, Default);

    /// <summary>Icon of a space: that of the sidebar selector.</summary>
    public static string SpaceIcon(string space) => space switch
    {
        Spaces.Labo => "bi-eyedropper",
        Spaces.Clients => "bi-buildings",
        _ => "bi-hdd-rack"
    };
}
