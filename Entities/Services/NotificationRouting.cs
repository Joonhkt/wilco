using System.Security.Cryptography;
using System.Text;
using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Who a notification row kept for the bell is addressed to.</summary>
public enum BellPostScope
{
    /// <summary>The people who see this datacenter (identifier).</summary>
    Datacenter,

    /// <summary>The people who see this client (code).</summary>
    Client,

    /// <summary>The people who have this capability on "all" (request to the administrators, lab reminder, security).</summary>
    Capability,

    /// <summary>One person (recipient's email address).</summary>
    Person,

    /// <summary>One person by their identifier (without a verified email address, they still get their bell).</summary>
    User
}

/// <summary>
///     What a sending counts as for the bell: new occurrence (the row of the same object is updated and rings again), reminder of a
///     lasting event (nothing more), or end of the event ("Recovered": only the chosen channels, the row stays).
/// </summary>
public enum BellPostKind
{
    New,
    Reminder,
    Recovered
}

/// <summary>
///     Every notification also in the bell, and through every channel: family of each kind of notification, people who can receive it
///     (according to their rights, never a person who does not see the object) and each one's choice (family × channel), otherwise
///     the default of their profiles, otherwise that of wilco.
/// </summary>
public static class NotificationRouting
{
    /// <summary>Family of an event of Settings › Notifications; null: unknown.</summary>
    public static BellFamily? FamilyOfEvent(string eventId) => eventId switch
    {
        NotificationCatalog.NodeOffline or NotificationCatalog.QuorumLost or NotificationCatalog.HostAbove or NotificationCatalog.StorageFull
            or NotificationCatalog.StorageUnreachable or NotificationCatalog.HaError or NotificationCatalog.Certificate
            or NotificationCatalog.UpdatesPending => BellFamily.Nodes,
        NotificationCatalog.BackupFailed or NotificationCatalog.BackupMissed or NotificationCatalog.BackupWarnings or NotificationCatalog.BackupEach
            or NotificationCatalog.PbsFullSoon or NotificationCatalog.VmNoBackup => BellFamily.Backups,
        NotificationCatalog.TaskFailed or NotificationCatalog.Maintenance or NotificationCatalog.VmLocked or NotificationCatalog.DockerStopped
            or NotificationCatalog.DockerFailing or NotificationCatalog.DockerHostUnreadable => BellFamily.Operations,
        NotificationCatalog.LaboExpiring or NotificationCatalog.LaboExtension => BellFamily.Labo,
        NotificationCatalog.ClientCheckFailed => BellFamily.Clients,
        NotificationCatalog.LocalLoginBlocked or NotificationCatalog.ApiToken or NotificationCatalog.TokenArming or NotificationCatalog.PersonPending
            or NotificationCatalog.AdminGranted or NotificationCatalog.BreakGlassLogin or NotificationCatalog.AccessRequest
            or NotificationCatalog.RightsRequestExpired => BellFamily.Admin,
        NotificationCatalog.VulnerabilityFixAvailable => BellFamily.Vulnerabilities,
        _ => null
    };

    /// <summary>
    ///     Already in the bell through its own source (unreachable node, client alert, new admin, access request, fix released, Logs
    ///     alert): never twice. A mail that carries a secret (code, personal link) never goes there either (arming code rule).
    /// </summary>
    public static bool ShownElsewhere(string? kind) => kind is NotificationCatalog.NodeOffline or NotificationCatalog.ClientCheckFailed
        or NotificationCatalog.AdminGranted or NotificationCatalog.AccessRequest or NotificationCatalog.VulnerabilityFixAvailable or AuditEntityTypes.LogAlert;

    /// <summary>
    ///     Family of a direct sending (mail to a person, request to the administrators, report mail), according to the object of its
    ///     link; <paramref name="personal" />: written to a person (their jobs go under "Tasks").
    /// </summary>
    public static BellFamily FamilyOfLink(string? entityType, bool personal) => entityType switch
    {
        AuditEntityTypes.LaboEnvironment => BellFamily.Labo,
        "backup-job" => BellFamily.Backups,
        "health" => BellFamily.Nodes,
        "report-mail" => BellFamily.Operations,
        null => personal ? BellFamily.Admin : BellFamily.Operations,
        _ => personal ? BellFamily.Tasks : BellFamily.Operations
    };

