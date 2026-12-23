namespace Entities.Modules;

/// <summary>
///     Declaration of a module (guide <c>docs/internal/modules.md</c>): what the module brings to the screens, read by each of them
///     (<see cref="ModuleCatalog" />). A <c>sealed</c> class that inherits from it, in <c>Entities/Modules/</c>, with a parameterless
///     constructor, is enough: no registration anywhere else. The texts are in French (translation: <c>Entities/Resources/Ui/en/*.json</c>).
/// </summary>
public abstract class ModuleDeclaration
{
    /// <summary>Name of the module (logs, tests); unique.</summary>
    public abstract string Name { get; }

    /// <summary>Rank among the modules (sidebar, palette…): smallest first, then the name.</summary>
    public virtual int Order => 100;

    /// <summary>Health checks of the module: stable identifier, explanation, line of <c>docs/sante.md</c>.</summary>
    public virtual IReadOnlyList<ModuleHealthCheck> HealthChecks => [];

    /// <summary>Audit journal actions of the module: a single declaration (filter, operation number, icon, label).</summary>
    public virtual IReadOnlyList<ModuleAuditAction> AuditActions => [];

    /// <summary>
    ///     API controllers of the module (name without "Controller") and their API token domain ("datacenters", "settings"… from
    ///     <c>ApiTokenScopes</c>): without a domain, a controller is refused to any restricted token (guard: <c>ModuleCatalogTests</c>).
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> ApiControllers { get; } = new Dictionary<string, string>();

    /// <summary>Pages of the module: entry in the sidebar (Infrastructure space), in the palette (Ctrl+K), breadcrumb and help.</summary>
    public virtual IReadOnlyList<ModulePage> Pages => [];

    /// <summary>
    ///     Themes of the Parameters page specific to the module (its settings remain <c>SettingDefinition</c> fields of a static class
    ///     in <c>Entities/Settings</c>, discovered on their own); a theme already there ("Observabilité"…) does not have to be declared.
    /// </summary>
    public virtual IReadOnlyList<ModuleSettingGroup> SettingGroups => [];

    /// <summary>Dashboard widgets ("Add a widget" catalog); component marked <c>[ModuleSlot(ModuleSlots.Widget, type)]</c>.</summary>
    public virtual IReadOnlyList<ModuleWidget> Widgets => [];

    /// <summary>Tabs of a VM page, after the built-in ones; component <c>[ModuleSlot(ModuleSlots.VmTab, id)]</c> (parameters Guest, Datacenter).</summary>
    public virtual IReadOnlyList<ModuleTab> VmTabs => [];

    /// <summary>Tabs of a node page, after the built-in ones; component <c>[ModuleSlot(ModuleSlots.NodeTab, id)]</c> (parameters Detail, ReloadKey).</summary>
    public virtual IReadOnlyList<ModuleTab> NodeTabs => [];

    /// <summary>Tiles of the Reports page, after the built-in ones; body: component <c>[ModuleSlot(ModuleSlots.ReportTile, id)]</c> (optional).</summary>
    public virtual IReadOnlyList<ModuleReportTile> ReportTiles => [];

    /// <summary>
    ///     Wall screen blocks: offered by the configurator, computed by <see cref="ModuleWallBlock.Content" /> from what the wall already
    ///     reads (scope of the viewer, or of the display link); body: component <c>[ModuleSlot(ModuleSlots.WallBlock, id)]</c>
    ///     (optional, never on the TV of a display link).
    /// </summary>
    public virtual IReadOnlyList<ModuleWallBlock> WallBlocks => [];

    /// <summary>Cards of the Parameters page (secret of an integration…) under a theme; component <c>[ModuleSlot(ModuleSlots.SettingsCard, id)]</c>.</summary>
    public virtual IReadOnlyList<ModuleSettingsCard> SettingsCards => [];

    /// <summary>Pages of the Administration menu (breadcrumb, palette, landing page); the page carries <c>@layout AdministrationLayout</c>.</summary>
    public virtual IReadOnlyList<ModuleAdministrationPage> AdministrationPages => [];

    /// <summary>Columns of the VM inventory: exported and sortable (the display remains manual: fixed widths, collapsed columns).</summary>
    public virtual IReadOnlyList<ModuleInventoryColumn> InventoryColumns => [];

