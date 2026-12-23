using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     Datacenter firewall (Firewall tab of the datacenter page), in the real format of /cluster/firewall: options (absent when they
///     have their default: off, DROP inbound, ACCEPT outbound), numbered rules (new rule at the top, "moveto" like Proxmox,
///     "delete" of emptied fields), address lists (a non-empty list cannot be deleted), aliases, read-only groups; a single
///     "digest" for the whole file, checked on write when it is sent (refused if the file has changed). Initial state: the
///     firewall of the Network report rules, an "admins" list, a "bastion" alias and a "web" group.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly string[] _RuleFields = ["type", "action", "enable", "macro", "source", "dest", "proto", "dport", "sport", "iface", "comment", "log"];

    private Dictionary<string, object?>? _FwOptions;
    private List<Dictionary<string, object?>> _FwRules = [];
    private readonly SortedDictionary<string, (string? Comment, List<Dictionary<string, object?>> Entries)> _FwSets = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, Dictionary<string, object?>> _FwAliases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initial firewall, set on the first read (under the lock).</summary>
    private void EnsureFirewall()
    {
        if (_FwOptions is not null)
            return;
        _FwOptions = ClusterFirewallOptions();
        _FwRules = ClusterFirewallRules();
        var net = SiteNet(Options.Seed, 0);
        _FwSets["admins"] = ("Postes d'administration",
        [
            new() { ["cidr"] = $"{net}.10", ["comment"] = "poste IT" },
            new() { ["cidr"] = $"{net}.11" }
        ]);
        _FwAliases["bastion"] = new Dictionary<string, object?> { ["name"] = "bastion", ["cidr"] = $"{net}.5", ["comment"] = "rebond SSH", ["ipversion"] = 4 };
        if (_LinksDemoIds.Count > 0)
            SeedLinksDemoSets();
    }

    /// <summary>Demo security group (read-only): web open to all.</summary>
    private static List<Dictionary<string, object?>> FirewallWebGroup() => [Rule(0, "80,443", comment: "web")];

    /// <summary>
    ///     Version of the cluster.fw file, the same for options, rules, lists and aliases, like Proxmox (content fingerprint,
    ///     40 hexadecimal characters): it changes on every modification, never on a mere read (the initial groups are set before
    ///     the computation: otherwise the first read of the groups would change the version already read with the rules) (under the lock).
    /// </summary>
    private string FwDigest()
    {
        var content = JsonSerializer.Serialize(new
        {
            options = _FwOptions, rules = _FwRules, sets = _FwSets.Select(s => new { name = s.Key, comment = s.Value.Comment, entries = s.Value.Entries }),
            aliases = _FwAliases.Values, groups = FwGroups.Select(g => new { name = g.Key, comment = g.Value.Comment, rules = g.Value.Rules })
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..40];
    }

    /// <summary>
    ///     "digest" received with a write: if it is no longer that of the file, refused in the Proxmox format (PVE::Tools::assert_if_modified,
    ///     500 error); absent, nothing is checked (under the lock).
    /// </summary>
    private void CheckFwDigest(string? digest)
    {
        if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, FwDigest(), StringComparison.Ordinal))
            throw new FakePveException(500, "detected modified configuration - file changed by other user? Try again.");
    }

    internal Dictionary<string, object?> FirewallOptions()
    {
        lock (_Lock)
        {
            EnsureFirewall();
            return new Dictionary<string, object?>(_FwOptions!) { ["digest"] = FwDigest() };
        }
    }

    internal void SetFirewallOptions(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            foreach (var key in new[] { "policy_in", "policy_out" })
            {
                if (form.TryGetValue(key, out var policy))
                    _FwOptions![key] = policy is "ACCEPT" or "DROP" or "REJECT" ? policy : throw Invalid(key, policy);
            }

            if (form.TryGetValue("enable", out var enable))
                _FwOptions!["enable"] = enable == "1" ? 1 : 0;
        }
    }

    internal List<Dictionary<string, object?>> FirewallRules()
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var digest = FwDigest();
            return _FwRules.Select((r, i) => new Dictionary<string, object?>(r) { ["pos"] = i, ["digest"] = digest }).ToList();
        }
    }

    internal Dictionary<string, object?> FirewallRule(int pos)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            return pos >= 0 && pos < _FwRules.Count ? new Dictionary<string, object?>(_FwRules[pos]) { ["pos"] = pos } : throw MissingRule(pos);
        }
    }

    /// <summary>POST …/rules: the rule is inserted at the top, like Proxmox.</summary>
    internal void AddFirewallRule(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var rule = new Dictionary<string, object?>();
            Apply(rule, form);
            if (!rule.ContainsKey("type") || !rule.ContainsKey("action"))
                throw FakePveException.Param("type", "property is missing");
            _FwRules.Insert(0, rule);
        }
    }

    /// <summary>
    ///     PUT …/rules/{pos}: "moveto" moves the rule before the one that was at this position (other fields ignored); otherwise modifies.
    ///     "digest": refused if the file has changed.
    /// </summary>
    internal void UpdateFirewallRule(int pos, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            if (pos < 0 || pos >= _FwRules.Count)
                throw MissingRule(pos);
            if (form.TryGetValue("moveto", out var text))
            {
                var moveto = int.Parse(text, CultureInfo.InvariantCulture);
                var rule = _FwRules[pos];
                var moved = new List<Dictionary<string, object?>>();
                for (var i = 0; i < _FwRules.Count; i++)
                {
                    if (i == pos)
                        continue;
                    if (i == moveto)
                        moved.Add(rule);
                    moved.Add(_FwRules[i]);
                }

                if (moveto >= _FwRules.Count)
                    moved.Add(rule);
                _FwRules = moved;
                return;
            }

            var current = _FwRules[pos];
            Apply(current, form);
            if (form.TryGetValue("delete", out var delete))
                foreach (var key in delete.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    current.Remove(key);
        }
    }

    /// <summary>DELETE …/rules/{pos}; "digest" (query parameter): refused if the file has changed.</summary>
    internal void DeleteFirewallRule(int pos, string? digest = null)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(digest);
            if (pos < 0 || pos >= _FwRules.Count)
                throw MissingRule(pos);
            _FwRules.RemoveAt(pos);
        }
    }

    internal List<Dictionary<string, object?>> FirewallIpSets()
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var digest = FwDigest();
            return _FwSets.Select(s => Without(new Dictionary<string, object?> { ["name"] = s.Key, ["comment"] = s.Value.Comment, ["digest"] = digest })).ToList();
        }
    }

    internal List<Dictionary<string, object?>> FirewallIpSet(string name)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            return _FwSets.TryGetValue(name, out var set)
                ? set.Entries.Select(e => new Dictionary<string, object?>(e) { ["digest"] = FwDigest() }).ToList()
                : throw new FakePveException(500, $"no such IPSet '{name}'");
        }
    }

    internal void AddFirewallIpSet(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var name = form.GetValueOrDefault("name") ?? throw FakePveException.Param("name", "property is missing");
            if (_FwSets.ContainsKey(name))
                throw new FakePveException(500, $"IPSet '{name}' already exists");
            _FwSets[name] = (form.GetValueOrDefault("comment"), []);
        }
    }

    /// <summary>DELETE …/ipset/{nom}: refused as long as the list has entries, like Proxmox (without "force").</summary>
    internal void DeleteFirewallIpSet(string name)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            if (!_FwSets.TryGetValue(name, out var set))
                throw new FakePveException(500, $"no such IPSet '{name}'");
            if (set.Entries.Count > 0)
                throw new FakePveException(500, $"IPSet '{name}' is not empty");
            _FwSets.Remove(name);
        }
    }

    internal void AddFirewallIpSetEntry(string name, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            if (!_FwSets.TryGetValue(name, out var set))
                throw new FakePveException(500, $"no such IPSet '{name}'");
            var cidr = form.GetValueOrDefault("cidr") ?? throw FakePveException.Param("cidr", "property is missing");
            if (set.Entries.Any(e => Equals(e["cidr"], cidr)))
                throw new FakePveException(500, $"address '{cidr}' already exists");
            var entry = new Dictionary<string, object?> { ["cidr"] = cidr };
            if (form.GetValueOrDefault("comment") is { Length: > 0 } comment)
                entry["comment"] = comment;
            if (form.GetValueOrDefault("nomatch") == "1")
                entry["nomatch"] = 1;
            set.Entries.Add(entry);
        }
    }

    internal void DeleteFirewallIpSetEntry(string name, string cidr)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            if (!_FwSets.TryGetValue(name, out var set) || set.Entries.RemoveAll(e => Equals(e["cidr"], cidr)) == 0)
                throw new FakePveException(500, $"no such IP/Network '{cidr}'");
        }
    }

    internal List<Dictionary<string, object?>> FirewallAliases()
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var digest = FwDigest();
            return _FwAliases.Values.Select(a => new Dictionary<string, object?>(a) { ["digest"] = digest }).ToList();
        }
    }

    internal void SaveFirewallAlias(string? name, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            var key = name ?? form.GetValueOrDefault("name") ?? throw FakePveException.Param("name", "property is missing");
            var cidr = form.GetValueOrDefault("cidr") ?? throw FakePveException.Param("cidr", "property is missing");
            if (name is null && _FwAliases.ContainsKey(key))
                throw new FakePveException(500, $"alias '{key}' already exists");
            if (name is not null && !_FwAliases.ContainsKey(key))
                throw new FakePveException(500, $"no such alias '{key}'");
            var alias = new Dictionary<string, object?> { ["name"] = key, ["cidr"] = cidr, ["ipversion"] = cidr.Contains(':', StringComparison.Ordinal) ? 6 : 4 };
            if (form.GetValueOrDefault("comment") is { Length: > 0 } comment)
                alias["comment"] = comment;
            _FwAliases[key] = alias;
        }
    }

    internal void DeleteFirewallAlias(string name, string? digest = null)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(digest);
            if (!_FwAliases.Remove(name))
                throw new FakePveException(500, $"no such alias '{name}'");
        }
    }

    /// <summary>Proxmox VE macros (GET /cluster/firewall/macros: [{ macro, descr }]).</summary>
    private static readonly string[] _Macros =
    [
        "Amanda", "Auth", "BGP", "BitTorrent", "BitTorrent32", "CVS", "Ceph", "Citrix", "DAAP", "DCC", "DHCPfwd", "DHCPv6", "DNS", "Distcc",
        "FTP", "Finger", "GNUnet", "GRE", "Git", "HKP", "HTTP", "HTTPS", "ICPV2", "ICQ", "IMAP", "IMAPS", "IPIP", "IPsec", "IPsecah",
        "IPsecnat", "IRC", "Jetdirect", "L2TP", "LDAP", "LDAPS", "MDNS", "MSNP", "MSSQL", "Mail", "Munin", "MySQL", "NNTP", "NNTPS", "NTP",
        "NeighborDiscovery", "OSPF", "OpenVPN", "PCA", "PMG", "POP3", "POP3S", "PPtP", "Ping", "PostgreSQL", "Printer", "RDP", "RIP", "RNDC",
        "Razor", "Rdate", "Rsync", "SANE", "SMB", "SMBswat", "SMTP", "SMTPS", "SNMP", "SPAMD", "SPICEproxy", "SSH", "SVN", "SixXS", "Squid",
        "Submission", "Syslog", "TFTP", "Telnet", "Telnets", "Time", "Trcrt", "VNC", "VNCL", "Web", "Webcache", "Webmin", "Whois"
    ];

    internal static List<Dictionary<string, object?>> FirewallMacros() =>
        [.. _Macros.Select(m => new Dictionary<string, object?> { ["macro"] = m, ["descr"] = m })];

    /// <summary>Received fields of a rule (enable and log as integers), checked like Proxmox.</summary>
    private static void Apply(Dictionary<string, object?> rule, IReadOnlyDictionary<string, string> form)
    {
        foreach (var key in _RuleFields)
        {
            if (!form.TryGetValue(key, out var value))
                continue;
            rule[key] = key switch
            {
                "enable" => value == "1" ? 1 : 0,
                "type" when value is not ("in" or "out" or "group" or "forward") => throw Invalid(key, value),
                "dport" when !form.ContainsKey("proto") && !rule.ContainsKey("proto") => throw FakePveException.Param("dport", "missing property - 'proto' requires this property"),
                _ => value
            };
        }
    }

    private static Dictionary<string, object?> Without(Dictionary<string, object?> item)
    {
        foreach (var key in item.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList())
            item.Remove(key);
        return item;
    }

    private static FakePveException MissingRule(int pos) => new(500, string.Create(CultureInfo.InvariantCulture, $"no rule at position {pos}"));

    private static FakePveException Invalid(string key, string value) => FakePveException.Param(key, $"value '{value}' does not have a value in the enumeration");
}

