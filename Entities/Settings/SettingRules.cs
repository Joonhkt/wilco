using System.Collections.Frozen;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Settings;

/// <summary>Validation and reading of setting values (pure core, shared by the page and the API).</summary>
public static partial class SettingRules
{
    /// <summary>Maximum length of a text setting without a declared bound.</summary>
    public const int DefaultTextMax = 500;

    /// <summary>Length of the app_settings.value column: no longer text is accepted, whatever the declared bound (otherwise error 500).</summary>
    public const int TextColumnMax = 2000;

    /// <summary>
    ///     Normalized value (numbers in invariant culture, "true" / "false", text without surrounding spaces), or the error to show.
    /// </summary>
    public static (string? Value, string? Error) Normalize(SettingDefinition definition, string? input)
    {
        var text = (input ?? "").Trim();
        switch (definition.Type)
        {
            case SettingType.Integer:
                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
                    return (null, F(Messages.Error_Setting_NotInteger, Text.T(definition.Label)));
                return Bounds(definition, integer) ?? (integer.ToString(CultureInfo.InvariantCulture), null);

            case SettingType.Decimal:
                if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    return (null, F(Messages.Error_Setting_NotNumber, Text.T(definition.Label)));
                return Bounds(definition, number) ?? (number.ToString("0.####", CultureInfo.InvariantCulture), null);

            case SettingType.Boolean:
                return text.ToLowerInvariant() switch
                {
                    "true" or "1" or "oui" => ("true", null),
                    "false" or "0" or "non" => ("false", null),
                    _ => (null, F(Messages.Error_Setting_NotBoolean, Text.T(definition.Label)))
                };

            case SettingType.Choice:
                var choice = definition.Choices?.FirstOrDefault(c => string.Equals(c.Value, text, StringComparison.OrdinalIgnoreCase));
                return choice is null
                    ? (null, F(Messages.Error_Setting_Choice, Text.T(definition.Label), string.Join(", ", (definition.Choices ?? []).Select(c => Text.T(c.Label)))))
                    : (choice.Value, null);

            case SettingType.MultiChoice:
                var wanted = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var unknown = wanted.FirstOrDefault(w => !(definition.Choices ?? []).Any(c => string.Equals(c.Value, w, StringComparison.OrdinalIgnoreCase)));
                return unknown is not null
                    ? (null, F(Messages.Error_Setting_Choice, Text.T(definition.Label), string.Join(", ", (definition.Choices ?? []).Select(c => Text.T(c.Label)))))
                    : (ToMultiValue(definition.Choices, wanted), null);

            default:
                var max = (int)Math.Min(definition.Max ?? DefaultTextMax, TextColumnMax);
                if (text.Length > max)
                    return (null, F(Messages.Error_Setting_TooLong, Text.T(definition.Label), max));
                // Invisible character or change of writing direction (name, support link displayed backwards): refused; line breaks
                // and tabs of multi-line lists remain allowed.
                if (text.Any(c => c is not ('\r' or '\n' or '\t') && HiddenCharacters.Is(c)))
                    return (null, F(Messages.Error_Setting_HiddenCharacters, Text.T(definition.Label)));
                // Application name: not empty, no braces (string.Format) or control character (mail headers).
                if (definition.Key == IdentitySettings.AppName.Key && !AppIdentity.IsValid(text))
                    return (null, F(Messages.Error_Setting_AppName, Text.T(definition.Label)));
                // Support link: a complete web address (http or https), or nothing.
                if (definition.Key == IdentitySettings.SupportUrl.Key && BrandRules.SupportUrlError(text) is { } urlError)
                    return (null, urlError);
                // Firmware catalog: each entry readable (name|version|image address).
                if (definition.Key == MaterielSettings.FirmwareCatalog.Key && NodeHardwareRules.CatalogError(text) is { } catalogError)
                    return (null, catalogError);
                // Proxmox groups of roles: never a group that wilco keeps for itself.
                if (definition.Key == ZoneSettings.IdentityRoleGroups.Key && Services.IdentityPrep.ReservedRoleGroup(text) is { } reserved)
                    return (null, F(Messages.Error_Setting_ReservedGroup, Text.T(definition.Label), reserved));
                // Release channels: each channel readable (name|color|major), no duplicate name or major.
                if (definition.Key == ClientsSettings.Channels.Key && AppChannels.CatalogError(text) is { } channelsError)
                    return (null, channelsError);
                // Zones and prefix of the client network: exactly 3 readable zones, an "A.B" prefix (client addressing plan).
                if (definition.Key == ClientsSettings.NetworkZones.Key && Services.ClientNetworkPlan.ZonesError(text) is { } zonesError)
                    return (null, zonesError);
                if (definition.Key == ClientsSettings.NetworkPrefix.Key && Services.ClientNetworkPlan.PrefixError(text) is { } prefixError)
                    return (null, prefixError);
                // Custom service types: each type readable (name: ports or words of the name).
                if (definition.Key == ServicesSettings.CustomTypes.Key && Services.ServiceCategories.TypesError(text) is { } typesError)
                    return (null, typesError);
                // LXC installation script of the connector: full https without any character the shell would interpret (pasted as root on a
                // node), or nothing; refused here rather than silently ignored by "Add a production".
                if (definition.Key == ZoneSettings.ConnecteurLxcScript.Key && text.Length > 0 && ShellUrlError(text, Text.T(definition.Label)) is { } scriptError)
                    return (null, scriptError);
                // cloudbase-init installer: a full https address (written into the PowerShell script of Windows templates).
                if (definition.Key == ModelesSettings.CloudbaseUrl.Key && !WindowsUnattend.IsHttpsUrl(text))
                    return (null, F(Messages.Error_Setting_HttpsUrl, Text.T(definition.Label)));
                // Helper-Scripts catalog: a full https address to an allowed host (read again every night by the server).
                if (definition.Key == HelperScriptsSettings.Source.Key && !HelperScriptRules.IsCatalogUrl(text))
                    return (null, F(Messages.Error_Setting_HttpsUrl, Text.T(definition.Label)));
                // SHA-256 checksum of cloudbase-init: 64 hexadecimal characters or nothing (written as is into the PowerShell script).
                if (definition.Key == ModelesSettings.CloudbaseSha256.Key && text.Length > 0 && !WindowsUnattend.IsSha256(text))
                    return (null, F(Messages.Error_Setting_Sha256, Text.T(definition.Label)));
                // Storage of the QEMU agent snippets: a Proxmox identifier, or nothing (the argument goes as is to the node script).
                if (definition.Key == ModelesSettings.SnippetsStorage.Key && text.Length > 0 && ProxmoxValidator.StorageId(text) is { } storageError)
                    return (null, storageError);
                // Business days of the load: each day from 1 (Monday) to 7 (Sunday); an unreadable input silently fell back to Monday-Friday.
                if (definition.Key == ChargeSettings.CapacityWorkDays.Key && !IsWorkDays(text))
                    return (null, F(Messages.Error_Setting_WorkDays, Text.T(definition.Label)));
                // Client machine sizes: "cores/GB of RAM/GB of disk".
                if (_MachineSizes.Contains(definition.Key) && !ClientMachineRules.TryParseSize(text, out _, out _, out _))
                    return (null, F(Messages.Error_Setting_MachineSize, Text.T(definition.Label)));
                // Time of the client backup: HH:mm, as the scheduler receives it.
                if (definition.Key == ClientsSettings.BackupTime.Key
                    && !TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    return (null, F(Messages.Error_Setting_Time, Text.T(definition.Label)));
                // Time of the host backup: unreadable, it silently fell back to 03:10.
                if (definition.Key == SauvegardeHoteSettings.Time.Key && !HostBackupRules.TryParseTime(text, out _))
                    return (null, F(Messages.Error_Setting_Time, Text.T(definition.Label)));
                // Time of the Health check: empty (interval only) or a readable time.
                if (definition.Key == HealthSettings.CheckTime.Key && text.Length > 0 && !HostBackupRules.TryParseTime(text, out _))
                    return (null, F(Messages.Error_Setting_Time, Text.T(definition.Label)));
                // Private addresses allowed for the compose.yaml of a new stack: an unreadable entry silently allowed nothing.
                if (definition.Key == DockerSettings.ComposeAllowed.Key && DockerRules.AllowListError(text) is { } wrongEntry)
                    return (null, F(Messages.Error_Setting_AllowList, Text.T(definition.Label), wrongEntry));
                // Passkey address: an IP, http or a name without a dot gave a passkey doomed to fail.
                if (definition.Key == ZoneSettings.PasskeyOrigin.Key && PasskeyOriginRules.Error(text) is { } originError)
                    return (null, originError);
                // Application address: full https, without path or parameter (mail links, OpenID return addresses).
                if (definition.Key == SecuritySettings.PublicAddress.Key && Services.PublicAddressRules.Error(text) is { } addressError)
                    return (null, addressError);
                // Trusted proxies of the API: an unreadable entry was silently ignored.
                if ((definition.Key == SecuritySettings.TrustedProxies.Key || definition.Key == SecuritySettings.WebTrustedProxies.Key)
                    && Services.TrustedProxies.Error(text) is { } wrongProxy)
                    return (null, F(Messages.Error_Setting_ProxyList, Text.T(definition.Label), wrongProxy));
                // Names of the UI certificate: a wrong name would make the creation of the self-signed certificate fail.
                if (definition.Key == SecuritySettings.WebCertificateNames.Key && Services.WebConfigurationRules.CertificateNamesError(text) is { } wrongName)
                    return (null, F(Messages.Error_Setting_CertificateNames, Text.T(definition.Label), wrongName));
                // Team tools of the Web links page: an entry without "Name=http(s) address" was silently ignored.
                if (definition.Key == InterfaceSettings.TeamLinks.Key && WebLinks.TeamToolsError(text) is { } wrongTool)
                    return (null, F(Messages.Error_Setting_TeamLinks, Text.T(definition.Label), wrongTool));
                // A single line: written into an .rdp file or a copied command, a line break added a line there.
                if (_SingleLine.Contains(definition.Key) && text.Any(char.IsControl))
                    return (null, F(Messages.Error_Setting_SingleLine, Text.T(definition.Label)));
                // User of the copied SSH command: pasted into a terminal, it carries no space, ";" or "$".
                if (definition.Key == FicheVmSettings.TermiusUser.Key && text.Length > 0 && !GuestServiceRules.IsSshUser(text))
                    return (null, F(Messages.Error_Setting_SshUser, Text.T(definition.Label)));
                // Link opened in the browser or read by the API: a full http(s) address, or nothing ("javascript:" refused).
                if (_WebLinks.Contains(definition.Key) && text.Length > 0 && !IsWebLink(text))
                    return (null, F(Messages.Error_Setting_WebLink, Text.T(definition.Label)));
                // Recipients of a mail: a wrong address made the whole send fail.
                if (_RecipientLists.Contains(definition.Key)
                    && BackupMailRules.Recipients(text).FirstOrDefault(a => IntegrationValidator.Email(a) is not null) is { } wrong)
                    return (null, F(Messages.Error_Setting_Email, Text.T(definition.Label), wrong));
                return (text, null);
        }
    }

    public static string? Validate(SettingDefinition definition, string? input) => Normalize(definition, input).Error;

    private static readonly HashSet<string> _MachineSizes = [ClientsSettings.MachineSizeS.Key, ClientsSettings.MachineSizeM.Key, ClientsSettings.MachineSizeL.Key];

    /// <summary>Readable business days: at least one, each from 1 to 7, comma-separated (spaces accepted).</summary>
    private static bool IsWorkDays(string text)
    {
        var days = text.Split(',', StringSplitOptions.TrimEntries);
        return days.All(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 7);
    }

    /// <summary>Texts written on a single line (.rdp file, copied SSH command).</summary>
    private static readonly HashSet<string> _SingleLine = new(StringComparer.Ordinal) { ClientsOperatorSettings.RdpUser.Key, FicheVmSettings.TermiusUser.Key };

    /// <summary>Web addresses (client page links, vulnerability databases): http or https.</summary>
    private static readonly HashSet<string> _WebLinks = new(StringComparer.Ordinal)
    {
        ClientsOperatorSettings.GuacamoleUrl.Key, ClientsOperatorSettings.GuacamoleLink.Key, ClientsOperatorSettings.PortalLink.Key,
        FaillesSettings.OsvUrl.Key, FaillesSettings.OsvSite.Key, FaillesSettings.DebianTrackerUrl.Key, FaillesSettings.DebianTrackerSite.Key,
        FaillesSettings.EndOfLifeUrl.Key
    };

    /// <summary>Full http(s) address, its wildcards ("{base}", "{client}") replaced by an example; no space or control character.</summary>
    public static bool IsWebLink(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return false;
        var sample = PlaceholderRegex().Replace(text.Replace("{base}", "https://exemple", StringComparison.Ordinal), "x");
        return Uri.TryCreate(sample, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.Host.Length > 0;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{[a-z]+\}", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex PlaceholderRegex();

    /// <summary>Lists of e-mail addresses (comma-separated): each one checked.</summary>
    private static readonly HashSet<string> _RecipientLists = new(StringComparer.Ordinal) { RapportMailSettings.Recipients.Key, MailSauvegardeSettings.Recipients.Key };

    /// <summary>
    ///     Pairs configured in order (the value of <c>Low</c> never exceeds that of <c>High</c>): start / end of VM IPs, then each
    ///     warning threshold before its critical threshold (or, for a decreasing reserve: days of a certificate, wear of an SSD, the critical
    ///     one below the warning).
    /// </summary>
    private static readonly (SettingDefinition Low, SettingDefinition High)[] _Ordered =
    [
        (NouvelleVmSettings.VmIpFrom, NouvelleVmSettings.VmIpTo),
        (HealthSettings.StorageWarningPercent, HealthSettings.StorageCriticalPercent),
        (HealthSettings.NodeRamPercent, HealthSettings.NodeRamCriticalPercent),
        (HealthSettings.CpuOvercommitWarning, HealthSettings.CpuOvercommitCritical),
        (HealthSettings.RamOvercommitWarning, HealthSettings.RamOvercommitCritical),
        (HealthSettings.CertificateCriticalDays, HealthSettings.CertificateWarningDays),
        (HealthSettings.SsdWearoutCriticalPercent, HealthSettings.SsdWearoutWarningPercent),
        (HealthSettings.LvmThinMetadataWarningPercent, HealthSettings.LvmThinMetadataCriticalPercent),
        (HealthSettings.CephCapacityWarningPercent, HealthSettings.CephCapacityCriticalPercent),
        (PbsSettings.AgeWarningHours, PbsSettings.AgeAlertHours),
        (FicheVmSettings.UsageWarningPercent, FicheVmSettings.UsageCriticalPercent),
        (DashboardSettings.RamThresholdPercent, DashboardSettings.CriticalPercent)
    ];

    /// <summary>The pairs configured in order (the page and the tests refer to them).</summary>
    public static IReadOnlyList<(SettingDefinition Low, SettingDefinition High)> OrderedPairs => _Ordered;

    /// <summary>
    ///     Refusal of a number that would cross the other bound of its pair ("VM IPs: from" beyond "to", warning threshold beyond the critical
    ///     threshold), based on the current values (<paramref name="current" />); null otherwise.
    /// </summary>
    public static string? OrderRefusal(SettingDefinition definition, long value, Func<SettingDefinition, long> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return OrderRefusal(definition, (double)value, d => current(d));
    }

    /// <inheritdoc cref="OrderRefusal(SettingDefinition, long, Func{SettingDefinition, long})" />
    public static string? OrderRefusal(SettingDefinition definition, double value, Func<SettingDefinition, double> current)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(current);
        foreach (var (low, high) in _Ordered)
        {
            if (definition.Key == low.Key && value > current(high))
                return F(Messages.Error_Setting_Max, Text.T(definition.Label), current(high));
            if (definition.Key == high.Key && value < current(low))
                return F(Messages.Error_Setting_Min, Text.T(definition.Label), current(low));
        }

        return null;
    }

    /// <summary>Reading of an already validated value; an unreadable value (database changed by hand) falls back to the default.</summary>
    public static long AsInteger(SettingDefinition definition, string value) =>
        long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : long.Parse(definition.Default, CultureInfo.InvariantCulture);

    /// <summary>Integer default of a setting: the value of a page before it reads the public settings.</summary>
    public static long DefaultInteger(SettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return AsInteger(definition, definition.Default);
    }

    /// <summary>Integer value of a setting in the public settings read at once; absent, unreadable or not read: its default.</summary>
    public static long IntegerOf(SettingDefinition definition, IReadOnlyDictionary<string, string>? values)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return AsInteger(definition, values?.GetValueOrDefault(definition.Key) ?? definition.Default);
    }

    public static double AsDecimal(SettingDefinition definition, string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : double.Parse(definition.Default, CultureInfo.InvariantCulture);

    public static bool AsBoolean(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Saved values that this version refuses ("Ignored" on the Settings page).</summary>
    public static IReadOnlyList<SettingDto> Ignored(IEnumerable<SettingDto> settings) =>
        [.. (settings ?? throw new ArgumentNullException(nameof(settings))).Where(s => s.IgnoredValue is not null)];

    /// <summary>
    ///     Ignored value brought back within this version's bounds ("Set 720 h"): the closest bound of an out-of-bounds number; null
    ///     for an unreadable or unbounded value (only "back to the default" is offered).
    /// </summary>
    public static string? NearestAccepted(SettingDto setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.IgnoredValue is not { } saved || setting.Type is not (SettingType.Integer or SettingType.Decimal)
            || !double.TryParse(saved.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return null;
        var bound = setting.Min is { } min && value < min ? min : setting.Max is { } max && value > max ? max : (double?)null;
        return bound is not { } b ? null
            : setting.Type == SettingType.Integer ? ((long)Math.Round(b)).ToString(CultureInfo.InvariantCulture)
            : b.ToString(CultureInfo.InvariantCulture);
    }

    private static (string? Value, string? Error)? Bounds(SettingDefinition definition, double value)
    {
        if (definition.Min is { } min && value < min)
            return (null, F(Messages.Error_Setting_Min, Text.T(definition.Label), Display(min, Unit(definition))));
        if (definition.Max is { } max && value > max)
            return (null, F(Messages.Error_Setting_Max, Text.T(definition.Label), Display(max, Unit(definition))));
        return null;
    }

    private static string? Unit(SettingDefinition definition) => definition.Unit is { Length: > 0 } unit ? Text.T(unit) : null;

    private static string Display(double value, string? unit) =>
        $"{value.ToString("#,0.####", CultureInfo.CurrentCulture)}{(string.IsNullOrEmpty(unit) ? "" : " " + Singular(value, unit))}";

    /// <summary>
    ///     "1 points" → "1 point": the unit written out (days, points, attempts) loses its "s" for 0 and 1; cases that do not follow
    ///     this rule have their singular written out, per language (<see cref="_FrenchSingulars" />, <see cref="_EnglishSingulars" />);
    ///     "ms", "Go" unchanged. The unit arrives already translated: the language is the person's.
    /// </summary>
    internal static string Singular(double value, string unit)
    {
        if (Math.Abs(value) >= 2)
            return unit;
        if ((Text.IsEnglish ? _EnglishSingulars : _FrenchSingulars).TryGetValue(unit, out var singular))
            return singular;
        return unit.Length > 3 && unit[^1] == 's' && unit.All(c => char.IsLetter(c) || c == '-') ? unit[..^1] : unit;
    }

    private static readonly FrozenDictionary<string, string> _FrenchSingulars = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["noyaux"] = "noyau", ["journaux"] = "journal", ["mois"] = "mois", ["fois"] = "fois"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _EnglishSingulars = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["entries"] = "entry", ["tries"] = "try", ["vulnerabilities"] = "vulnerability", ["copies"] = "copy", ["people"] = "person",
        ["analyses"] = "analysis"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Checked values of a multiple-choice setting ("demarrer,arreter" → two values), case as in the list; an unknown value is discarded.</summary>
    public static IReadOnlySet<string> MultiValues(IReadOnlyList<SettingChoice>? choices, string? stored)
    {
        var wanted = Services.TextRules.CommaList(stored);
        return (choices ?? []).Where(c => wanted.Contains(c.Value, StringComparer.OrdinalIgnoreCase)).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Stored value of a multiple-choice setting: the checked values of the list, in list order, comma-separated; nothing checked: empty.</summary>
    public static string ToMultiValue(IReadOnlyList<SettingChoice>? choices, IEnumerable<string> picked)
    {
        ArgumentNullException.ThrowIfNull(picked);
        var set = picked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return string.Join(',', (choices ?? []).Where(c => set.Contains(c.Value)).Select(c => c.Value));
    }

    /// <summary>Labels (French, to translate) of the checked values, in list order.</summary>
    public static IReadOnlyList<string> MultiLabels(IReadOnlyList<SettingChoice>? choices, string? stored)
    {
        var picked = MultiValues(choices, stored);
        return [.. (choices ?? []).Where(c => picked.Contains(c.Value)).Select(c => c.Label)];
    }

    /// <summary>
    ///     Why an address cannot be pasted into a command line: not an https address, credentials in the address
    ///     ("utilisateur:mot de passe@"), or a character the shell would interpret. <see cref="ShellUrlProblem.None" />: it is fine.
    ///     "?" and "&amp;" (address with parameters) are accepted because <see cref="QuoteForShell" /> then puts the address between single
    ///     quotes, the single quote itself being refused.
    /// </summary>
    public static ShellUrlProblem ShellSafeHttpsUrlProblem(string? value)
    {
        var brute = value?.Trim();
        if (string.IsNullOrEmpty(brute) || !Uri.TryCreate(brute, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return ShellUrlProblem.NotHttps;
        if (uri.UserInfo.Length > 0)
            return ShellUrlProblem.Credentials;
        return brute.All(c => char.IsAsciiLetterOrDigit(c) || "-._~:/%+=@?&".Contains(c, StringComparison.Ordinal)) ? ShellUrlProblem.None : ShellUrlProblem.Characters;
    }

    /// <summary>Absolute https address, without credentials, without space or character the shell would interpret (pasted into a command line).</summary>
    public static bool IsShellSafeHttpsUrl(string? value) => ShellSafeHttpsUrlProblem(value) == ShellUrlProblem.None;

    /// <summary>The address (already accepted by <see cref="IsShellSafeHttpsUrl" />) as is, or between single quotes when it carries "?" or "&amp;".</summary>
    public static string QuoteForShell(string url) => url.AsSpan().IndexOfAny('?', '&') >= 0 ? $"'{url}'" : url;

    /// <summary>Refusal message of a script address for the setting labelled <paramref name="label" />; null if it is fine.</summary>
    private static string? ShellUrlError(string? value, string label) => ShellSafeHttpsUrlProblem(value) switch
    {
        ShellUrlProblem.None => null,
        ShellUrlProblem.Credentials => F(Messages.Error_Setting_UrlCredentials, label),
        ShellUrlProblem.Characters => F(Messages.Error_Setting_UrlCharacters, label),
        _ => F(Messages.Error_Setting_HttpsUrl, label)
    };
}

/// <summary>Why a script address is refused (see <see cref="SettingRules.ShellSafeHttpsUrlProblem" />).</summary>
public enum ShellUrlProblem
{
    None,
    NotHttps,
    Credentials,
    Characters
}