    /// <summary>
    ///     Rights features (roles, scopes) specific to the module; derived role: <c>UserRoles.FunctionPrefix + Id</c>, to put in the <c>[Authorize]</c>
    ///     of its pages and of its controller. Line in <c>docs/droits.md</c> (+ en).
    /// </summary>
    public virtual IReadOnlyList<ModuleFunction> Functions => [];

    /// <summary>Events of the notification configuration (Parameters, Notifications); texts in French.</summary>
    public virtual IReadOnlyList<Models.NotificationEventDef> NotificationEvents => [];
}

/// <summary>Screen slots that a module's component fills (<c>[ModuleSlot(emplacement, id)]</c> in <c>Wilco.Web</c>).</summary>
public static class ModuleSlots
{
    public const string Widget = "widget";
    public const string VmTab = "vm-tab";
    public const string NodeTab = "node-tab";
    public const string ReportTile = "report-tile";
    public const string WallBlock = "wall-block";
    public const string SettingsCard = "settings-card";
}

/// <summary>
///     Wall screen block declared by a module. <c>Id</c> is saved in the walls (<c>WallBlockDto.Module</c>): never rename it.
/// </summary>
/// <param name="Id">Stable identifier of the block.</param>
/// <param name="Title">French title (configurator, block header), translated by <c>Ui/en/*.json</c>.</param>
/// <param name="Icon">Bootstrap icon of the configurator.</param>
/// <param name="AllGood">Text when nothing is failing ("Tout va bien"), in French.</param>
/// <param name="W">Width of a new block (columns, 16 in total).</param>
/// <param name="H">Height of a new block (rows).</param>
/// <param name="Public">
///     Also served on the TV of a display link: only the <see cref="Content" /> computation on the data of the link (its datacenters, without
///     probes or customers), rendered as a status card, never the module's component. False: the block disappears from the TV.
/// </param>
public sealed record ModuleWallBlock(string Id, string Title, string Icon, string AllGood, int W = 4, int H = 2, bool Public = false)
{
    /// <summary>
    ///     Pure computation of the block (core shared by /wall and the TV): receives the empty view, the block and what the wall reads, already
    ///     restricted to the block's datacenters; returns the filled view (<c>Level</c>, <c>StatusCount</c>, <c>Lines</c>, <c>HiddenLines</c>).
    ///     Null: empty block.
    /// </summary>
    public Func<Models.WallBlockView, Models.WallBlockDto, Services.WallInputs, Models.WallBlockView>? Content { get; init; }
}

/// <summary>Card of the Parameters page declared by a module, shown at the top of the <paramref name="Group" /> theme (value of <c>SettingDefinition.Group</c>).</summary>
public sealed record ModuleSettingsCard(string Id, string Group);

/// <summary>Groups of the Administration menu, in menu order (<c>AdministrationMenu</c>).</summary>
public enum ModuleAdministrationGroup
{
    Settings,
    Infra,
    Rights,
    Configuration,
    Log
}

/// <summary>Page of the Administration menu declared by a module: placed at the end of its group; <c>Page.Help</c> required (guard).</summary>
public sealed record ModuleAdministrationPage(ModuleAdministrationGroup Group, ModulePage Page);

/// <summary>
///     Column of the VM inventory declared by a module: in the export and the sorts, after the built-in columns (sorts saved by their
///     rank remain valid). <c>Label</c> is in French; <c>Value</c> is pure (no network call).
/// </summary>
public sealed record ModuleInventoryColumn(string Id, string Label, Func<Models.GuestSummary, object?> Value);

/// <summary>Rights feature declared by a module (stable identifier, never renamed: it is saved in the roles).</summary>
/// <param name="Id">Identifier ("ExempleRead"); derived role <c>UserRoles.FunctionPrefix + Id</c>.</param>
/// <param name="Group">Group in the Rights page.</param>
/// <param name="Label">French label (translated by <c>Ui/en/*.json</c>).</param>
/// <param name="Description">French description.</param>
/// <param name="Scopes">Scopes that make sense ("all" always included).</param>
/// <param name="Icon">Bootstrap icon of the feature (Rights page).</param>
/// <param name="Implies">Features given along with it.</param>
/// <param name="Writes">It modifies something.</param>
public sealed record ModuleFunction(
    string Id,
    Models.FunctionGroup Group,
    string Label,
    string Description,
    IReadOnlyList<Models.ScopeType> Scopes,
    string Icon,
    IReadOnlyList<string>? Implies = null,
    bool Writes = false);

