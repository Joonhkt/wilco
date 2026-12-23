using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     A setting adjustable in the Settings page: declared once, as a <c>public static readonly</c> field of a static class
///     <c>Entities.Settings.*Settings</c> (discovered by <see cref="SettingsCatalog" />). Value in force: the one saved in the database
///     (Settings page), otherwise <see cref="Default" />. The server configuration never gives its value.
/// </summary>
/// <param name="Key">Stable identifier ("operations.migrations.parallele-defaut"), never renamed once shipped.</param>
/// <param name="Group">Group of the page (see <see cref="SettingGroups" />).</param>
/// <param name="Label">Short label, in French.</param>
/// <param name="Description">What the setting changes, and when to modify it.</param>
/// <param name="Type">Kind of value.</param>
/// <param name="Default">Default value, in the page's format (numbers in invariant culture, "true" / "false").</param>
/// <param name="Min">Lower bound (numbers).</param>
/// <param name="Max">Upper bound (numbers), or maximum length (text).</param>
/// <param name="Unit">Displayed unit.</param>
/// <param name="Choices">Proposed values (choice setting).</param>
/// <param name="RequiresRestart">Taken into account at the next startup only.</param>
/// <param name="Public">Readable by any signed-in person (values the UI needs, never anything sensitive).</param>
/// <param name="Order">Order in the group.</param>
public sealed record SettingDefinition(
    string Key,
    string Group,
    string Label,
    string Description,
    SettingType Type,
    string Default,
    double? Min = null,
    double? Max = null,
    string? Unit = null,
    IReadOnlyList<SettingChoice>? Choices = null,
    bool RequiresRestart = false,
    bool Public = false,
    int Order = 0);

/// <summary>Groups of the Settings page, in display order.</summary>
public static class SettingGroups
{
    /// <summary>Brand: name, logo and links of the application, set at first launch.</summary>
    public const string Brand = "Marque";

    public const string Operations = "Opérations sur les VM et les nœuds";
    public const string Jobs = "Tâches et opérations";
    public const string Proxmox = "Connexion à Proxmox";
    public const string Security = "Sécurité";
    public const string Health = "Santé";
    public const string Backups = "Sauvegardes et PBS";
    public const string Labo = "Labo";
    public const string Clients = "Clients";
    public const string Notifications = "Notifications";
    public const string Interface = "Interface";

    /// <summary>Observability: Loki (node logs), Prometheus (fine history, metrics page) and Grafana (provided dashboards).</summary>
    public const string Observabilite = "Observabilité";

    /// <summary>Management dashboard (executives): costs, computation assumptions, history.</summary>
    public const string Pilotage = "Pilotage (direction)";

    /// <summary>Themes in the page order: the ones from here, then those of the modules (<see cref="Modules.ModuleDeclaration.SettingGroups" />).</summary>
    public static IReadOnlyList<string> All => _All.Value;

    private static readonly Lazy<IReadOnlyList<string>> _All = new(() =>
        [Brand, Operations, Jobs, Proxmox, Security, Health, Backups, Labo, Clients, Notifications, Interface, Observabilite, Pilotage, .. Modules.ModuleCatalog.SettingGroups.Select(g => g.Group)]);

    /// <summary>The three titles of the entry page, in display order.</summary>
    public static IReadOnlyList<SettingSection> Sections { get; } = [SettingSection.Users, SettingSection.Operations, SettingSection.Design];

    /// <summary>Section title: Users (purple), Operations (blue), Design (orange).</summary>
    public static string SectionTitle(SettingSection section) => section switch
    {
        SettingSection.Users => Localization.Text.T("Utilisateurs"),
        SettingSection.Operations => Localization.Text.T("Opérations"),
        _ => Localization.Text.T("Design")
    };

