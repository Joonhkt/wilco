using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Dashboard layouts (pure core, shared by the API and the interface): default of each role, changes of edit
///     mode (add, remove, move, resize, configure), validation before saving and filtering on rights.
///     A layout is never modified in place: each operation returns a new list.
/// </summary>
public static class DashboardLayouts
{
    /// <summary>
    ///     Roles that have a default layout, broadest to narrowest: a person with several gets that of the
    ///     first one (an admin who also has management keeps the infrastructure dashboard). IT is not listed: the Infra admin profile
    ///     it gives always brings the DevOps role, whose layout therefore applies to both.
    /// </summary>
    public static readonly IReadOnlyList<string> Roles = [UserRoles.DevOps, UserRoles.Proxmox, UserRoles.Support, UserRoles.WilcoPilotage];

    /// <summary>Displayed name of a role ("Infra admin" for DevOps, "Management" for Wilco.Pilotage).</summary>
    public static string RoleLabel(string role) => role switch
    {
        UserRoles.DevOps => Messages.Profile_AdminInfra,
        UserRoles.WilcoPilotage => Messages.Profile_Direction,
        UserRoles.Proxmox => Messages.Dashboard_Role_Proxmox,
        UserRoles.Support => Messages.Dashboard_Role_Support,
        _ => role
    };

    /// <summary>Role derived from "See the infrastructure" (built-in roles Infra reader and Infra operator, custom roles).</summary>
    private static readonly string _InfraReadRole = UserRoles.Of(Capabilities.Infrastructure);

    /// <summary>Roles derived from the infrastructure write features (operations on VMs, tools, nodes, PBS).</summary>
    private static readonly string[] _InfraWriteRoles =
        [.. FunctionCatalog.All.Where(f => f is { Group: FunctionGroup.Infrastructure, Writes: true }).Select(f => f.Role)];

    /// <summary>
    ///     Role whose default layout applies to a person, or null if they have no dashboard role. The rights given
    ///     in the Permissions page arrive as derived roles: "See the infrastructure" with an infrastructure write feature equals
    ///     "Proxmox", read-only equals "Support"; the order stays that of <see cref="Roles" />, broadest to narrowest.
    /// </summary>
    public static string? RoleOf(Func<string, bool> isInRole)
    {
        if (isInRole(UserRoles.DevOps))
            return UserRoles.DevOps;
        var readsInfrastructure = isInRole(_InfraReadRole);
        if (isInRole(UserRoles.Proxmox) || (readsInfrastructure && _InfraWriteRoles.Any(isInRole)))
            return UserRoles.Proxmox;
        if (isInRole(UserRoles.Support) || readsInfrastructure)
            return UserRoles.Support;
        return isInRole(UserRoles.WilcoPilotage) ? UserRoles.WilcoPilotage : null;
    }

    /// <summary>
    ///     Layout shipped with the application for this role: for infrastructure, the datacenter map with, next to it, the points to
    ///     handle and what is in progress; for management, the steering view. A saved layout (person, or default of a
    ///     role set by an administrator) always wins: changing this one touches none of them.
    /// </summary>
    public static IReadOnlyList<WidgetPlacement> BuiltIn(string board, string? role)
    {
        if (board != DashboardCatalog.Home || role is null)
            return [];
        return role == UserRoles.WilcoPilotage
            ?
            [
                Place(DashboardCatalog.Purchase, WidgetSize.Medium),
                Place(DashboardCatalog.LaboRam, WidgetSize.Medium),
                Place(DashboardCatalog.LaboTeams, WidgetSize.Full),
                Place(DashboardCatalog.LaboTrend, WidgetSize.Medium, (DashboardCatalog.PeriodKey, "90")),
                Place(DashboardCatalog.Costs, WidgetSize.Medium),
                Place(DashboardCatalog.Roi, WidgetSize.Medium),
                Place(DashboardCatalog.TopUsers, WidgetSize.Medium)
            ]
            :
            [
                Place(DashboardCatalog.DatacenterMap, WidgetSize.Large),
                Place(DashboardCatalog.Health, WidgetSize.Small),
                Place(DashboardCatalog.Ongoing, WidgetSize.Small)
            ];
    }

