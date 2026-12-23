using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>Rules of a probe, shared by front end and API; the API always revalidates. First error message, or null.</summary>
public static partial class ProbeValidator
{
    public const int MaxConditions = 200;

    /// <summary>Bounds of the name, the target and the number of failures before alert: also those announced by the MCP schema.</summary>
    public const int MaxName = 100;
    public const int MaxTarget = 500;
    public const int MaxAlertAfterFailures = 20;

    public static string? Probe(ProbeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ClientCodeText(request.ClientCode))
            return Messages.Validation_Probe_Client;
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxName || name.Any(char.IsControl))
            return Messages.Validation_Probe_Name;
        var target = request.Target?.Trim() ?? "";
        if (target.Length is 0 or > MaxTarget || target.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return Messages.Validation_Probe_Target;
        // Gatus replaces "${VAR}" in the whole file before reading it: such free text would expose the WILCO_… variables (SSH passwords, tokens, webhooks).
        if (HasVariable(name) || HasVariable(target) || request.Conditions.Any(HasVariable) || HasVariable(request.Options.Body)
            || request.Options.Headers.Any(HasVariable) || HasVariable(request.Options.DnsQueryName) || HasVariable(request.Options.SshUsername))
            return Messages.Validation_Probe_Variable;
        if (request.IntervalSeconds is < 5 or > 86400)
            return Messages.Validation_Probe_Interval;
        if (SchemeMismatch(request.Type, target))
            return Messages.Validation_Probe_Scheme;
        // Gatus refuses [DOMAIN_EXPIRATION] under 5 minutes (limit of the WHOIS/RDAP services).
        if (request.IntervalSeconds < 300 && (request.Type == ProbeType.DomainExpiration || request.Conditions.Any(c => c.Contains("[DOMAIN_EXPIRATION]", StringComparison.Ordinal))))
            return Messages.Validation_Probe_DomainInterval;
        if (request.AlertAfterFailures is < 0 or > MaxAlertAfterFailures)
            return Messages.Validation_Probe_Alert;
        if (request.Conditions.Count > MaxConditions || request.Conditions.Any(c => !Condition(c)))
            return Messages.Validation_Probe_Condition;
        if ((request.VmId is null) != string.IsNullOrWhiteSpace(request.DatacenterId))
            return Messages.Validation_Probe_Vm;
        if (request.Type == ProbeType.Ssh && string.IsNullOrWhiteSpace(request.Options.SshUsername))
            return Messages.Validation_Probe_Ssh;
        return Options(request.Options);
    }

    /// <summary>Schemes Gatus accepts for the type; a target without "://" is completed by wilco. Null: no scheme accepted (DNS, external).</summary>
    public static string[]? Schemes(ProbeType type) => type switch
    {
        ProbeType.Http or ProbeType.CertificateExpiration or ProbeType.DomainExpiration => ["http", "https"],
        ProbeType.Tcp => ["tcp"],
        ProbeType.Udp => ["udp"],
        ProbeType.Sctp => ["sctp"],
        ProbeType.Icmp => ["icmp"],
        ProbeType.Ssh => ["ssh"],
        ProbeType.StartTls => ["starttls"],
        ProbeType.Tls => ["tls"],
        ProbeType.Grpc => ["grpc", "grpcs"],
        ProbeType.WebSocket => ["ws", "wss"],
        _ => null
    };

    /// <summary>True if the target carries a scheme that is not that of the type ("tcp://…" for a website: Gatus would change the probe type).</summary>
    public static bool SchemeMismatch(ProbeType type, string target)
    {
        var at = target.IndexOf("://", StringComparison.Ordinal);
        if (at < 0)
            return false;
        var schemes = Schemes(type);
        return schemes is null || !schemes.Contains(target[..at], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Text that Gatus would replace by an environment variable (os.ExpandEnv): "${…}", "$NOM", "$1", "$$"…
    /// A "$" followed by another character (space, "/", end of text) stays as is.</summary>
    public static bool HasVariable(string? value) => value is not null && EnvExpansion().IsMatch(value);

    [GeneratedRegex(@"\$[A-Za-z0-9_{*#$@!?\-]")]
    private static partial Regex EnvExpansion();

    /// <summary>Client code written into the file: 1 to 64 characters, no space or control character, never a variable ("${", "$NOM").</summary>
    public static bool ClientCodeText(string? code) =>
        !string.IsNullOrWhiteSpace(code) && code.Length <= 64 && !code.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && !HasVariable(code);

    /// <summary>Options written into the file: bounded lengths, no control characters (the body keeps its line breaks and tabs).</summary>
    public static string? Options(ProbeOptions? options)
    {
        if (options is null)
            return null;
        static bool Line(string? v, int max) => v is null || (v.Length <= max && !v.Any(char.IsControl));
        var ok = Line(options.Method, 16) && Line(options.DnsQueryName, 255) && Line(options.DnsQueryType, 16) && Line(options.SshUsername, 100)
                 && (options.Method is null || options.Method.All(char.IsAsciiLetter))
                 && (options.DnsQueryType is null || options.DnsQueryType.All(char.IsAsciiLetterOrDigit))
                 && options.Headers.Count <= 50 && options.Headers.All(h => Line(h, 1000))
                 && (options.Body is null || (options.Body.Length <= 10000 && options.Body.All(c => !char.IsControl(c) || c is '\n' or '\r' or '\t')));
        return ok ? null : Messages.Validation_Probe_Options;
    }

    /// <summary>A Gatus condition: "[WORD] operator value", 300 characters at most, on one line.</summary>
    public static bool Condition(string? value) =>
        value is { Length: > 0 and <= 300 } && value.Trim().StartsWith('[') && value.Contains(']', StringComparison.Ordinal)
        && !value.Any(char.IsControl);

    public static string? Alerts(ProbeClientAlerts alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        return !ClientCodeText(alerts.ClientCode) ? Messages.Validation_Probe_Client
            : !string.IsNullOrWhiteSpace(alerts.EmailTo) && (IntegrationValidator.Email(alerts.EmailTo.Trim()) is not null || HasVariable(alerts.EmailTo))
                ? Messages.Validation_Probe_Email
                : null;
    }

    /// <summary>Path of the file on the host: absolute, without "..", without control characters, in .yaml or .yml.</summary>
    public static string? ConfigPath(string? path)
    {
        var p = path?.Trim() ?? "";
        var ok = p.Length is > 1 and <= 255 && p[0] == '/' && !p.Any(char.IsControl) && !p.Split('/').Contains("..")
                 && (p.EndsWith(".yaml", StringComparison.Ordinal) || p.EndsWith(".yml", StringComparison.Ordinal));
        return ok ? null : Messages.Validation_Gatus_Path;
    }
}
