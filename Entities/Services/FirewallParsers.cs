using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     IPsec tunnels read on a firewall (pure core, tested): responses of the pfSense REST API (phase 1, phase 2, SA), of the
///     Stormshield API (MONITOR GETSPD, MONITOR GETSA), strongSwan outputs (swanctl --list-conns and --list-sas, ipsec statusall). A
///     configured tunnel without an SA is "not up"; an SA without a known configuration is kept under its name.
/// </summary>
public static partial class FirewallParsers
{
    // ============================================================================ pfSense (pfSense-pkg-RESTAPI v2)

    /// <summary>
    ///     pfSense: GET /api/v2/vpn/ipsec/phase1s, /api/v2/vpn/ipsec/phase2s and /api/v2/status/ipsec/sas ("data" envelope). The phase 1
    ///     of ikeid N is the "conN" connection of strongSwan; disabled phase 1 or phase 2 ignored.
    /// </summary>
    public static IReadOnlyList<TunnelReading> PfSense(JsonElement phase1s, JsonElement phase2s, JsonElement sas)
    {
        var p1 = Data(phase1s).Where(p => !Bool(p, "disabled")).ToList();
        var p2 = Data(phase2s).Where(p => !Bool(p, "disabled")).ToList();
        var live = Data(sas).ToList();
        var used = new HashSet<int>();
        var tunnels = new List<TunnelReading>();

        foreach (var phase1 in p1)
        {
            var ikeid = Long(phase1, "ikeid") is { } id ? (int)id : -1;
            var con = $"con{ikeid}";
            var configured = p2.Where(p => Long(p, "ikeid") == ikeid)
                .Select(p => new TunnelChildReading
                {
                    Name = Text(p, "descr"), LocalNetworks = PfSenseId(p, "localid"), RemoteNetworks = PfSenseId(p, "remoteid"), State = TunnelState.Down
                })
                .ToList();
            var saIndex = live.FindIndex(s => string.Equals(Text(s, "con_id"), con, StringComparison.Ordinal));
            var tunnel = new TunnelReading
            {
                Name = con, Description = Text(phase1, "descr"), RemoteAddress = Text(phase1, "remote_gateway"), State = TunnelState.Down,
                Children = configured
            };
            if (saIndex >= 0)
            {
                used.Add(saIndex);
                tunnel = PfSenseSa(live[saIndex], tunnel);
            }

            tunnels.Add(tunnel);
        }

        // SA without a known phase 1 (connection added outside the interface): kept under its name.
        tunnels.AddRange(live.Where((_, i) => !used.Contains(i))
            .Select(s => PfSenseSa(s, new TunnelReading { Name = Text(s, "con_id") ?? "?", State = TunnelState.Down })));
        return tunnels;
    }