    /// <summary>
    ///     Ready-made "Support" layout: the state of the clients, their incidents, their availability, their certificates, the
    ///     operations launched for them and what is in progress; the caller removes what the person (or the targeted role) cannot see.
    /// </summary>
    public static IReadOnlyList<WidgetPlacement> Support() =>
    [
        Place(DashboardCatalog.ClientsRing, WidgetSize.Small),
        Place(DashboardCatalog.ClientsToHandle, WidgetSize.Medium),
        Place(DashboardCatalog.ClientIncidents, WidgetSize.Large),
        Place(DashboardCatalog.ClientAvailability, WidgetSize.Medium),
        Place(DashboardCatalog.ClientCertificates, WidgetSize.Small),
        Place(DashboardCatalog.ClientRuns, WidgetSize.Medium),
        Place(DashboardCatalog.Ongoing, WidgetSize.Small)
    ];

    /// <summary>
    ///     Catalog widgets whose title or description contains the searched text (case and accents ignored); all if the text is
    ///     empty.
    /// </summary>
    public static IReadOnlyList<WidgetType> Search(IEnumerable<WidgetType> types, string? text)
    {
        ArgumentNullException.ThrowIfNull(types);
        var wanted = (text ?? "").Trim();
        if (wanted.Length == 0)
            return [.. types];
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return [.. types.Where(t => compare.IndexOf(t.Title, wanted, options) >= 0 || compare.IndexOf(t.Description, wanted, options) >= 0)];
    }

    /// <summary>Adds a catalog widget at the end of the layout, at its default size; unchanged if the type is unknown.</summary>
    public static IReadOnlyList<WidgetPlacement> Add(IReadOnlyList<WidgetPlacement> layout, string type)
    {
        if (DashboardCatalog.Find(type) is not { } definition)
            return layout;
        return [.. layout, new WidgetPlacement { Id = NewId(type, layout), Type = type, Size = definition.DefaultSize }];
    }

    public static IReadOnlyList<WidgetPlacement> Remove(IReadOnlyList<WidgetPlacement> layout, string id) => layout.Where(w => w.Id != id).ToList();

    /// <summary>Puts the widget at index <paramref name="index" /> (clamped), the others keeping their order (drag and drop).</summary>
    public static IReadOnlyList<WidgetPlacement> Move(IReadOnlyList<WidgetPlacement> layout, string id, int index)
    {
        var widget = layout.FirstOrDefault(w => w.Id == id);
        if (widget is null)
            return layout;
        var rest = layout.Where(w => w.Id != id).ToList();
        rest.Insert(Math.Clamp(index, 0, rest.Count), widget);
        return rest;
    }

    /// <summary>Moves one step towards the start (<c>-1</c>, ← button) or towards the end (<c>+1</c>, → button).</summary>
    public static IReadOnlyList<WidgetPlacement> MoveBy(IReadOnlyList<WidgetPlacement> layout, string id, int delta)
    {
        var index = IndexOf(layout, id);
        return index < 0 ? layout : Move(layout, id, index + delta);
    }

    /// <summary>Drag and drop: the moved widget takes the place of the target widget (before it if it came from after, after otherwise).</summary>
    public static IReadOnlyList<WidgetPlacement> MoveOnto(IReadOnlyList<WidgetPlacement> layout, string id, string targetId)
    {
        var target = IndexOf(layout, targetId);
        return target < 0 || id == targetId ? layout : Move(layout, id, target);
    }

    /// <summary>Changes the size; refused (layout unchanged) if the type does not allow it.</summary>
    public static IReadOnlyList<WidgetPlacement> Resize(IReadOnlyList<WidgetPlacement> layout, string id, WidgetSize size) =>
        layout.Select(w => w.Id == id && DashboardCatalog.Find(w.Type) is { } type && type.Sizes.Contains(size) ? w with { Size = size } : w).ToList();