    /// <summary>Capability on "all" that opens a family when the notification targets neither a datacenter, a client nor a person.</summary>
    public static string CapabilityOf(BellFamily family) => family switch
    {
        BellFamily.Clients => Capabilities.ClientsView,
        BellFamily.Admin => Capabilities.RightsManage,
        BellFamily.Labo => Capabilities.LaboExtensions,
        _ => Capabilities.Infrastructure
    };

    /// <summary>
    ///     Can the person receive this notification? Same rule as for seeing the object: datacenter (infrastructure on that datacenter),
    ///     client (see it), capability on "all", or the person themselves (their address). Without computed rights: never, except to
    ///     themselves.
    /// </summary>
    public static bool Covers(BellPostScope scope, string scopeId, EffectiveAccessDto? access, string? email) => scope switch
    {
        BellPostScope.Person => email is { Length: > 0 } && string.Equals(email.Trim(), scopeId, StringComparison.OrdinalIgnoreCase),
        _ when access is null || !access.Active => false,
        BellPostScope.User => string.Equals(access.PrincipalId, scopeId, StringComparison.Ordinal),
        BellPostScope.Datacenter => AccessRules.Allows(access.Grants, Capabilities.Infrastructure, ScopeType.Datacenter, scopeId, scopeId),
        BellPostScope.Client => AccessRules.Allows(access.Grants, Capabilities.ClientsView, ScopeType.Client, scopeId),
        _ => AccessRules.Allows(access.Grants, scopeId, ScopeType.All, null)
    };

    /// <summary>
    ///     Is a kept sending also mailed to whoever chose mail for its family? Not when it is written to a person by a direct mail
    ///     (<paramref name="mailedDirectly" />, or "person" scope), which they already received.
    /// </summary>
    public static bool ChosenMail(BellPostScope scope, bool mailedDirectly) => !mailedDirectly && scope != BellPostScope.Person;

    /// <summary>Channels a person sets themselves: all of them (bell, mail, their Teams, their webhook); a value outside the list is not one.</summary>
    public static bool PersonalRoute(NotificationRoute route) => Enum.IsDefined(route);

    /// <summary>wilco's default, without a choice from the person or their profiles: bell yes, mail no (it already goes to the messaging recipients).</summary>
    public static bool DefaultOf(NotificationRoute route) => route == NotificationRoute.Bell;

    /// <summary>
    ///     Effective choice: the person's; otherwise, if one of their profiles has a default for this family and channel, yes as soon as
    ///     one profile says yes (several profiles: the most open); otherwise wilco's default.
    /// </summary>
    public static bool Enabled(BellFamily family, NotificationRoute route, IReadOnlyDictionary<(BellFamily, NotificationRoute), bool> personal,
        IReadOnlyDictionary<string, IReadOnlyDictionary<(BellFamily, NotificationRoute), bool>> profileDefaults, IEnumerable<string> profiles)
    {
        ArgumentNullException.ThrowIfNull(personal);
        ArgumentNullException.ThrowIfNull(profileDefaults);
        ArgumentNullException.ThrowIfNull(profiles);
        if (personal.TryGetValue((family, route), out var mine))
            return mine;
        var set = profiles.Select(p => profileDefaults.TryGetValue(p, out var d) && d.TryGetValue((family, route), out var on) ? on : (bool?)null)
            .OfType<bool>().ToList();
        return set.Count > 0 ? set.Contains(true) : DefaultOf(route);
    }

    /// <summary>Prefix of the bell keys of a family (read by <see cref="BellRules.FamilyOf" />).</summary>
    public static string Prefix(BellFamily family) => family switch
    {
        BellFamily.Clients => "clients",
        BellFamily.Tasks => "tasks",
        BellFamily.Admin => "admin",
        BellFamily.Vulnerabilities => "vuln",
        BellFamily.Backups => "backups",
        BellFamily.Operations => "ops",
        BellFamily.Labo => "labo",
        _ => "nodes"
    };

    /// <summary>Stable key of a kept notification ("ops:post:&lt;fingerprint&gt;"): same kind, same object, same audience = a single row.</summary>
    public static string Key(BellFamily family, params string?[] parts)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts.Select(p => p ?? ""))));
        return $"{Prefix(family)}:post:{Convert.ToHexStringLower(hash.AsSpan(0, 12))}";
    }
}
