using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Rules of the client registry, shared by the UI and the API (which always revalidates).</summary>
public static partial class ClientValidator
{
    /// <summary>
    ///     Reserved codes: literal segments of the addresses of the Clients space (<c>/clients/registry</c>, <c>/api/clients/accueil</c>, and
    ///     those of upcoming pages; ClientReservedCodesTests checks it), which would hide the page of a client with this code.
    /// </summary>
    public static IReadOnlySet<string> ReservedCodes { get; } =
        new HashSet<string>([Entities.Constants.Product.Id, "accueil", "registre", "catalogue", "nouveau", "deployer", "deploiement", "operations", "alertes", "alerts", "registry", "catalog", "partners", "new", "support", "runs", "sondes", "detected", "compose"],
            StringComparer.Ordinal);

    /// <summary>Code: lowercase, digits, "_" and "-", 1 to 40 characters, starts with a letter or a digit; never a reserved code.</summary>
    public static string? Code(string? value) =>
        value is null || !CodeRegex().IsMatch(value) ? Messages.Clients_Validation_Code
        : ReservedCodes.Contains(value) ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_Validation_CodeReserved, value)
        : null;

    /// <summary>
    ///     Codes of already registered clients that became reserved after an upgrade ("alertes"…), sorted: their page is hidden by
    ///     a page of the app. Upgrade check: they are listed, a new code is chosen for them, nothing is renamed automatically.
    /// </summary>
    public static IReadOnlyList<string> ReservedAmong(IEnumerable<string> codes) =>
        [.. codes.Where(ReservedCodes.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Is the code valid? (import: a pool whose name cannot serve as a code is reported, not imported).</summary>
    public static bool IsCode(string? value) => Code(value) is null;

    /// <summary>Proxmox pool (pve-poolid format): letters, digits, ".", "_" and "-", 1 to 40 characters.</summary>
    public static string? Pool(string? value) =>
        value is not null && RegexPatterns.PoolId().IsMatch(value) ? null : Messages.Clients_Validation_Pool;

    public static string? Name(string? value) =>
        value is not { Length: >= 2 and <= 200 } || value.Trim().Length != value.Length ? Messages.Clients_Validation_Name
        : Services.ClientOperationRules.TemplateMarker(value) is { } marker ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Validation_JinjaMarker, marker)
        : null;

    /// <summary>Application version: empty, or 40 characters at most ("1.3.0"), without spaces.</summary>
    public static string? Version(string? value) =>
        string.IsNullOrEmpty(value) || VersionRegex().IsMatch(value) ? null : Messages.Clients_Validation_Version;

    /// <summary>Complete page (the code is only checked at creation: it never changes afterwards).</summary>
    public static string? Upsert(ClientUpsertRequest request, bool isCreate)
    {
        if (isCreate && Code(request.Code) is { } code)
            return code;
        if (Name(request.Name) is { } name)
            return name;
        if (string.IsNullOrWhiteSpace(request.DatacenterId))
            return Messages.Clients_Validation_Datacenter;
        if (Pool(request.Pool) is { } pool)
            return pool;
        if (request.SemaphoreProjectId is < 1 || request.SemaphoreEnvironmentId is < 1)
            return Messages.Clients_Validation_Semaphore;
        if (request.SemaphoreEnvironmentId is not null && request.SemaphoreProjectId is null)
            return Messages.Clients_Validation_SemaphoreProject;
        if (request.GuacamoleGroup is { Length: > 200 } || request.UptimeFilter is { Length: > 200 })
            return Messages.Clients_Validation_Filter;
        if (Version(request.AppVersion) is { } version)
            return version;
        if (request.Contact is { Length: > 500 })
            return Messages.Clients_Validation_Contact;
        if (MaintenanceWindow(request.MaintenanceWindow) is { } window)
            return window;
        return request.Notes is { Length: > 2000 } ? Messages.Clients_Validation_Notes : null;
    }

    /// <summary>Maintenance window: empty, or readable ("mar,jeu 20:00-23:00", several slots separated by semicolons), 200 characters at most.</summary>
    public static string? MaintenanceWindow(string? window) =>
        string.IsNullOrWhiteSpace(window) ? null
        : window.Length > 200 || Services.MaintenanceWindow.Parse(window) is null ? Messages.Clients_Validation_MaintenanceWindow
        : null;

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,39}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodeRegex();

    [GeneratedRegex(@"^[0-9A-Za-z][0-9A-Za-z._+-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();
}