    /// <summary>Configures a widget; an empty value or one equal to the default removes the setting (it then follows the default).</summary>
    public static IReadOnlyList<WidgetPlacement> Configure(IReadOnlyList<WidgetPlacement> layout, string id, string key, string? value) =>
        layout.Select(w =>
        {
            if (w.Id != id || DashboardCatalog.Find(w.Type)?.Setting(key) is not { } setting)
                return w;
            var settings = w.Settings.Where(s => s.Key != key).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
            var kept = string.IsNullOrWhiteSpace(value) ? "" : setting.Clamp(value.Trim());
            if (kept.Length > 0 && kept != setting.Default)
                settings[key] = kept;
            return w with { Settings = settings };
        }).ToList();

    /// <summary>
    ///     Widgets the person can see (<paramref name="inAny" />: do they have a role of this set), and number of those removed
    ///     (right lost, type gone from a version).
    /// </summary>
    public static (IReadOnlyList<WidgetPlacement> Kept, int Dropped) Allowed(IReadOnlyList<WidgetPlacement> layout, Func<string, bool> inAny)
    {
        var kept = layout.Where(w => DashboardCatalog.Find(w.Type) is { } type && DashboardCatalog.Allowed(type, inAny)).ToList();
        return (kept, layout.Count - kept.Count);
    }

    /// <summary>
    ///     Check of a layout before saving (the API always revalidates): number of widgets, known types, unique
    ///     identifiers, allowed sizes, declared settings and valid values. Message in French, or null if it is valid.
    /// </summary>
    public static string? Validate(IReadOnlyList<WidgetPlacement>? layout, int maxWidgets)
    {
        if (layout is null)
            return Messages.Dashboard_Error_Empty;
        if (layout.Count > maxWidgets)
            return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_TooMany, layout.Count, maxWidgets);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var widget in layout)
        {
            // Null widget ({"widgets":[null]}): unreadable, never a 500 error.
            if (widget is null)
                return Messages.Dashboard_Error_Empty;
            if (DashboardCatalog.Find(widget.Type) is not { } type)
                return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_UnknownType, widget.Type);
            if (string.IsNullOrWhiteSpace(widget.Id) || widget.Id.Length > 40 || !ids.Add(widget.Id))
                return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_Id, type.Title);
            if (!type.Sizes.Contains(widget.Size))
                return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_Size, type.Title, DashboardCatalog.SizeLabel(widget.Size));
            foreach (var (key, value) in widget.Settings ?? new Dictionary<string, string>())
            {
                if (type.Setting(key) is not { } setting)
                    return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_UnknownSetting, type.Title, key);
                if (SettingError(setting, value) is { } error)
                    return string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_Setting, type.Title, setting.Label, error);
            }
        }

        return null;
    }

    /// <summary>Free identifier for a new widget of this type: "jobs", then "jobs-2", "jobs-3"…</summary>
    public static string NewId(string type, IReadOnlyList<WidgetPlacement> layout)
    {
        var taken = layout.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(type))
            return type;
        for (var n = 2;; n++)
        {
            var id = string.Create(CultureInfo.InvariantCulture, $"{type}-{n}");
            if (!taken.Contains(id))
                return id;
        }
    }

    private static string? SettingError(WidgetSetting setting, string? value)
    {
        if (value is null || value.Length > DashboardCatalog.SettingValueMaxLength)
            return Messages.Dashboard_Error_SettingValue;
        return setting.Kind switch
        {
            WidgetSettingKind.Integer when value.Length > 0 && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                                                                || number < setting.Min || number > setting.Max) =>
                string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_SettingRange, setting.Min, setting.Max),
            WidgetSettingKind.Choice when setting.Choices?.Any(c => c.Value == value) != true => Messages.Dashboard_Error_SettingValue,
            WidgetSettingKind.Datacenter when value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '*')) => Messages.Dashboard_Error_SettingValue,
            _ => null
        };
    }

    private static int IndexOf(IReadOnlyList<WidgetPlacement> layout, string id)
    {
        for (var i = 0; i < layout.Count; i++)
        {
            if (layout[i].Id == id)
                return i;
        }

        return -1;
    }

    private static WidgetPlacement Place(string type, WidgetSize size, params (string Key, string Value)[] settings) => new()
    {
        Id = type, Type = type, Size = size, Settings = settings.ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal)
    };
}