/// <summary>
///     Dashboard widget declared by a module (texts in French, translated by <c>Ui/en/*.json</c>); <c>Type</c> is a stable
///     identifier, saved in the layouts: never rename it.
/// </summary>
public sealed record ModuleWidget(
    string Type,
    string Title,
    string Description,
    string Icon,
    Services.WidgetCategory Category,
    string Roles,
    IReadOnlyList<Models.WidgetSize> Sizes,
    Models.WidgetSize DefaultSize);

/// <summary>Tab of a page (VM, node) declared by a module: key in the address ("?tab=…"), French label, icon.</summary>
public sealed record ModuleTab(string Id, string Label, string Icon);

/// <summary>Tile of the Reports page declared by a module: it opens <c>Href</c> (the module's page); <c>Usage</c> is shown on hover.</summary>
public sealed record ModuleReportTile(string Id, string Title, string Icon, string Usage, string Href);

/// <summary>Theme of the Parameters page declared by a module: placed after the built-in ones, under its section of the entry page.</summary>
/// <param name="Group">French title of the theme (value of <c>SettingDefinition.Group</c>), translated by <c>Ui/en/*.json</c>.</param>
/// <param name="Section">Section of the entry page (Utilisateurs, Opérations, Design).</param>
public sealed record ModuleSettingGroup(string Group, Settings.SettingSection Section);

/// <summary>
///     Page of a module: its <c>@page</c> component lives in <c>Wilco.Web/Pages/&lt;Module&gt;/</c>; the sidebar, the palette, the
///     breadcrumb and the help button take it from here.
/// </summary>
/// <param name="Href">Address ("/logs"); its first segment names the page in the breadcrumb.</param>
/// <param name="Icon">Bootstrap icon ("bi-journal-text").</param>
/// <param name="Label">French label (translated by <c>Ui/en/*.json</c>).</param>
/// <param name="Roles">Set of roles that see it (<c>UserRoles.*</c>), the same as the page's <c>[Authorize]</c>.</param>
/// <param name="Hint">Grey hint in the palette (in French).</param>
/// <param name="Help">Help page (<c>docs/{Help}.md</c>); null: page without dedicated help.</param>
public sealed record ModulePage(string Href, string Icon, string Label, string Roles, string Hint, string? Help = null);

/// <summary>
///     Audit journal action declared by a module: placed in <c>AuditActions.All</c>, in the <paramref name="Filter" /> filter
///     (<c>AuditModules.Actions</c>), numbered by <c>OperationCodes.ForAudit</c> and displayed by <c>AuditDisplay</c>, with no other line.
/// </summary>
/// <param name="Action">Stable technical code ("ExempleRefresh"), saved in the journal: never rename it.</param>
/// <param name="Filter">Module of the Audit page filter (existing, "Paramètres", or new).</param>
/// <param name="Code">Operation number (object, function), written first in <c>docs/numeros.md</c>.</param>
/// <param name="Icon">Bootstrap icon ("bi-…").</param>
/// <param name="Label">Short French label ("Exemple relu"); English in <c>Entities/Resources/Ui/en/*.json</c>.</param>
public sealed record ModuleAuditAction(string Action, string Filter, Services.OperationCode Code, string Icon, string Label);

/// <summary>
///     Health check declared by a module; it runs through an <c>IHealthContribution</c> of the API.
/// </summary>
/// <param name="Id">Stable identifier (key of the "Ignore" decisions): never rename it.</param>
/// <param name="Explanation">One or two lines (120 characters at most): why this item matters.</param>
/// <param name="DocLabel">First cell of its row in the table of <c>docs/sante.md</c> ("| Alerte des Journaux | …").</param>
public sealed record ModuleHealthCheck(string Id, IReadOnlyList<string> Explanation, string DocLabel);

/// <summary>Declared modules: all concrete classes that inherit from <see cref="ModuleDeclaration" /> in this assembly.</summary>
public static class ModuleCatalog
{
    private static readonly Lazy<IReadOnlyList<ModuleDeclaration>> _All = new(Discover);

    /// <summary>The modules, in order (<see cref="ModuleDeclaration.Order" />, then the name).</summary>
    public static IReadOnlyList<ModuleDeclaration> All => _All.Value;

    /// <summary>Health checks of all modules.</summary>
    public static IEnumerable<ModuleHealthCheck> HealthChecks => All.SelectMany(m => m.HealthChecks);