    /// <summary>Section of the entry page where the theme is filed.</summary>
    public static SettingSection Section(string group) => group switch
    {
        Security or Clients or Labo or Pilotage => SettingSection.Users,
        Operations or Jobs or Proxmox or Health or Backups or Notifications or Observabilite => SettingSection.Operations,
        _ => Modules.ModuleCatalog.SettingGroup(group)?.Section ?? SettingSection.Design
    };

    /// <summary>
    ///     Name of the theme in the address ("/settings?g=pilotage"): short, without accents, never the full French title
    ///     ("Pilotage%20(direction)"), nor "Metz".
    /// </summary>
    public static string Slug(string group) => group switch
    {
        Operations => "operations",
        Clients => "clients",
        Pilotage => "pilotage",
        _ => Services.ReadableUrlRules.Slug(group)
    };

    /// <summary>Theme of an address: its short name, or its title (old links, help); null if it does not exist.</summary>
    public static string? FromQuery(string? value) =>
        value is null ? null : All.FirstOrDefault(g => g == value || Slug(g) == value);

    /// <summary>Bootstrap icon of the theme tile.</summary>
    public static string Icon(string group) => group switch
    {
        SettingGroups.Brand => "bi-patch-check-fill",
        SettingGroups.Operations => "bi-arrow-left-right",
        SettingGroups.Jobs => "bi-list-task",
        SettingGroups.Proxmox => "bi-hdd-rack-fill",
        SettingGroups.Security => "bi-shield-lock-fill",
        SettingGroups.Health => "bi-heart-pulse-fill",
        SettingGroups.Backups => "bi-archive-fill",
        SettingGroups.Labo => "bi-eyedropper",
        SettingGroups.Clients => "bi-buildings-fill",
        SettingGroups.Notifications => "bi-bell-fill",
        SettingGroups.Interface => "bi-display-fill",
        SettingGroups.Pilotage => "bi-graph-up-arrow",
        SettingGroups.Observabilite => "bi-activity",
        _ => "bi-sliders"
    };

    /// <summary>Short name of the tile (translated).</summary>
    public static string ShortName(string group) => group switch
    {
        SettingGroups.Operations => Localization.Text.T("Opérations"),
        SettingGroups.Pilotage => Localization.Text.T("Pilotage"),
        _ => Localization.Text.T(group)
    };

    /// <summary>What the theme configures, in one line (translated): under its tile and in the search.</summary>
    public static string Description(string group) => group switch
    {
        SettingGroups.Brand => Localization.Text.T("Nom, logo et liens, vus de tous. Réglés au premier lancement."),
        SettingGroups.Operations => Localization.Text.T("VM, actions groupées, migrations, nouvelle VM, ISO, services."),
        SettingGroups.Jobs => Localization.Text.T("Suivi des tâches et des opérations en plusieurs étapes."),
        SettingGroups.Proxmox => Localization.Text.T("Délais, reprises et lectures en fond."),
        SettingGroups.Security => Localization.Text.T("Connexion, armement, sessions, mots de passe."),
        SettingGroups.Health => Localization.Text.T("Seuils, pics et vérifications."),
        SettingGroups.Backups => Localization.Text.T("Sauvegardes, restaurations, PBS."),
        SettingGroups.Labo => Localization.Text.T("Environnements, quotas, rappels."),
        SettingGroups.Clients => Localization.Text.T("Registre, contrôles et opérations des clients."),
        SettingGroups.Notifications => Localization.Text.T("Messagerie, Teams, tickets."),
        SettingGroups.Interface => Localization.Text.T("Apparence, listes, fiche VM, rapports, tableau de bord."),
        SettingGroups.Pilotage => Localization.Text.T("Coûts et décisions d'achat."),
        SettingGroups.Observabilite => Localization.Text.T("Loki, Prometheus et Grafana : journaux, mesures et tableaux."),
        _ => ""
    };
}

/// <summary>Title of the settings entry page: one tint per section.</summary>
public enum SettingSection
{
    Users,
    Operations,
    Design
}
