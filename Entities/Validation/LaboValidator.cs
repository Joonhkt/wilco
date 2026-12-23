using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Lab rules, shared by the UI and the API (which always revalidates).</summary>
public static partial class LaboValidator
{
    /// <summary>Maximum length of the note of an environment.</summary>
    public const int NoteMaxLength = 200;

    /// <summary>Maximum length of an environment name (<c>EnvNameRegex</c> rule), set on the field to limit while typing.</summary>
    public const int EnvironmentNameMaxLength = 31;

    /// <summary>Maximum length of a snapshot name (<c>SnapshotRegex</c> rule).</summary>
    public const int SnapshotNameMaxLength = 30;

    /// <summary>Note of an environment: optional, one line of <see cref="NoteMaxLength" /> characters at most.</summary>
    public static string? Note(string? value) =>
        string.IsNullOrEmpty(value) || (value.Length <= NoteMaxLength && !value.Contains('\n', StringComparison.Ordinal)) ? null : Messages.Validation_LaboNote;

    /// <summary>Environment name: lowercase, digits, hyphens (used for VM names).</summary>
    public static string? EnvironmentName(string? value) =>
        value is not null && EnvNameRegex().IsMatch(value) ? null : Messages.Validation_LaboEnvName;

    /// <summary>
    ///     Application version of an environment: empty, or a registry version (<see cref="ClientValidator.Version" />) whose major can be
    ///     read ("1.3.0", never "abc"), so that its channel badge is displayed.
    /// </summary>
    public static string? AppVersion(string? value) =>
        string.IsNullOrEmpty(value) ? null
        : ClientValidator.Version(value) ?? (AppChannels.Major(value) is null ? Messages.Labo_Validation_VersionMajor : null);

    /// <summary>Personal snapshot name (prefixed "perso-" on the Proxmox side).</summary>
    public static string? SnapshotName(string? value) =>
        value is not null && SnapshotRegex().IsMatch(value) ? null : Messages.Validation_LaboSnapshot;

