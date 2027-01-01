namespace Entities.Models;

/// <summary>
///     Possible values of <see cref="ErrorDetail.Code" />. These strings go out in the JSON and the calling code compares them: a value
///     never changes once published.
/// </summary>
public static class ApiErrorCodes
{
    // ── Generic refusals, modeled on HTTP statuses ─────────────────────────────────────────────────────────────────

    public const string BadRequest = "BAD_REQUEST";
    public const string ValidationError = "VALIDATION_ERROR";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string Forbidden = "FORBIDDEN";
    public const string NotFound = "NOT_FOUND";
    public const string Conflict = "CONFLICT";
    public const string RateLimited = "RATE_LIMITED";
    public const string InternalError = "INTERNAL_ERROR";

    /// <summary>wilco's PostgreSQL database unreachable or saturated (503): the call can be made again later.</summary>
    public const string DatabaseUnavailable = "DATABASE_UNAVAILABLE";

    // ── Web interface side (never returned by the API) ─────────────────────────────────────────────────────────────

    /// <summary>The API did not respond (network, timeout) or its response did not have the <see cref="ApiResponse{T}" /> shape.</summary>
    public const string TransportError = "TRANSPORT_ERROR";

    /// <summary>Error raised in the web interface (input refused, local exception), without a call to the API.</summary>
    public const string LocalError = "LOCAL_ERROR";

    // ── Actions refused or put on hold ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Action impossible in the VM's current state: starting it while it is running, for example.</summary>
    public const string InvalidState = "INVALID_STATE";

    /// <summary>The VM already has a running task; the person can choose to queue the action after it.</summary>
    public const string GuestBusy = "GUEST_BUSY";

    /// <summary>Irreversible action sent without the required confirmation input (the VM name, for example).</summary>
    public const string ConfirmationRequired = "CONFIRMATION_REQUIRED";

    /// <summary>
    ///     The action would take the administrator role away from someone: it is not applied, a request awaits the approval of a second
    ///     administrator (202 response, request identifier in <see cref="ErrorDetail.Context" />).
    /// </summary>
    public const string AdminConfirmationPending = "ADMIN_CONFIRMATION_PENDING";

    /// <summary>
    ///     A new vault rescue code would erase the previous copy, which the vault can no longer open; sent again with <c>giveUp</c> equal to
    ///     <see cref="ErrorDetail.Context" />, it accepts this very loss.
    /// </summary>
    public const string RescueCopyWouldBeLost = "RESCUE_COPY_WOULD_BE_LOST";

    // ── Arming of production datacenters ───────────────────────────────────────────────────────────────────────────

    /// <summary>Production datacenter not armed: no write goes to it.</summary>
    public const string DatacenterLocked = "DATACENTER_LOCKED";

    /// <summary>
    ///     No valid arming code to check: never requested, already used, replaced by a more recent one, or lost when the API
    ///     restarted. The web interface requests another one.
    /// </summary>
    public const string ArmingCodeRequired = "ARMING_CODE_REQUIRED";

    /// <summary>Arming code copied incorrectly; it remains valid for the remaining attempts.</summary>
    public const string ArmingCodeWrong = "ARMING_CODE_WRONG";

    /// <summary>
    ///     The passkey must sign this exact change, given in <see cref="ErrorDetail.Context" />: once signed, the same call is sent again.
    /// </summary>
    public const string PasskeySignatureRequired = "PASSKEY_SIGNATURE_REQUIRED";

    /// <summary>Arming code expired or too many failed attempts: the API erased it, the web interface requests another one.</summary>
    public const string ArmingCodeExpired = "ARMING_CODE_EXPIRED";

    // ── Proxmox and other called services ──────────────────────────────────────────────────────────────────────────

    /// <summary>Proxmox does not respond (network, DNS, TLS, timeout).</summary>
    public const string ProxmoxUnreachable = "PROXMOX_UNREACHABLE";

    /// <summary>Proxmox refuses wilco's API token (401 or 403).</summary>
    public const string ProxmoxAuthFailed = "PROXMOX_AUTH_FAILED";

    /// <summary>Proxmox responded, but with an error (4xx or 5xx).</summary>
    public const string ProxmoxError = "PROXMOX_ERROR";

    /// <summary>Task unknown to Proxmox (log purged, link too old): the log window displays "Task not found".</summary>
    public const string TaskNotFound = "TASK_NOT_FOUND";

    /// <summary>
    ///     Proxmox cannot mount this backup partition (encrypted, unknown file system): the Files window offers
    ///     to restore to a new VM.
    /// </summary>
    public const string BackupFilesUnreadable = "BACKUP_FILES_UNREADABLE";

    /// <summary>Connector (Semaphore, Guacamole, Uptime Kuma…) missing or disabled in the Integrations page.</summary>
    public const string ConnectorNotConfigured = "CONNECTOR_NOT_CONFIGURED";

    /// <summary>Connector configured, but unreachable, refusing authentication or whose response cannot be read.</summary>
    public const string ConnectorUnavailable = "CONNECTOR_UNAVAILABLE";

    /// <summary>Identity provider (OpenID) or directory unreachable.</summary>
    public const string SignInUnavailable = "SIGNIN_UNAVAILABLE";

    /// <summary>The audit can no longer be written: sensitive actions are refused (503), nothing was done.</summary>
    public const string AuditUnavailable = "AUDIT_UNAVAILABLE";

    // ── Settings and configuration ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The setting has changed since the value the person had in front of them (409); the MCP tool records "Parameter refused".</summary>
    public const string SettingChanged = "SETTING_CHANGED";

    /// <summary>Unknown setting key (404); the MCP tool records "Parameter refused".</summary>
    public const string SettingUnknown = "SETTING_UNKNOWN";

    /// <summary>Import of a configuration with encrypted secrets without its password: the screen displays the field.</summary>
    public const string ConfigurationPasswordRequired = "CONFIGURATION_PASSWORD_REQUIRED";

    /// <summary>Import of a configuration with encrypted secrets with a wrong password: the field stays displayed.</summary>
    public const string ConfigurationPasswordWrong = "CONFIGURATION_PASSWORD_WRONG";

    /// <summary>Import of a configuration where the file or the configuration in place has changed since the check: check again.</summary>
    public const string ConfigurationStale = "CONFIGURATION_STALE";

    /// <summary>Import of a configuration without the token of a check: check the file first.</summary>
    public const string ConfigurationNotVerified = "CONFIGURATION_NOT_VERIFIED";
}
