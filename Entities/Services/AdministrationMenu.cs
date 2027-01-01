using Entities.Constants;
using Entities.Localization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A tab of an administration page that the Ctrl+K palette also offers ("PBS servers", "API tokens"…).</summary>
/// <param name="Label">Label in the palette.</param>
/// <param name="Href">Address of the tab (page and <c>tab</c> parameter).</param>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Hint">Gray hint in the palette.</param>
/// <param name="ShortLabel">Short label for the shortcuts of the Administration page (the page is already named); null: <paramref name="Label" />.</param>
/// <param name="Keywords">Natural words searched by the palette without being displayed ("token", "api key").</param>
public sealed record AdministrationShortcut(string Label, string Href, string Icon, string Hint, string? ShortLabel = null, string? Keywords = null);

/// <summary>A page of the Administration menu.</summary>
/// <param name="Label">Menu label, reused by the breadcrumb and the palette.</param>
/// <param name="Href">Address of the page (without parameters): its sub-addresses activate it too.</param>
/// <param name="Icon">Bootstrap icon.</param>
/// <param name="Roles">Set of roles (<see cref="UserRoles" />) that opens the page: the one of its <c>[Authorize]</c>.</param>
/// <param name="Hint">Palette hint.</param>
/// <param name="Shortcuts">Tabs of the page also offered by the palette.</param>
/// <param name="Keywords">Natural words searched by the palette without being displayed.</param>
public sealed record AdministrationEntry(
    string Label,
    string Href,
    string Icon,
    string Roles,
    string Hint,
    IReadOnlyList<AdministrationShortcut>? Shortcuts = null,
    string? Keywords = null);

/// <summary>A group of the Administration menu: a title and its pages.</summary>
public sealed record AdministrationGroup(string Label, IReadOnlyList<AdministrationEntry> Entries);

/// <summary>
///     The menu of the Administration page (to the left of the content of administration pages), in the intended order: Settings, Infra,
///     Rights, Log. A single description, read by the Administration layout (menu), the sidebar (Administration button, landing page),
///     the breadcrumb and the Ctrl+K palette. Adding an administration page = one entry here (and the Administration layout on the
///     page, through the <c>_Imports.razor</c> of its folder).
/// </summary>
public static class AdministrationMenu
{
    /// <summary>
    ///     Address of the Administration page: the key figures of each allowed page (tiles, shortcuts, "To handle", latest
    ///     changes); with a single allowed page, it opens that page directly.
    /// </summary>
    public const string BasePath = "/administration";

    /// <summary>Groups and pages, in menu order.</summary>
    public static IReadOnlyList<AdministrationGroup> Groups => _Groups.Value;

    private static readonly PerLanguage<IReadOnlyList<AdministrationGroup>> _Groups = new(() => WithModules(
    [
        new(Messages.Administration_Group_Settings,
        [
            // Also open to "Set the costs": the page is then reduced to the Steering group.
            new(Messages.Administration_Settings, "/settings", "bi-toggles", UserRoles.OpenSettings, Messages.Palette_Settings_Hint,
                Keywords: Messages.Palette_Settings_Keywords),
            new(Messages.Administration_Integrations, "/integrations", "bi-plug", UserRoles.ManageIntegrations, Messages.Palette_Integrations_Hint,
                [
                    new(Messages.Palette_Notifications, "/integrations?tab=journal", "bi-envelope-paper", Messages.Palette_Notifications_Hint,
                        Messages.Menu_Shortcut_Notifications, Messages.Palette_Notifications_Keywords)
                ], Messages.Palette_Integrations_Keywords),
            new(Messages.Administration_Modules, OpenModules.Pages, "bi-boxes", UserRoles.ManageSettings, Messages.Administration_Modules_Hint,
                Keywords: Messages.Administration_Modules_Keywords)
        ]),
        new(Messages.Administration_Group_Infra,
        [
            new(Messages.Administration_Datacenters, "/infrastructure", "bi-database-gear", UserRoles.ManageDatacenters, Messages.Administration_Datacenters_Hint,
            [
                new(Messages.Palette_PbsServers, "/infrastructure?tab=pbs", "bi-archive", Messages.Palette_PbsServers_Hint, Messages.Menu_Shortcut_Pbs,
                    Messages.Palette_PbsServers_Keywords),
                new(Messages.Palette_Tokens, "/infrastructure?tab=token", "bi-key", Messages.Palette_Tokens_Hint, Messages.Menu_Shortcut_Tokens,
                    Messages.Palette_Tokens_Keywords)
            ], Messages.Palette_Datacenters_Keywords),
            // Admin infra seulement.
            new(Messages.Administration_Certificates, "/certificates", "bi-shield-lock", UserRoles.ManageCertificates, Messages.Administration_Certificates_Hint,
                Keywords: Messages.Palette_Certificates_Keywords),
            // Core, database, portal and connectors in one diagram, read-only (infrastructure admins).
            new(Messages.Administration_WilcoState, "/wilco-state", "bi-diagram-3", UserRoles.ReadWilcoState, Messages.Administration_WilcoState_Hint)
        ]),
        new(Messages.Administration_Group_Rights,
        [
            // Page also open to those who can only "view as": read-only, to choose the person.
            new(Messages.Administration_Rights, "/rights", "bi-person-lock", UserRoles.ReadAccounts, Messages.Palette_Rights_Hint,
                Keywords: Messages.Palette_Rights_Keywords)
        ]),
        new(Messages.Administration_Group_Configuration,
        [
            // Administrator only: export and import of the configuration.
            new(Messages.Administration_Configuration, "/configuration", "bi-box-arrow-in-down", UserRoles.TransferConfiguration,
                Messages.Administration_Configuration_Hint)
        ]),
        new(Messages.Administration_Group_Log,
        [
            new(Messages.Administration_Audit, "/audit", "bi-journal-text", UserRoles.ReadAudit, Messages.Palette_Audit_Hint,
                Keywords: Messages.Palette_Audit_Keywords),
            // Recycle bin: open to anyone who can delete one of the objects that go through it; each item filtered by that right.
            new(Messages.Administration_Trash, "/trash", "bi-trash", UserRoles.OpenTrash, Messages.Administration_Trash_Hint,
                Keywords: Messages.Administration_Trash_Keywords)
        ])
    ]));