    /// <summary>Explanation of a check declared by a module; null if no module declares it.</summary>
    public static IReadOnlyList<string>? HealthExplanation(string? check) =>
        check is null ? null : HealthChecks.FirstOrDefault(c => string.Equals(c.Id, check, StringComparison.Ordinal))?.Explanation;

    /// <summary>Audit actions of all modules.</summary>
    public static IEnumerable<ModuleAuditAction> AuditActions => All.SelectMany(m => m.AuditActions);

    /// <summary>Audit action declared by a module; null otherwise.</summary>
    public static ModuleAuditAction? AuditAction(string? action) =>
        action is null ? null : AuditActions.FirstOrDefault(a => string.Equals(a.Action, action, StringComparison.Ordinal));

    /// <summary>Token domain of a controller declared by a module (name without "Controller"); null otherwise.</summary>
    public static string? ApiControllerDomain(string controller) =>
        All.Select(m => m.ApiControllers.GetValueOrDefault(controller)).FirstOrDefault(d => d is not null);

    /// <summary>Pages of all modules, in module order.</summary>
    public static IEnumerable<ModulePage> Pages => All.SelectMany(m => m.Pages);

    /// <summary>Page of a module at this address ("/logs"), from the sidebar or the Administration menu; null otherwise.</summary>
    public static ModulePage? Page(string? href) => href is null
        ? null
        : Pages.Concat(AdministrationPages.Select(a => a.Page)).FirstOrDefault(p => string.Equals(p.Href, href, StringComparison.OrdinalIgnoreCase));

    /// <summary>Parameters themes of all modules.</summary>
    public static IEnumerable<ModuleSettingGroup> SettingGroups => All.SelectMany(m => m.SettingGroups);

    /// <summary>Parameters theme declared by a module; null otherwise.</summary>
    public static ModuleSettingGroup? SettingGroup(string? group) =>
        group is null ? null : SettingGroups.FirstOrDefault(g => string.Equals(g.Group, group, StringComparison.Ordinal));

    public static IEnumerable<ModuleWidget> Widgets => All.SelectMany(m => m.Widgets);

    public static IEnumerable<ModuleTab> VmTabs => All.SelectMany(m => m.VmTabs);

    public static IEnumerable<ModuleTab> NodeTabs => All.SelectMany(m => m.NodeTabs);

    public static IEnumerable<ModuleReportTile> ReportTiles => All.SelectMany(m => m.ReportTiles);

    public static IEnumerable<ModuleWallBlock> WallBlocks => All.SelectMany(m => m.WallBlocks);

    /// <summary>Wall block declared by a module; null otherwise (module removed: the block is no longer served).</summary>
    public static ModuleWallBlock? WallBlock(string? id) => id is null ? null : WallBlocks.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.Ordinal));

    public static IEnumerable<ModuleSettingsCard> SettingsCards => All.SelectMany(m => m.SettingsCards);

    public static IEnumerable<ModuleAdministrationPage> AdministrationPages => All.SelectMany(m => m.AdministrationPages);

    public static IEnumerable<ModuleInventoryColumn> InventoryColumns => All.SelectMany(m => m.InventoryColumns);

    public static IEnumerable<ModuleFunction> Functions => All.SelectMany(m => m.Functions);

    public static IEnumerable<Models.NotificationEventDef> NotificationEvents => All.SelectMany(m => m.NotificationEvents);

    /// <summary>Identifiers declared for a slot (<see cref="ModuleSlots" />).</summary>
    public static IEnumerable<string> SlotIds(string slot) => slot switch
    {
        ModuleSlots.Widget => Widgets.Select(w => w.Type),
        ModuleSlots.VmTab => VmTabs.Select(t => t.Id),
        ModuleSlots.NodeTab => NodeTabs.Select(t => t.Id),
        ModuleSlots.ReportTile => ReportTiles.Select(t => t.Id),
        ModuleSlots.WallBlock => WallBlocks.Select(b => b.Id),
        ModuleSlots.SettingsCard => SettingsCards.Select(c => c.Id),
        _ => []
    };

    private static IReadOnlyList<ModuleDeclaration> Discover() =>
    [
        .. typeof(ModuleDeclaration).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsSubclassOf(typeof(ModuleDeclaration)))
            .Select(t => (ModuleDeclaration)Activator.CreateInstance(t)!)
            .OrderBy(m => m.Order).ThenBy(m => m.Name, StringComparer.Ordinal)
    ];
}
