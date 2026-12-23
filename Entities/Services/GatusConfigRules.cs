using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Generates wilco.yaml for Gatus: endpoints grouped by customer, alerts per customer (group overrides). No secret: the Teams webhook,
///     the webhook address and the SSH passwords are <c>${WILCO_…}</c> environment variables read by Gatus.
///     Pure core, tested.
/// </summary>
public static partial class GatusConfigRules
{
    public const string TeamsDefaultVariable = "WILCO_TEAMS_DEFAULT";

    /// <summary>Quoted YAML text: escapes "\", """, line breaks, tabs and any other control character.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\u2028' or '\u2029': sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)); break;
                default:
                    if (char.IsControl(c))
                        sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }

        return sb.Append('"').ToString();
    }

    /// <summary>
    ///     Variable of a customer: "WILCO_TEAMS_ACME_SA" (uppercase, everything but letters and digits becomes "_"). A code with a "-"
    ///     ("acme-sa", which would give the same variable as "acme_sa") also gets a fingerprint of its code: "WILCO_TEAMS_ACME_SA_1A2B3C".
    /// </summary>
    public static string Variable(string kind, string clientCode)
    {
        ArgumentNullException.ThrowIfNull(clientCode);
        var name = $"WILCO_{kind}_{NonWord().Replace(clientCode.ToUpperInvariant(), "_")}";
        return clientCode.Contains('-', StringComparison.Ordinal)
            ? name + "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientCode)))[..6]
            : name;
    }

    /// <summary>Variable of the SSH password or of the token of a probe (by its number).</summary>
    public static string ProbeVariable(string kind, int id) => $"WILCO_{kind}_{id.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Names of the variables that the generated file expects from Gatus.</summary>
    public static IReadOnlyList<string> Variables(IReadOnlyList<ProbeDto> probes, IReadOnlyList<ProbeClientAlerts> alerts)
    {
        ArgumentNullException.ThrowIfNull(probes);
        ArgumentNullException.ThrowIfNull(alerts);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var used = ClientsAlerted(probes, alerts);
        if (used.Any(a => a.Teams))
            names.Add(TeamsDefaultVariable);
        foreach (var a in used)
        {
            if (a.Teams)
                names.Add(Variable("TEAMS", a.ClientCode));
            if (a.Webhook)
                names.Add(Variable("WEBHOOK", a.ClientCode));
        }

        foreach (var p in probes)
        {
            if (p.Type == ProbeType.Ssh)
                names.Add(ProbeVariable("SSH", p.Id));
            if (p.Type == ProbeType.External)
                names.Add(ProbeVariable("TOKEN", p.Id));
        }

        return [.. names];
    }

    /// <summary>The complete wilco.yaml file.</summary>
    public static string Generate(IReadOnlyList<ProbeDto> probes, IReadOnlyList<ProbeClientAlerts> alerts)
    {
        ArgumentNullException.ThrowIfNull(probes);
        ArgumentNullException.ThrowIfNull(alerts);
        var sb = new StringBuilder();
        sb.Append("# Généré par ").Append(AppIdentity.Name).Append(" : ne pas modifier à la main, le fichier est réécrit à chaque changement des sondes.\n");
        sb.Append("# Aucun secret ici : les variables ${WILCO_…} sont à poser dans l'environnement de Gatus.\n");
        var ordered = probes.OrderBy(p => p.ClientCode, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id).ToList();
        var endpoints = ordered.Where(p => p.Type != ProbeType.External).ToList();
        var externals = ordered.Where(p => p.Type == ProbeType.External).ToList();
        var byClient = alerts.ToDictionary(a => a.ClientCode, StringComparer.Ordinal);
        AppendAlerting(sb, ClientsAlerted(probes, alerts));
        if (endpoints.Count > 0)
        {
            sb.Append("endpoints:\n");
            foreach (var p in endpoints)
                AppendEndpoint(sb, p, byClient.GetValueOrDefault(p.ClientCode));
        }

        if (externals.Count > 0)
        {
            sb.Append("external-endpoints:\n");
            foreach (var p in externals)
            {
                sb.Append("  - name: ").Append(Quote(p.Name)).Append('\n');
                sb.Append("    group: ").Append(Quote(p.ClientCode)).Append('\n');
                AppendEnabled(sb, p);
                sb.Append("    token: ").Append(Quote("${" + ProbeVariable("TOKEN", p.Id) + "}")).Append('\n');
                sb.Append("    heartbeat:\n      interval: ").Append(Interval(p.IntervalSeconds)).Append('\n');
                AppendProbeAlerts(sb, p, byClient.GetValueOrDefault(p.ClientCode));
            }
        }

        if (endpoints.Count == 0 && externals.Count == 0)
            sb.Append("endpoints: []\n");
        return sb.ToString();
    }

    /// <summary>Gatus URL of a probe according to its type (Gatus's own scheme: tcp://, sctp://, icmp://, ssh://, starttls://, grpc:// or grpcs://…).</summary>
    public static string Url(ProbeType type, string target, bool grpcTls = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        var t = target.Trim();
        return type switch
        {
            ProbeType.Tcp => Scheme("tcp", t),
            ProbeType.Udp => Scheme("udp", t),
            ProbeType.Icmp => Scheme("icmp", t),
            ProbeType.Ssh => Scheme("ssh", t),
            ProbeType.StartTls => Scheme("starttls", t),
            ProbeType.Tls => Scheme("tls", t),
            ProbeType.Sctp => Scheme("sctp", t),
            ProbeType.Grpc => Scheme(grpcTls ? "grpcs" : "grpc", t),
            ProbeType.WebSocket => t.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? t : "wss://" + t,
            ProbeType.CertificateExpiration or ProbeType.DomainExpiration => t.Contains("://", StringComparison.Ordinal) ? t : "https://" + t,
            _ => t
        };
    }

    /// <summary>Conditions written: those of the probe, or the type's default ones when it has none.</summary>
    public static IReadOnlyList<string> Conditions(ProbeDto probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var own = probe.Conditions.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();
        if (own.Count > 0)
            return own;
        return probe.Type switch
        {
            ProbeType.Http or ProbeType.WebSocket => ["[STATUS] == 200"],
            ProbeType.Dns => ["[DNS_RCODE] == NOERROR"],
            ProbeType.Icmp => ["[CONNECTED] == true"],
            ProbeType.DomainExpiration => ["[DOMAIN_EXPIRATION] > 720h"],
            ProbeType.CertificateExpiration => ["[CERTIFICATE_EXPIRATION] > 240h"],
            ProbeType.Grpc => ["[CONNECTED] == true", "[BODY].status == SERVING"],
            ProbeType.External => [],
            _ => ["[CONNECTED] == true"]
        };
    }

    /// <summary>
    ///     Key that Gatus gives to the probe ("group_name", each part trimmed and lowercased, characters other than letters, digits, "_" and
    ///     "-" replaced by "-").
    /// </summary>
    public static string GatusKey(string group, string name) => Part(group) + "_" + Part(name);

    private static string Part(string text) => KeyChars().Replace(text.Trim().ToLowerInvariant(), "-");

    /// <summary>Is the Gatus key of (customer, name) already taken by one of these probes? "Site web" and "Site-web" give the same key.</summary>
    public static bool KeyTaken(IEnumerable<(string ClientCode, string Name)> others, string clientCode, string name)
    {
        ArgumentNullException.ThrowIfNull(others);
        var key = GatusKey(clientCode, name);
        return others.Any(o => string.Equals(GatusKey(o.ClientCode, o.Name), key, StringComparison.Ordinal));
    }

    private static string Scheme(string scheme, string target) => target.Contains("://", StringComparison.Ordinal) ? target : $"{scheme}://{target}";

    private static string Interval(int seconds) => $"{Math.Max(5, seconds).ToString(CultureInfo.InvariantCulture)}s";

    private static List<ProbeClientAlerts> ClientsAlerted(IReadOnlyList<ProbeDto> probes, IReadOnlyList<ProbeClientAlerts> alerts)
    {
        var withAlert = probes.Where(p => p.AlertAfterFailures > 0).Select(p => p.ClientCode).ToHashSet(StringComparer.Ordinal);
        return [.. alerts.Where(a => withAlert.Contains(a.ClientCode) && (a.Teams || a.Webhook || !string.IsNullOrWhiteSpace(a.EmailTo)))
            .OrderBy(a => a.ClientCode, StringComparer.Ordinal)];
    }

    private static void AppendAlerting(StringBuilder sb, List<ProbeClientAlerts> used)
    {
        if (used.Count == 0)
            return;
        sb.Append("alerting:\n");
        if (used.Any(a => a.Teams))
        {
            sb.Append("  teams-workflows:\n    webhook-url: ").Append(Quote("${" + TeamsDefaultVariable + "}")).Append("\n    overrides:\n");
            foreach (var a in used.Where(a => a.Teams))
                sb.Append("      - group: ").Append(Quote(a.ClientCode)).Append("\n        webhook-url: ").Append(Quote("${" + Variable("TEAMS", a.ClientCode) + "}")).Append('\n');
        }

        // "${VAR}" recipient (saved before validation existed): Gatus would expand a secret from its environment into it.
        if (used.Any(a => !string.IsNullOrWhiteSpace(a.EmailTo) && !ProbeValidator.HasVariable(a.EmailTo)))
        {
            // The SMTP settings (host, account, password) are those already set in the Gatus config; only the recipient overrides are written.
            sb.Append("  email:\n    overrides:\n");
            foreach (var a in used.Where(a => !string.IsNullOrWhiteSpace(a.EmailTo) && !ProbeValidator.HasVariable(a.EmailTo)))
                sb.Append("      - group: ").Append(Quote(a.ClientCode)).Append("\n        to: ").Append(Quote(a.EmailTo!.Trim())).Append('\n');
        }

        if (used.Any(a => a.Webhook))
        {
            sb.Append("  custom:\n    overrides:\n");
            foreach (var a in used.Where(a => a.Webhook))
                sb.Append("      - group: ").Append(Quote(a.ClientCode)).Append("\n        url: ").Append(Quote("${" + Variable("WEBHOOK", a.ClientCode) + "}")).Append('\n');
        }
    }

    private static void AppendProbeAlerts(StringBuilder sb, ProbeDto p, ProbeClientAlerts? client)
    {
        if (p.AlertAfterFailures <= 0 || client is null)
            return;
        var types = new List<string>();
        if (client.Teams)
            types.Add("teams-workflows");
        if (!string.IsNullOrWhiteSpace(client.EmailTo))
            types.Add("email");
        if (client.Webhook)
            types.Add("custom");
        if (types.Count == 0)
            return;
        sb.Append("    alerts:\n");
        foreach (var type in types)
            sb.Append("      - type: ").Append(type).Append("\n        failure-threshold: ").Append(p.AlertAfterFailures.ToString(CultureInfo.InvariantCulture))
                .Append("\n        send-on-resolved: true\n");
    }

    /// <summary>Paused probe: "enabled: false", Gatus no longer checks it and does not alert; active, nothing is written (default value).</summary>
    private static void AppendEnabled(StringBuilder sb, ProbeDto p)
    {
        if (p.Paused)
            sb.Append("    enabled: false\n");
    }

    private static void AppendEndpoint(StringBuilder sb, ProbeDto p, ProbeClientAlerts? client)
    {
        var o = p.Options;
        sb.Append("  - name: ").Append(Quote(p.Name)).Append('\n');
        sb.Append("    group: ").Append(Quote(p.ClientCode)).Append('\n');
        AppendEnabled(sb, p);
        sb.Append("    url: ").Append(Quote(Url(p.Type, p.Target, o.GrpcTls))).Append('\n');
        sb.Append("    interval: ").Append(Interval(p.IntervalSeconds)).Append('\n');
        if (p.Type == ProbeType.Http && !string.IsNullOrWhiteSpace(o.Method) && !string.Equals(o.Method, "GET", StringComparison.OrdinalIgnoreCase))
            sb.Append("    method: ").Append(Quote(o.Method.Trim().ToUpperInvariant())).Append('\n');
        if (p.Type is ProbeType.Http or ProbeType.WebSocket && !string.IsNullOrEmpty(o.Body))
            sb.Append("    body: ").Append(Quote(o.Body)).Append('\n');
        var headers = o.Headers.Select(h => h.Split(':', 2)).Where(h => h.Length == 2 && h[0].Trim().Length > 0).ToList();
        if (p.Type == ProbeType.Http && headers.Count > 0)
        {
            sb.Append("    headers:\n");
            foreach (var h in headers)
                sb.Append("      ").Append(Quote(h[0].Trim())).Append(": ").Append(Quote(h[1].Trim())).Append('\n');
        }

        if (o.Insecure && (p.Type is ProbeType.Http or ProbeType.Tls or ProbeType.CertificateExpiration || p.Type == ProbeType.Grpc && (o.GrpcTls || p.Target.Trim().StartsWith("grpcs://", StringComparison.OrdinalIgnoreCase))))
            sb.Append("    client:\n      insecure: true\n");
        if (p.Type == ProbeType.Dns)
            sb.Append("    dns:\n      query-name: ").Append(Quote(string.IsNullOrWhiteSpace(o.DnsQueryName) ? p.Target : o.DnsQueryName.Trim()))
                .Append("\n      query-type: ").Append(Quote(string.IsNullOrWhiteSpace(o.DnsQueryType) ? "A" : o.DnsQueryType.Trim().ToUpperInvariant())).Append('\n');
        if (p.Type == ProbeType.Ssh)
            sb.Append("    ssh:\n      username: ").Append(Quote(o.SshUsername ?? "")).Append("\n      password: ").Append(Quote("${" + ProbeVariable("SSH", p.Id) + "}")).Append('\n');
        sb.Append("    conditions:\n");
        foreach (var c in Conditions(p))
            sb.Append("      - ").Append(Quote(c)).Append('\n');
        AppendProbeAlerts(sb, p, client);
    }

    [GeneratedRegex("[^A-Z0-9]")]
    private static partial Regex NonWord();

    [GeneratedRegex("[/_ ,.#+&]")]
    private static partial Regex KeyChars();
}
