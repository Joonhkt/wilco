using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Response of the script to "host-facts": the host's time, what its API says about it (pvesh JSON, absent if it cannot be read),
///     the state of its subscription, NTP, the Prometheus exporter, the response time of each address tried (null: no response) and
///     the reachable PBS servers.
/// </summary>
public sealed record HostFactsAnswer
{
    public long? Clock { get; init; }
    public JsonElement? Versions { get; init; }
    public JsonElement? Repositories { get; init; }
    public JsonElement? Time { get; init; }
    public JsonElement? Dns { get; init; }
    public JsonElement? Network { get; init; }
    public string? Subscription { get; init; }
    public bool Ntp { get; init; }
    public IReadOnlyList<string> NtpServers { get; init; } = [];
    public bool Exporter { get; init; }
    public IReadOnlyDictionary<string, double?> Pings { get; init; } = new Dictionary<string, double?>();
    public IReadOnlyDictionary<string, bool> Tcp { get; init; } = new Dictionary<string, bool>();
}

/// <summary>Line of the network plan sent to "net-apply": create or modify an interface, with the keys of the network API.</summary>
public sealed record NetPlanLine(bool Create, string Iface, IReadOnlyList<KeyValuePair<string, string>> Values);

/// <summary>Arguments of the new host commands: each one checked here as the script does, null if it would be refused.</summary>
public static partial class NodeSshRules
{
    /// <summary>Network rollback: at least (bound of the script).</summary>
    public const int NetRevertMinSeconds = 30;

    /// <summary>Network rollback: at most (bound of the script).</summary>
    public const int NetRevertMaxSeconds = 900;

    /// <summary>"net-revert": another change of the network holds the node, whose timer goes on.</summary>
    public const int NetBusyExit = 5;

    /// <summary>"net-revert": the old file is back, the node does not run it yet.</summary>
    public const int NetNotInServiceExit = 6;

    /// <summary>"net-keep" refused only because the node has not finished applying the new network: to ask again.</summary>
    public static bool NetStillApplying(int? exitCode, string said)
    {
        ArgumentNullException.ThrowIfNull(said);
        return exitCode == 3 && (said.Contains("en cours d'application", StringComparison.Ordinal) || said.Contains("pas encore appliqué", StringComparison.Ordinal));
    }

    /// <summary>Maximum items of a list (bound of the script).</summary>
    public const int ListMax = 32;

    /// <summary>Maximum lines of the network plan (bound of the script).</summary>
    public const int NetPlanMaxLines = 32;

    /// <summary>Keys of the network API (/nodes/{node}/network) that "net-apply" accepts.</summary>
    public static IReadOnlySet<string> NetPlanKeys { get; } = new HashSet<string>(
        ["type", "slaves", "bond_mode", "bond_xmit_hash_policy", "bond-primary", "bridge_ports", "bridge_vlan_aware", "bridge_vids", "mtu", "cidr",
            "cidr6", "gateway", "vlan-raw-device", "vlan-id", "autostart", "delete"], StringComparer.Ordinal);

    /// <summary>
    ///     The standard input of the command may go to the demo's fake Proxmox: the new script, the network plan. Never a password
    ///     ("join") nor the address of a TOTP ("tfa-root"). ceph.conf has no secret: the rewritten text goes too.
    /// </summary>
    public static bool InputIsPublic(NodeSshCommand command) => command is NodeSshCommand.SelfUpdate or NodeSshCommand.NetApply or NodeSshCommand.CephConfWrite or NodeSshCommand.CorosyncLinkWrite
        or NodeSshCommand.CorosyncLinkEdit;

    /// <summary>
    ///     Argument of "host-facts": "ip,ip…[/pbs,pbs…]" (IPv4 tried by ping, then PBS servers by their IPv4 or name); null if an
    ///     address would be refused by the script.
    /// </summary>
    public static string? HostFactsArgument(IReadOnlyCollection<string> pings, IReadOnlyCollection<string> pbs)
    {
        ArgumentNullException.ThrowIfNull(pings);
        ArgumentNullException.ThrowIfNull(pbs);
        if (pings.Count > ListMax || pbs.Count > ListMax || pings.Any(ip => !IsRouteTarget(ip)) || pbs.Any(h => !IsRouteTarget(h) && !HostNameRegex().IsMatch(h)))
            return null;
        var head = string.Join(',', pings);
        return pbs.Count == 0 ? head : $"{head}/{string.Join(',', pbs)}";
    }

    /// <summary>Argument of "ntp": "timezone,server…" (null timezone: unchanged); null if a name would be refused or if there is no server.</summary>
    public static string? NtpArgument(string? timezone, IReadOnlyCollection<string> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (timezone is not null && !TimezoneRegex().IsMatch(timezone))
            return null;
        return servers.Count is 0 or > ListMax || servers.Any(s => !HostNameRegex().IsMatch(s)) ? null : $"{timezone ?? "_"},{string.Join(',', servers)}";
    }

    /// <summary>Argument of "repos": the wanted standard repositories; null if a name would be refused or if there is none.</summary>
    public static string? ReposArgument(IReadOnlyCollection<string> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        return handles.Count is 0 or > ListMax || handles.Any(h => !RepoHandleRegex().IsMatch(h)) ? null : string.Join(',', handles);
    }

    /// <summary>Argument of "dns": "domain,server[,server[,server]]" (IPv4); null otherwise.</summary>
    public static string? DnsArgument(string? search, IReadOnlyCollection<string> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        return search is null || !HostNameRegex().IsMatch(search) || servers.Count is 0 or > 3 || servers.Any(s => !IsRouteTarget(s))
            ? null
            : $"{search},{string.Join(',', servers)}";
    }