/// <summary>Datacenter firewall routes (FakePveState.PareFeu); a list address arrives encoded ("%2F"), as for Proxmox.</summary>
internal static class FakePvePareFeuApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        var fw = api.MapGroup("/cluster/firewall");
        fw.MapGet("/options", () => FakePveApp.Data(state.FirewallOptions()));
        fw.MapPut("/options", async (HttpRequest request) => Done(state.SetFirewallOptions, await FakePveApp.FormAsync(request)));
        fw.MapGet("/rules", () => FakePveApp.Data(state.FirewallRules()));
        fw.MapPost("/rules", async (HttpRequest request) => Done(state.AddFirewallRule, await FakePveApp.FormAsync(request)));
        fw.MapGet("/rules/{pos:int}", (int pos) => FakePveApp.Data(state.FirewallRule(pos)));
        fw.MapPut("/rules/{pos:int}", async (int pos, HttpRequest request) => Done(form => state.UpdateFirewallRule(pos, form), await FakePveApp.FormAsync(request)));
        fw.MapDelete("/rules/{pos:int}", (int pos, string? digest) => Done(_ => state.DeleteFirewallRule(pos, digest), null));
        fw.MapGet("/ipset", () => FakePveApp.Data(state.FirewallIpSets()));
        fw.MapPost("/ipset", async (HttpRequest request) => Done(state.AddFirewallIpSet, await FakePveApp.FormAsync(request)));
        fw.MapGet("/ipset/{name}", (string name) => FakePveApp.Data(state.FirewallIpSet(name)));
        fw.MapPost("/ipset/{name}", async (string name, HttpRequest request) => Done(form => state.AddFirewallIpSetEntry(name, form), await FakePveApp.FormAsync(request)));
        fw.MapDelete("/ipset/{name}", (string name) => Done(_ => state.DeleteFirewallIpSet(name), null));
        fw.MapDelete("/ipset/{name}/{cidr}", (string name, string cidr) => Done(_ => state.DeleteFirewallIpSetEntry(name, Uri.UnescapeDataString(cidr)), null));
        fw.MapGet("/aliases", () => FakePveApp.Data(state.FirewallAliases()));
        fw.MapPost("/aliases", async (HttpRequest request) => Done(form => state.SaveFirewallAlias(null, form), await FakePveApp.FormAsync(request)));
        fw.MapPut("/aliases/{name}", async (string name, HttpRequest request) => Done(form => state.SaveFirewallAlias(name, form), await FakePveApp.FormAsync(request)));
        fw.MapDelete("/aliases/{name}", (string name, string? digest) => Done(_ => state.DeleteFirewallAlias(name, digest), null));
        fw.MapGet("/macros", () => FakePveApp.Data(FakePveState.FirewallMacros()));
    }

    /// <summary>Applies the effect with the received form (none for a deletion), then answers { data: null } like Proxmox.</summary>
    private static IResult Done(Action<IReadOnlyDictionary<string, string>> effect, IReadOnlyDictionary<string, string>? form)
    {
        effect(form ?? new Dictionary<string, string>(StringComparer.Ordinal));
        return FakePveApp.Data(null);
    }
}