    // Module pages (Entities/Modules, AdministrationPages): at the end of their group (ModuleAdministrationGroup order = menu order).
    private static List<AdministrationGroup> WithModules(List<AdministrationGroup> groups) =>
    [
        .. groups.Select((group, index) => group with
        {
            Entries =
            [
                .. group.Entries,
                .. Modules.ModuleCatalog.AdministrationPages.Where(p => (int)p.Group == index).Select(p =>
                    new AdministrationEntry(Localization.Text.T(p.Page.Label), p.Page.Href, p.Page.Icon, p.Page.Roles, Localization.Text.T(p.Page.Hint)))
            ]
        })
    ];

    /// <summary>
    ///     The person's menu: their pages, in order; a group with no page for them disappears; nothing in "view as", nor the modules while they are closed.
    /// </summary>
    public static IReadOnlyList<AdministrationGroup> For(UiAccess access) => For(access, Groups);

    /// <summary>Same computation on another menu (tests, future menus).</summary>
    public static IReadOnlyList<AdministrationGroup> For(UiAccess access, IReadOnlyList<AdministrationGroup> groups)
    {
        // "View as" is read-only: no administration page is offered, as elsewhere in the interface.
        if (access.ViewingAs)
            return [];
        return groups
            .Select(g => g with { Entries = g.Entries.Where(e => access.InAny(e.Roles) && (access.ModulesOpen || e.Href != OpenModules.Pages)).ToList() })
            .Where(g => g.Entries.Count > 0)
            .ToList();
    }

    /// <summary>
    ///     Page opened by the Administration button: the Administration page (key figures) from two allowed pages up, the only allowed page
    ///     otherwise, or null with none (button hidden).
    /// </summary>
    public static string? Home(UiAccess access) => Home(For(access));

    /// <summary>Same choice on an already computed menu.</summary>
    public static string? Home(IReadOnlyList<AdministrationGroup> menu) => menu.Sum(g => g.Entries.Count) switch
    {
        0 => null,
        1 => menu[0].Entries[0].Href,
        _ => BasePath
    };

    /// <summary>The Administration page shows its key figures (at least two allowed pages) instead of opening the only allowed page.</summary>
    public static bool HasOverview(IReadOnlyList<AdministrationGroup> menu) => Home(menu) == BasePath;

    /// <summary>The entry of an address (parameters ignored, sub-addresses included), whatever the rights; null outside administration.</summary>
    public static AdministrationEntry? Find(string path) => Find(path, Groups);

    /// <summary>Same search in another menu.</summary>
    public static AdministrationEntry? Find(string path, IReadOnlyList<AdministrationGroup> groups)
    {
        var page = PathOf(path);
        return groups.SelectMany(g => g.Entries).FirstOrDefault(e => page.Equals(e.Href, StringComparison.OrdinalIgnoreCase)
                                                                     || page.StartsWith(e.Href + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Administration address: the Administration page or one of its pages. The Administration button lights up there and the sidebar
    ///     keeps the space the person came from.
    /// </summary>
    public static bool IsAdministration(string path) =>
        PathOf(path).Equals(BasePath, StringComparison.OrdinalIgnoreCase) || Find(path) is not null;

    /// <summary>Path only, without parameters, anchor or trailing slash ("/infrastructure?tab=pbs" → "/infrastructure").</summary>
    private static string PathOf(string path)
    {
        var cut = path.AsSpan().IndexOfAny('?', '#');
        var page = cut < 0 ? path : path[..cut];
        return page.Length > 1 ? page.TrimEnd('/') : page;
    }
}