    /// <summary>Personal snapshot name already taken by another one of the environment (refused before sending, as the API does).</summary>
    public static string? SnapshotNameTaken(string? value, IEnumerable<string> existing) =>
        value is not null && existing.Any(n => string.Equals(n, value, StringComparison.Ordinal))
            ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_LaboSnapshotTaken, value)
            : null;

    public static string? Settings(LaboSettingsDto settings)
    {
        if (string.IsNullOrWhiteSpace(settings.DatacenterId))
            return Messages.Validation_LaboDatacenter;
        if (!PoolRegex().IsMatch(settings.Pool))
            return Messages.Validation_LaboPool;
        if (!string.IsNullOrEmpty(settings.Storage) && ProxmoxValidator.StorageId(settings.Storage) is { } storage)
            return storage;
        if (!string.IsNullOrEmpty(settings.Bridge) && !RegexPatterns.Bridge().IsMatch(settings.Bridge))
            return Messages.Validation_Bridge;
        if (ProxmoxValidator.VlanTag(settings.VlanTag) is { } vlanError)
            return vlanError;
        if (Schedule(settings) is { } scheduleError)
            return scheduleError;
        // No space or control character (otherwise a line break would pass into the cloud-init account).
        if (settings.AdminUser is not { Length: >= 1 and <= 40 } || settings.AdminUser.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return Messages.Validation_LaboAdminUser;
        return Capacity(settings) ?? Lifetime(settings) ?? Vlan(settings) ?? Guacamole(settings);
    }

    /// <summary>
    ///     RDP in the browser: a Guacamole connection group is required if the option is enabled (identifier of 64 characters at most,
    ///     never the "ROOT" root: the lab connections stay filed apart).
    /// </summary>
    public static string? Guacamole(LaboSettingsDto settings)
    {
        if (string.IsNullOrWhiteSpace(settings.GuacamoleGroup))
            return settings.GuacamoleEnabled ? Messages.Labo_Validation_GuacamoleGroup : null;
        return settings.GuacamoleGroup.Length > 64 || settings.GuacamoleGroup.Trim() != settings.GuacamoleGroup || settings.GuacamoleGroup.Any(char.IsControl)
                                                   || string.Equals(settings.GuacamoleGroup, "ROOT", StringComparison.Ordinal)
            ? Messages.Labo_Validation_GuacamoleGroup
            : null;
    }

    /// <summary>Shutdown and clean-state reset hours (0 to 23), reminder (0 to 30 days) and delay before deletion (0 to 90 days).</summary>
    public static string? Schedule(LaboSettingsDto settings) =>
        settings.ShutdownHour is < 0 or > 23 || settings.NightlyResetHour is < 0 or > 23 ? Messages.Validation_LaboHour
        : settings.ReminderDays is < 0 or > 30 || settings.GraceDays is < 0 or > 90 ? Messages.Validation_LaboDays
        : null;

    /// <summary>Capacity safeguards: RAM ceilings of the cluster and of a node (10 to 100%), of the lab (0 to 65,536 GB, 0: none).</summary>
    public static string? Capacity(LaboSettingsDto settings) =>
        settings.ClusterRamMaxPercent is < 10 or > 100 || settings.NodeRamMaxPercent is < 10 or > 100 || settings.LaboRamMaxGb is < 0 or > 65536
            ? Messages.Labo_Validation_Capacity
            : null;

    /// <summary>Lifetime (1 to 365 days), duration of an extension (1 to 365 days), self-service extensions (0 to 12).</summary>
    public static string? Lifetime(LaboSettingsDto settings) =>
        settings.LifetimeDays is < 1 or > 365 || settings.ExtensionDays is < 1 or > 365 || settings.MaxExtensions is < 0 or > 12
            ? Messages.Labo_Validation_Lifetime
            : null;

    /// <summary>
    ///     VLAN range during input (message as soon as typed): a typed bound outside 2 to 4094, or a start after the end, gives the message of
    ///     <see cref="Vlan" />; an empty field is not an error yet (saving requires it).
    /// </summary>
    public static string? VlanRangeTyped(int? start, int? end) =>
        start is < 2 or > 4094 || end is < 2 or > 4094 || (start is { } first && end is { } last && first > last) ? Messages.Labo_Validation_VlanRange : null;

    /// <summary>VLAN range of the environments: required if the option is enabled, 2 to 4094, start before end.</summary>
    public static string? Vlan(LaboSettingsDto settings)
    {
        if (settings.VlanRangeStart is null && settings.VlanRangeEnd is null)
            return settings.VlanPerEnvironment ? Messages.Labo_Validation_VlanRange : null;
        return settings.VlanRangeStart is not { } start || settings.VlanRangeEnd is not { } end || start is < 2 or > 4094 || end is < 2 or > 4094 || start > end
            ? Messages.Labo_Validation_VlanRange
            : null;
    }

    /// <summary>Access row to a template: a template, and a designated person or group (nothing for "everyone").</summary>
    public static string? TemplateAccess(LaboTemplateAccessRequest request)
    {
        if (request.TemplateVmId < 100)
            return Messages.Labo_Validation_AccessTemplate;
        if (!Enum.IsDefined(request.PrincipalType))
            return Messages.Labo_Validation_AccessPrincipal;
        return request.PrincipalType == LaboPrincipalType.Everyone
            ? string.IsNullOrEmpty(request.PrincipalId) ? null : Messages.Labo_Validation_AccessPrincipal
            : request.PrincipalId is { Length: >= 1 and <= 100 } && request.PrincipalId.Trim() == request.PrincipalId
                ? null
                : Messages.Labo_Validation_AccessPrincipal;
    }

    /// <summary>Reason of an extension request to the administrators: 5 to 1000 characters.</summary>
    public static string? ExtensionReason(string? reason) =>
        reason?.Trim() is { Length: >= 5 and <= 1000 } ? null : Messages.Labo_Validation_ExtensionReason;

    /// <summary>Administrators' answer: optional for an approval (1000 characters at most), reason of 5 to 1000 characters for a refusal.</summary>
    public static string? ExtensionResponse(string? response, bool refusal) =>
        refusal
            ? response?.Trim() is { Length: >= 5 and <= 1000 } ? null : Messages.Labo_Validation_ExtensionRefusal
            : (response?.Length ?? 0) <= 1000 ? null : Messages.Labo_Validation_ExtensionRefusal;

    public static string? Model(LaboModelRequest request)
    {
        // Trimmed value: it is the one saved (two spaces do not make a name).
        if (request.Name?.Trim() is not { Length: >= 2 and <= 80 })
            return Messages.Validation_LaboModelName;
        if (request.Description.Length > 500)
            return Messages.Validation_Description;
        if (request.Vms.Count is < 1 or > 6 || request.Vms.Any(v => v.TemplateVmId < 100 || v.Role.Trim().Length is < 1 or > 60))
            return Messages.Validation_LaboModelVms;
        // Built-in or custom role: the API checks that it exists (as for a quota).
        return request.Profiles.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 40) ? Messages.Validation_Profile : null;
    }

    /// <summary>Quota of a role (built-in or custom: the API checks that it exists): bounds of the environments, of the RAM and of the duration.</summary>
    public static string? Quota(LaboQuotaDto quota) =>
        string.IsNullOrWhiteSpace(quota.Profile) || quota.Profile.Length > 40
            ? Messages.Validation_Profile
            : quota.MaxEnvironments is < 0 or > 20 || quota.MaxMemoryMb is < 0 or > 512 * 1024 || quota.MaxDays is < 1 or > 365
                ? Messages.Validation_LaboQuota
                : null;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,30}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex EnvNameRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,29}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,39}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PoolRegex();
}