    /// <summary>Network card name accepted by "nic-names" (one lowercase letter, then lowercase letters and digits, 15 at most).</summary>
    public static bool IsNicName(string? name) => name is not null && NicNameRegex().IsMatch(name);

    /// <summary>Argument of "nic-names": "old:new,…"; null if a name would be refused, if a card keeps its name or if there is none.</summary>
    public static string? NicNamesArgument(IReadOnlyCollection<(string Old, string New)> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        return renames.Count is 0 or > ListMax || renames.Any(r => !IsNicName(r.Old) || !IsNicName(r.New) || r.Old == r.New)
            ? null
            : string.Join(',', renames.Select(r => $"{r.Old}:{r.New}"));
    }

    /// <summary>Argument of "net-apply": the seconds before rollback, within the bounds of the script; null otherwise.</summary>
    public static string? NetApplyArgument(int seconds) =>
        seconds is >= NetRevertMinSeconds and <= NetRevertMaxSeconds ? seconds.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>
    ///     Standard input of "net-apply": one line per interface, "create|update name key=value…" (spaces of a value written ",");
    ///     null if a line would be refused by the script (name, key, value) or if there is none (nothing is then sent).
    /// </summary>
    public static string? NetPlanInput(IReadOnlyList<NetPlanLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count is 0 or > NetPlanMaxLines)
            return null;
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (!IfaceRegex().IsMatch(line.Iface) || line.Values.Count == 0)
                return null;
            text.Append(line.Create ? "create " : "update ").Append(line.Iface);
            foreach (var (key, value) in line.Values)
            {
                var wire = value.Replace(' ', ',');
                if (!NetPlanKeys.Contains(key) || !NetValueRegex().IsMatch(wire))
                    return null;
                text.Append(' ').Append(key).Append('=').Append(wire);
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Argument of "accounts" and "accounts-remove": Linux account names (never root); null otherwise.</summary>
    public static string? AccountsArgument(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count is 0 or > ListMax || names.Any(n => !UnixNameRegex().IsMatch(n) || n == "root") ? null : string.Join(',', names);
    }

    /// <summary>
    ///     Accounts that "accounts" accepts, among those read on the cluster: a name the script would refuse ("Jean.Dupont") or root is
    ///     left out, instead of cancelling the creation of all the others.
    /// </summary>
    public static IReadOnlyList<string> AcceptedAccounts(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return [.. names.Where(n => UnixNameRegex().IsMatch(n) && n != "root")];
    }

    /// <summary>Argument of "tfa-root": the 6-digit code; null otherwise.</summary>
    public static string? TotpCodeArgument(string? code) => code is not null && TotpCodeRegex().IsMatch(code) ? code : null;

    /// <summary>Argument of "tfa-root-remove": the identifier returned by "tfa-root"; null otherwise.</summary>
    public static string? TfaIdArgument(string? id) => id is not null && TfaIdRegex().IsMatch(id) ? id : null;

    /// <summary>otpauth:// address accepted by "tfa-root" on its standard input.</summary>
    public static bool IsTotpUri(string? uri) => uri is not null && TotpUriRegex().IsMatch(uri);

    /// <summary>Reads the response of the script to "host-facts"; null if it is not one (no "clock=" line).</summary>
    public static HostFactsAnswer? ParseHostFacts(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var pings = new Dictionary<string, double?>(StringComparer.Ordinal);
        var tcp = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Split('=', 2) is not [var key, var value])
                continue;
            if (key == "ping" && value.Split(':', 2) is [var ip, var ms])
                pings[ip] = double.TryParse(ms, NumberStyles.Float, CultureInfo.InvariantCulture, out var latency) ? latency : null;
            else if (key == "tcp" && value.Split(':', 2) is [var host, var open])
                tcp[host] = open == "1";
            else
                values[key] = value;
        }

        if (!values.TryGetValue("clock", out var clock) || !long.TryParse(clock, NumberStyles.None, CultureInfo.InvariantCulture, out var epoch))
            return null;
        return new HostFactsAnswer
        {
            Clock = epoch, Versions = Json(values, "versions"), Repositories = Json(values, "repositories"), Time = Json(values, "time"),
            Dns = Json(values, "dns"), Network = Json(values, "network"),
            Subscription = values.GetValueOrDefault("subscription") is { Length: > 0 } status ? status : null,
            Ntp = values.GetValueOrDefault("ntp") == "1",
            NtpServers = (values.GetValueOrDefault("ntp-servers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Exporter = values.GetValueOrDefault("exporter") == "1", Pings = pings, Tcp = tcp
        };
    }

    /// <summary>"key=value" values of a script response ("created=…", "tfa=…") for a key, in order.</summary>
    public static IReadOnlyList<string> AnswerValues(string output, string key)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2 && p[0] == key && p[1].Length > 0)
            .Select(p => p[1])
            .ToList();
    }

    private static JsonElement? Json(Dictionary<string, string> values, string key)
    {
        if (values.GetValueOrDefault(key) is not { Length: > 0 } text)
            return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+){0,2}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TimezoneRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,252}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostNameRegex();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,40}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RepoHandleRegex();

    [GeneratedRegex("^[a-z][a-z0-9]{0,14}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NicNameRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9]{0,14}(\.[0-9]{1,4})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex IfaceRegex();

    [GeneratedRegex("^[A-Za-z0-9./:_][A-Za-z0-9./:_+,-]{0,63}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NetValueRegex();

    [GeneratedRegex("^[a-z_][a-z0-9_-]{0,31}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnixNameRegex();

    [GeneratedRegex("^[0-9]{6}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TotpCodeRegex();

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TfaIdRegex();

    [GeneratedRegex("^otpauth://totp/[A-Za-z0-9:/?=&%._@+-]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TotpUriRegex();
}