    private static TunnelReading PfSenseSa(JsonElement sa, TunnelReading configured)
    {
        var children = Array(sa, "child_sas").Select(c => new TunnelChildReading
        {
            Name = Text(c, "name"),
            LocalNetworks = Networks(Array(c, "local_ts").Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : null)),
            RemoteNetworks = Networks(Array(c, "remote_ts").Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : null)),
            State = ChildState(Text(c, "state")),
            BytesIn = Long(c, "bytes_in"),
            BytesOut = Long(c, "bytes_out")
        }).ToList();
        var idle = Array(sa, "child_sas").SelectMany(c => new[] { Long(c, "use_in"), Long(c, "use_out") }).OfType<long>().ToList();
        var state = IkeState(Text(sa, "state"));
        return configured with
        {
            LocalAddress = Text(sa, "local_host") ?? configured.LocalAddress,
            RemoteAddress = Text(sa, "remote_host") ?? configured.RemoteAddress,
            State = Combine(state, children),
            // Installed networks: those of the SAs; a phase 2 configured but not installed stays "not up".
            Children = children.Concat(configured.Children.Where(c => !children.Any(l => SameNetworks(l, c)))).ToList(),
            BytesIn = Sum(children.Select(c => c.BytesIn)),
            BytesOut = Sum(children.Select(c => c.BytesOut)),
            EstablishedSeconds = state == TunnelState.Up ? Long(sa, "established") : null,
            IdleSeconds = idle.Count > 0 ? idle.Min() : null
        };
    }

    /// <summary>Network of a phase 2 (localid / remoteid): "network" (address and mask) or "address"; an interface ("lan") as is.</summary>
    private static IReadOnlyList<string> PfSenseId(JsonElement phase2, string prefix)
    {
        var type = Text(phase2, prefix + "_type");
        var address = Text(phase2, prefix + "_address");
        return type switch
        {
            "network" when address is not null && Long(phase2, prefix + "_netbits") is { } bits => Networks([$"{address}/{bits.ToString(CultureInfo.InvariantCulture)}"]),
            "address" when address is not null => Networks([address]),
            null => [],
            _ => [type]
        };
    }

    // ============================================================================ Stormshield (HTTPS API, "section_line" format)

    /// <summary>
    ///     Stormshield: MONITOR GETSPD (IPsec policies: networks and gateways of each side) and MONITOR GETSA (SA: state "mature",
    ///     "larval", "dying", "dead", bytes). One tunnel per remote gateway (dstgw of the outbound policies); up if an outbound
    ///     SA towards it is mature.
    /// </summary>
    public static IReadOnlyList<TunnelReading> Stormshield(string spdXml, string saXml)
    {
        var policies = SectionLines(spdXml)
            .Where(l => l.GetValueOrDefault("policy") == "ipsec" && l.GetValueOrDefault("dir") is null or "out" && l.ContainsKey("dstgw"))
            .ToList();
        var sas = SectionLines(saXml);
        return policies.GroupBy(p => p["dstgw"], StringComparer.Ordinal).Select(group =>
        {
            var local = group.Select(p => p.GetValueOrDefault("srcgw")).FirstOrDefault(g => g is not null);
            var outgoing = sas.Where(s => s.GetValueOrDefault("dst") == group.Key && (local is null || s.GetValueOrDefault("src") == local)).ToList();
            var incoming = sas.Where(s => s.GetValueOrDefault("src") == group.Key && (local is null || s.GetValueOrDefault("dst") == local)).ToList();
            var state = outgoing.Select(s => SaState(s.GetValueOrDefault("state"))).DefaultIfEmpty(TunnelState.Down).Min();
            var children = group.Select(p => new TunnelChildReading
            {
                Name = p.GetValueOrDefault("srcname") is { } a && p.GetValueOrDefault("dstname") is { } b ? $"{a} ⇄ {b}" : null,
                LocalNetworks = Networks([Mask(p, "src")]),
                RemoteNetworks = Networks([Mask(p, "dst")]),
                State = state
            }).DistinctBy(c => (string.Join(',', c.LocalNetworks), string.Join(',', c.RemoteNetworks))).ToList();
            return new TunnelReading
            {
                Name = group.Select(p => p.GetValueOrDefault("dstgwname")).FirstOrDefault(n => n is not null) ?? group.Key,
                LocalAddress = local,
                RemoteAddress = group.Key,
                State = state,
                Children = children,
                BytesIn = Sum(incoming.Select(s => ParseLong(s.GetValueOrDefault("bytes")))),
                BytesOut = Sum(outgoing.Select(s => ParseLong(s.GetValueOrDefault("bytes"))))
            };
        }).ToList();
    }

    /// <summary>Lines of a "section_line" response: &lt;line&gt;&lt;key name="…" value="…"/&gt;…&lt;/line&gt;, each as a dictionary.</summary>
    public static IReadOnlyList<Dictionary<string, string>> SectionLines(string xml)
    {
        var document = XDocument.Parse(xml);
        return document.Descendants("line")
            .Select(line => line.Elements("key")
                .Where(k => k.Attribute("name") is not null)
                .GroupBy(k => (string)k.Attribute("name")!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (string?)g.First().Attribute("value") ?? "", StringComparer.Ordinal))
            .ToList();
    }

    /// <summary>Return code of the Stormshield API response ("100": OK, "101": start of data) and its message.</summary>
    public static (bool Ok, string? Message) StormshieldStatus(string xml)
    {
        var document = XDocument.Parse(xml);
        var serverd = document.Descendants("serverd").ToList();
        if (serverd.Count == 0)
            return ((string?)document.Root?.Attribute("code") is "100" or null, (string?)document.Root?.Attribute("msg"));
        var failed = serverd.FirstOrDefault(s => (string?)s.Attribute("ret") is { } ret && ret is not ("100" or "101" or "102" or "103"));
        return failed is null ? (true, null) : (false, (string?)failed.Attribute("msg"));
    }

    private static string? Mask(Dictionary<string, string> line, string side) =>
        line.GetValueOrDefault(side) is { } address ? line.GetValueOrDefault(side + "mask") is { } mask ? $"{address}/{mask}" : address : null;

    private static TunnelState SaState(string? state) => state switch
    {
        "mature" => TunnelState.Up,
        "larval" => TunnelState.Connecting,
        _ => TunnelState.Down
    };

    // ============================================================================ strongSwan : swanctl

    /// <summary>
    ///     swanctl --list-sas, and the configuration (swanctl --list-conns, empty if not read): a configured connection without an SA is "not
    ///     up".
    /// </summary>
    public static IReadOnlyList<TunnelReading> Swanctl(string listSas, string? listConns)
    {
        var tunnels = SwanctlSas(listSas).ToList();
        foreach (var configured in SwanctlConns(listConns ?? ""))
        {
            var index = tunnels.FindIndex(t => t.Name == configured.Name);
            if (index < 0)
                tunnels.Add(configured);
            else
                tunnels[index] = tunnels[index] with
                {
                    Children = tunnels[index].Children.Concat(configured.Children.Where(c => !tunnels[index].Children.Any(l => SameNetworks(l, c)))).ToList(),
                    RemoteAddress = tunnels[index].RemoteAddress ?? configured.RemoteAddress
                };
        }

        return tunnels;
    }

    private static IEnumerable<TunnelReading> SwanctlSas(string text)
    {
        TunnelReading? ike = null;
        List<TunnelChildReading> children = [];
        TunnelChildReading? child = null;
        var idle = new List<long>();

        TunnelReading? Flush()
        {
            if (child is not null)
                children.Add(child);
            child = null;
            if (ike is null)
                return null;
            var done = ike with
            {
                Children = children, State = Combine(ike.State, children), BytesIn = Sum(children.Select(c => c.BytesIn)), BytesOut = Sum(children.Select(c => c.BytesOut)),
                IdleSeconds = idle.Count > 0 ? idle.Min() : null
            };
            (ike, children, idle) = (null, [], []);
            return done;
        }

        foreach (var raw in Lines(text))
        {
            if (SwanctlIke().Match(raw) is { Success: true } top)
            {
                if (Flush() is { } done)
                    yield return done;
                ike = new TunnelReading { Name = top.Groups["name"].Value.Trim(), State = IkeState(top.Groups["state"].Value) };
                continue;
            }

            if (ike is null)
                continue;
            if (SwanctlChild().Match(raw) is { Success: true } sub)
            {
                if (child is not null)
                    children.Add(child);
                child = new TunnelChildReading { Name = sub.Groups["name"].Value.Trim(), State = ChildState(sub.Groups["state"].Value) };
            }
            else if (SwanctlEndpoint().Match(raw) is { Success: true } endpoint)
            {
                ike = endpoint.Groups["side"].Value == "local" ? ike with { LocalAddress = endpoint.Groups["ip"].Value } : ike with { RemoteAddress = endpoint.Groups["ip"].Value };
            }
            else if (SwanctlEstablished().Match(raw) is { Success: true } established)
            {
                ike = ike with { EstablishedSeconds = ParseLong(established.Groups[1].Value) };
            }
            else if (child is not null && SwanctlBytes().Match(raw) is { Success: true } bytes)
            {
                var count = ParseLong(bytes.Groups["bytes"].Value);
                child = bytes.Groups["dir"].Value == "in" ? child with { BytesIn = count } : child with { BytesOut = count };
                if (bytes.Groups["ago"].Success && ParseLong(bytes.Groups["ago"].Value) is { } ago)
                    idle.Add(ago);
            }
            else if (child is not null && SwanctlTs().Match(raw) is { Success: true } ts)
            {
                var networks = Networks(ts.Groups["nets"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                child = ts.Groups["side"].Value == "local" ? child with { LocalNetworks = networks } : child with { RemoteNetworks = networks };
            }
        }

        if (Flush() is { } last)
            yield return last;
    }

    private static IEnumerable<TunnelReading> SwanctlConns(string text)
    {
        TunnelReading? conn = null;
        List<TunnelChildReading> children = [];
        TunnelChildReading? child = null;

        TunnelReading? Flush()
        {
            if (child is not null)
                children.Add(child);
            child = null;
            var done = conn is null ? null : conn with { Children = children };
            (conn, children) = (null, []);
            return done;
        }

        foreach (var raw in Lines(text))
        {
            if (ConnsTop().Match(raw) is { Success: true } top)
            {
                if (Flush() is { } done)
                    yield return done;
                conn = new TunnelReading { Name = top.Groups["name"].Value.Trim(), State = TunnelState.Down };
                continue;
            }

            if (conn is null)
                continue;
            if (ConnsChild().Match(raw) is { Success: true } sub)
            {
                if (child is not null)
                    children.Add(child);
                child = new TunnelChildReading { Name = sub.Groups["name"].Value.Trim(), State = TunnelState.Down };
            }
            else if (ConnsSide().Match(raw) is { Success: true } side)
            {
                var values = side.Groups["value"].Value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
                var isLocal = side.Groups["side"].Value == "local";
                if (side.Groups["indent"].Value.Length <= 2 || child is null)
                    conn = isLocal ? conn with { LocalAddress = Address(values) } : conn with { RemoteAddress = Address(values) };
                else
                    child = isLocal ? child with { LocalNetworks = Networks(values) } : child with { RemoteNetworks = Networks(values) };
            }
        }

        if (Flush() is { } last)
            yield return last;
    }

    // ============================================================================ strongSwan : ipsec statusall (stroke)

    /// <summary>ipsec statusall: connections ("child: a === b") then SAs ("name[n]: ESTABLISHED", "name{n}: INSTALLED", bytes, networks).</summary>
    public static IReadOnlyList<TunnelReading> IpsecStatusAll(string text)
    {
        var tunnels = new List<TunnelReading>();
        var section = "";
        int Find(string name)
        {
            var index = tunnels.FindIndex(t => t.Name == name);
            if (index >= 0)
                return index;
            tunnels.Add(new TunnelReading { Name = name, State = TunnelState.Down });
            return tunnels.Count - 1;
        }

        foreach (var raw in Lines(text))
        {
            if (raw.StartsWith("Connections:", StringComparison.Ordinal))
            {
                section = "conns";
                continue;
            }

            if (raw.StartsWith("Security Associations", StringComparison.Ordinal))
            {
                section = "sas";
                continue;
            }

            if (raw.Length > 0 && !char.IsWhiteSpace(raw[0]))
            {
                section = "";
                continue;
            }

            if (section == "conns")
            {
                if (StatusConn().Match(raw) is { Success: true } conn)
                {
                    var i = Find(conn.Groups["name"].Value);
                    tunnels[i] = tunnels[i] with { LocalAddress = Address([conn.Groups["local"].Value]), RemoteAddress = Address([conn.Groups["remote"].Value]) };
                }
                else if (StatusConnChild().Match(raw) is { Success: true } child)
                {
                    var i = Find(child.Groups["name"].Value);
                    var configured = new TunnelChildReading
                    {
                        Name = child.Groups["name"].Value, State = TunnelState.Down,
                        LocalNetworks = Networks(child.Groups["local"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                        RemoteNetworks = Networks(child.Groups["remote"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    };
                    tunnels[i] = tunnels[i] with { Children = [.. tunnels[i].Children, configured] };
                }
            }
            else if (section == "sas")
            {
                if (StatusIke().Match(raw) is { Success: true } ike)
                {
                    var i = Find(ike.Groups["name"].Value);
                    var state = IkeState(ike.Groups["state"].Value);
                    tunnels[i] = tunnels[i] with
                    {
                        State = state,
                        LocalAddress = ike.Groups["local"].Value,
                        RemoteAddress = ike.Groups["remote"].Value,
                        EstablishedSeconds = state == TunnelState.Up && ike.Groups["ago"].Success ? Seconds(ike.Groups["ago"].Value, ike.Groups["unit"].Value) : null
                    };
                }
                else if (StatusChildState().Match(raw) is { Success: true } installed)
                {
                    var i = Find(installed.Groups["name"].Value);
                    var key = $"{installed.Groups["name"].Value}{{{installed.Groups["id"].Value}}}";
                    tunnels[i] = WithChild(tunnels[i], key, c => c with { State = ChildState(installed.Groups["state"].Value) });
                }
                else if (StatusChildBytes().Match(raw) is { Success: true } bytes)
                {
                    var i = Find(bytes.Groups["name"].Value);
                    var key = $"{bytes.Groups["name"].Value}{{{bytes.Groups["id"].Value}}}";
                    tunnels[i] = WithChild(tunnels[i], key, c => c with { BytesIn = ParseLong(bytes.Groups["in"].Value), BytesOut = ParseLong(bytes.Groups["out"].Value) });
                    if (bytes.Groups["ago"].Success && ParseLong(bytes.Groups["ago"].Value) is { } ago)
                        tunnels[i] = tunnels[i] with { IdleSeconds = Math.Min(tunnels[i].IdleSeconds ?? long.MaxValue, ago) };
                }
                else if (StatusChildTs().Match(raw) is { Success: true } ts)
                {
                    var i = Find(ts.Groups["name"].Value);
                    var key = $"{ts.Groups["name"].Value}{{{ts.Groups["id"].Value}}}";
                    tunnels[i] = WithChild(tunnels[i], key, c => c with
                    {
                        LocalNetworks = Networks(ts.Groups["local"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                        RemoteNetworks = Networks(ts.Groups["remote"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    });
                }
            }
        }

        return tunnels.Select(t =>
        {
            // An installed child SA replaces the "child" line of the configuration that links the same networks.
            var live = t.Children.Where(c => c.Name?.Contains('{', StringComparison.Ordinal) == true).ToList();
            var children = live.Select(c => c with { Name = c.Name![..c.Name!.IndexOf('{', StringComparison.Ordinal)] })
                .Concat(t.Children.Where(c => c.Name?.Contains('{', StringComparison.Ordinal) != true && !live.Any(l => SameNetworks(l, c))))
                .ToList();
            return t with
            {
                Children = children, State = Combine(t.State, children), BytesIn = Sum(children.Select(c => c.BytesIn)), BytesOut = Sum(children.Select(c => c.BytesOut))
            };
        }).ToList();
    }

    private static TunnelReading WithChild(TunnelReading tunnel, string key, Func<TunnelChildReading, TunnelChildReading> change)
    {
        var children = tunnel.Children.ToList();
        var index = children.FindIndex(c => c.Name == key);
        if (index < 0)
            children.Add(change(new TunnelChildReading { Name = key, State = TunnelState.Connecting }));
        else
            children[index] = change(children[index]);
        return tunnel with { Children = children };
    }

    // ============================================================================ aides

    /// <summary>State of an IKE SA (vici, stroke): established, negotiating, otherwise not up.</summary>
    public static TunnelState IkeState(string? state) => state?.ToUpperInvariant() switch
    {
        "ESTABLISHED" or "REKEYING" or "REKEYED" or "PASSIVE" => TunnelState.Up,
        "CONNECTING" or "CREATED" => TunnelState.Connecting,
        _ => TunnelState.Down
    };

    private static TunnelState ChildState(string? state) => state?.ToUpperInvariant() switch
    {
        "INSTALLED" or "REKEYING" or "REKEYED" => TunnelState.Up,
        "INSTALLING" or "CREATED" or "ROUTED" => TunnelState.Connecting,
        _ => TunnelState.Down
    };

    /// <summary>
    ///     State of a tunnel from its IKE and its networks: IKE established without any installed network (while networks are configured) =
    ///     negotiating.
    /// </summary>
    public static TunnelState Combine(TunnelState ike, IReadOnlyList<TunnelChildReading> children) =>
        ike == TunnelState.Up && children.Count > 0 && children.All(c => c.State != TunnelState.Up) ? TunnelState.Connecting : ike;

    /// <summary>Readable networks, normalized to CIDR ("10.0.100.0/24", a single address as /32), in order, without duplicate.</summary>
    public static IReadOnlyList<string> Networks(IEnumerable<string?> values) =>
        values.Select(v => v?.Trim().TrimEnd(',')).Where(v => !string.IsNullOrEmpty(v))
            .Select(v => NetworkAddress.TryParse(v, out _, out var network) ? network.ToString() : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static bool SameNetworks(TunnelChildReading a, TunnelChildReading b) =>
        a.LocalNetworks.SequenceEqual(b.LocalNetworks) && a.RemoteNetworks.SequenceEqual(b.RemoteNetworks);

    private static string? Address(IReadOnlyList<string> values) =>
        values.Select(v => v.Trim('[', ']', ' ')).FirstOrDefault(v => NetworkAddress.Ip(v) is not null) ?? values.FirstOrDefault(v => v is not ("%any" or ""));

    private static long? Sum(IEnumerable<long?> values)
    {
        var known = values.OfType<long>().ToList();
        return known.Count == 0 ? null : known.Sum();
    }

    private static long? Seconds(string value, string unit) => ParseLong(value) is { } n
        ? unit switch
        {
            "minutes" or "minute" => n * 60,
            "hours" or "hour" => n * 3600,
            "days" or "day" => n * 86400,
            _ => n
        }
        : null;

    private static long? ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static IEnumerable<string> Lines(string text) => text.Replace("\r", "", StringComparison.Ordinal).Split('\n');

    /// <summary>"data" array of a pfSense envelope (or the array itself).</summary>
    internal static IEnumerable<JsonElement> Data(JsonElement root) =>
        root.ValueKind switch
        {
            JsonValueKind.Array => root.EnumerateArray(),
            JsonValueKind.Object when root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array => data.EnumerateArray(),
            _ => []
        };

    internal static IEnumerable<JsonElement> Array(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    internal static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() is { Length: > 0 } s ? s : null,
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

    /// <summary>Number written as a number or as text (vici often returns text).</summary>
    internal static long? Long(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetInt64(out var n) => n,
                JsonValueKind.String => ParseLong(value.GetString()),
                _ => null
            }
            : null;

    /// <summary>Boolean as true/false, 0/1, "yes"/"no".</summary>
    internal static bool Bool(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.TryGetInt64(out var n) && n != 0,
            JsonValueKind.String => value.GetString() is "1" or "true" or "yes" or "on",
            _ => false
        };

    [GeneratedRegex(@"^(?<name>[^\s:][^:]*): #\d+, (?<state>[A-Z_]+), IKEv\d", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlIke();

    [GeneratedRegex(@"^\s{2}(?<name>\S[^:]*): #\d+, reqid \d+, (?<state>[A-Z_]+), ", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlChild();

    [GeneratedRegex(@"^\s{2}(?<side>local|remote)\s+'[^']*' @ (?<ip>[^\[\s]+)\[", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlEndpoint();

    [GeneratedRegex(@"^\s{2}established (\d+)s ago", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlEstablished();

    [GeneratedRegex(@"^\s+(?<dir>in|out)\s+\S+,\s+(?<bytes>\d+) bytes,\s+\d+ packets(?:,\s+(?<ago>\d+)s ago)?", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlBytes();

    [GeneratedRegex(@"^\s{4,}(?<side>local|remote)\s+(?<nets>[0-9a-fA-F.:/ ]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SwanctlTs();

    [GeneratedRegex(@"^(?<name>[^\s:][^:]*): IKEv\d", RegexOptions.CultureInvariant)]
    private static partial Regex ConnsTop();

    [GeneratedRegex(@"^\s{2}(?<name>\S[^:]*): (?:TUNNEL|TRANSPORT|BEET|PASS|DROP)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ConnsChild();

    [GeneratedRegex(@"^(?<indent>\s+)(?<side>local|remote):\s+(?<value>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ConnsSide();

    [GeneratedRegex(@"^\s*(?<name>[^\s:\[{]+):\s+(?<local>\S+)\.\.\.(?<remote>\S+)\s+IKEv", RegexOptions.CultureInvariant)]
    private static partial Regex StatusConn();

    [GeneratedRegex(@"^\s*(?<name>[^\s:\[{]+):\s+child:\s+(?<local>.+?) === (?<remote>.+?)\s+(?:TUNNEL|TRANSPORT|BEET)", RegexOptions.CultureInvariant)]
    private static partial Regex StatusConnChild();

    [GeneratedRegex(@"^\s*(?<name>[^\s\[]+)\[\d+\]: (?<state>[A-Z_]+)(?: (?<ago>\d+) (?<unit>seconds?|minutes?|hours?|days?) ago)?, (?<local>[^\[\s]+)\[[^\]]*\]\.\.\.(?<remote>[^\[\s]+)\[",
        RegexOptions.CultureInvariant)]
    private static partial Regex StatusIke();

    [GeneratedRegex(@"^\s*(?<name>[^\s{]+)\{(?<id>\d+)\}:\s+(?<state>[A-Z_]+), (?:TUNNEL|TRANSPORT|BEET)", RegexOptions.CultureInvariant)]
    private static partial Regex StatusChildState();

    [GeneratedRegex(@"^\s*(?<name>[^\s{]+)\{(?<id>\d+)\}:\s+.*?(?<in>\d+) bytes_i(?: \((?:[^)]*?, )?(?:(?<ago>\d+)s ago)?[^)]*\))?, (?<out>\d+) bytes_o",
        RegexOptions.CultureInvariant)]
    private static partial Regex StatusChildBytes();

    [GeneratedRegex(@"^\s*(?<name>[^\s{]+)\{(?<id>\d+)\}:\s+(?<local>[0-9a-fA-F.:/ ]+?) === (?<remote>[0-9a-fA-F.:/ ]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StatusChildTs();
}
