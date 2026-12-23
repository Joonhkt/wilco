using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>Display of a VM service: icon and label of its family, badge of the VM's system.</summary>
public static partial class GuestServiceDisplay
{
    public static string Icon(GuestServiceFamily family) => family switch
    {
        GuestServiceFamily.Web => "bi-globe2",
        GuestServiceFamily.Remote => "bi-terminal",
        GuestServiceFamily.Data => "bi-database",
        GuestServiceFamily.Files => "bi-folder2",
        _ => "bi-three-dots"
    };

    /// <summary>Icon of a service: that of its nature (remote desktop, share), otherwise of its family.</summary>
    public static string Icon(GuestServiceDto service) => service.Kind switch
    {
        GuestServiceKind.Rdp => "bi-display",
        GuestServiceKind.Smb => "bi-folder2",
        _ => Icon(service.Family)
    };

    /// <summary>Family in plain words (headers of the by-service view, legend of the Services tile).</summary>
    public static string Label(GuestServiceFamily family) => family switch
    {
        GuestServiceFamily.Web => "Web",
        GuestServiceFamily.Remote => Entities.Localization.Text.T("Accès à distance"),
        GuestServiceFamily.Data => Entities.Localization.Text.T("Bases de données et caches"),
        GuestServiceFamily.Files => Entities.Localization.Text.T("Partages de fichiers"),
        _ => Entities.Localization.Text.T("Autres")
    };

    /// <summary>Category in plain words.</summary>
    public static string Label(ServiceCategory category) => category switch
    {
        ServiceCategory.Custom => Entities.Localization.Text.T("Type personnalisé"),
        ServiceCategory.Web => "Web",
        ServiceCategory.Remote => Entities.Localization.Text.T("Accès à distance"),
        ServiceCategory.Data => Entities.Localization.Text.T("Bases de données et caches"),
        ServiceCategory.DomainController => Entities.Localization.Text.T("Contrôleurs de domaine"),
        ServiceCategory.System => Entities.Localization.Text.T("Système et supervision"),
        ServiceCategory.Docker => Entities.Localization.Text.T("Machines Docker"),
        ServiceCategory.Files => Entities.Localization.Text.T("Partages de fichiers"),
        _ => Entities.Localization.Text.T("Autres")
    };

    /// <summary>Title of a card: the name of the custom type, otherwise the category in plain words.</summary>
    public static string Label(ServiceCategoryCard card) => card.Name ?? Label(card.Category);

    public static string Icon(ServiceCategory category) => category switch
    {
        ServiceCategory.Custom => "bi-bar-chart-line",
        ServiceCategory.Web => "bi-globe2",
        ServiceCategory.Remote => "bi-terminal",
        ServiceCategory.Data => "bi-database",
        ServiceCategory.DomainController => "bi-diagram-3",
        ServiceCategory.System => "bi-activity",
        ServiceCategory.Docker => "bi-box-seam",
        ServiceCategory.Files => "bi-folder2",
        _ => "bi-three-dots"
    };

    /// <summary>CSS class of the category (badge of the card header).</summary>
    public static string Css(ServiceCategory category) => "svc-cat-" + category.ToString().ToLowerInvariant();

    /// <summary>Short family (legend of the Services tile).</summary>
    public static string Short(GuestServiceFamily family) => family switch
    {
        GuestServiceFamily.Data => Entities.Localization.Text.T("Bases et caches"),
        GuestServiceFamily.Files => Entities.Localization.Text.T("Fichiers"),
        _ => Label(family)
    };

    /// <summary>Solid color of the family (distribution bar of the Services tile).</summary>
    public static string Strong(GuestServiceFamily family) => family switch
    {
        GuestServiceFamily.Web => "var(--primary)",
        GuestServiceFamily.Remote => "var(--success)",
        GuestServiceFamily.Data => "var(--warning)",
        GuestServiceFamily.Files => "var(--info)",
        _ => "var(--text-muted)"
    };

    /// <summary>
    ///     What the service does, in plain words: page title, databases, otherwise its role (website: the container; "Remote connection",
    ///     "Cache", "Remote desktop"…).
    /// </summary>
    public static string Role(GuestServiceDto service)
    {
        var label = GuestServiceNaming.Label(service);
        if (label != service.Name)
            return label;
        return service.Kind switch
        {
            GuestServiceKind.Ssh => Entities.Localization.Text.T("Connexion à distance"),
            GuestServiceKind.Rdp => Entities.Localization.Text.T("Bureau à distance"),
            GuestServiceKind.Smb => Entities.Localization.Text.T("Partages"),
            GuestServiceKind.WinRm => Entities.Localization.Text.T("PowerShell à distance"),
            GuestServiceKind.Web => GuestServiceNaming.WebName(service) ?? Entities.Localization.Text.T("Site web"),
            GuestServiceKind.Database when service.Name is "Redis" or "Valkey" or "Memcached" => "Cache",
            GuestServiceKind.Database => Entities.Localization.Text.T("Base de données"),
            _ => Entities.Localization.Text.T(service.Name)
        };
    }

    /// <summary>Badge of a service: container, protocol (RDP, SMB) or name, then the port ("nginx · 80", "guacd · 4822").</summary>
    public static string Chip(GuestServiceDto service) => $"{ChipName(service)} · {service.Port}";

    private static string ChipName(GuestServiceDto service) =>
        service.Container ?? (service.Kind is GuestServiceKind.Rdp or GuestServiceKind.Smb or GuestServiceKind.WinRm ? service.Protocol : null) ?? Entities.Localization.Text.T(service.Name);

    /// <summary>Badge of a port in a square: the port alone for a custom type ("8443"), otherwise "SQL Server 1433".</summary>
    public static string Port(ServiceCategory category, GuestServiceDto service) =>
        category == ServiceCategory.Custom
            ? service.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : $"{ChipName(service)} {service.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>CSS class of the family (badge color).</summary>
    public static string Css(GuestServiceFamily family) => "svc-fam-" + family.ToString().ToLowerInvariant();

    /// <summary>The system is Windows (badge with the Windows icon).</summary>
    public static bool IsWindows(string? os) => os?.Contains("Windows", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Badge of a Linux system: initial and major version ("AlmaLinux 9.8" → "A9", "Debian 13" → "D13"); null if unknown.</summary>
    public static string? OsBadge(string? os)
    {
        if (string.IsNullOrWhiteSpace(os))
            return null;
        var major = MajorVersion().Match(os);
        return char.ToUpperInvariant(os.Trim()[0]) + (major.Success ? major.Value : "");
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex MajorVersion();
}
