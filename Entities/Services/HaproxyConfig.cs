using System.Text;

namespace Entities.Services;

/// <summary>
///     A route read on a proxy: requested name (empty: default server), service or backend serving it, destination servers
///     (IP:port). <paramref name="Tls" />: the site answers in HTTPS (Traefik: a router with TLS); false, the offered link is in http://
///     (HAProxy does not say: https by default).
/// </summary>
public sealed record ProxyRoute(string Host, string Service, IReadOnlyList<string> Targets, bool Tls = true);

/// <summary>
///     Reading of haproxy.cfg (pure core): frontend and listen sections (acl on the Host header or SNI, use_backend, default_backend),
///     backend and listen sections (server ip:port lines). Only the routes by name are returned; an "unless" condition or one without a name
///     acl gives none, a map file (-f, map) is not read.
/// </summary>
public static class HaproxyConfig
{
    private static readonly string[] _SectionKeywords =
        ["global", "defaults", "frontend", "backend", "listen", "resolvers", "peers", "userlist", "cache", "program", "mailers", "http-errors", "ring", "crt-store"];

    private sealed class Section(string kind, string name)
    {
        public string Kind { get; } = kind;
        public string Name { get; } = name;
        public Dictionary<string, List<string>> Acls { get; } = new(StringComparer.Ordinal);
        public List<(string Backend, List<string> Hosts)> Uses { get; } = [];
        public string? DefaultBackend { get; set; }
        public List<string> Servers { get; } = [];
    }

    /// <summary>Routes of the configuration, without duplicates (same name, same backend), in file order.</summary>
    public static IReadOnlyList<ProxyRoute> Parse(string? config)
    {
        var sections = new List<Section>();
        Section? current = null;
        foreach (var raw in (config ?? "").Split('\n'))
        {
            var tokens = Tokens(raw);
            if (tokens.Count == 0)
                continue;
            var keyword = tokens[0].ToLowerInvariant();
            if (_SectionKeywords.Contains(keyword))
            {
                current = new Section(keyword, tokens.Count > 1 ? tokens[1] : "");
                sections.Add(current);
                continue;
            }

            if (current is null)
                continue;
            Read(current, keyword, tokens);
        }

        var servers = sections.Where(s => s.Kind is "backend" or "listen").GroupBy(s => s.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.First().Servers, StringComparer.Ordinal);
        var routes = new List<ProxyRoute>();
        foreach (var section in sections.Where(s => s.Kind is "frontend" or "listen"))
        {
            foreach (var (backend, hosts) in section.Uses)
            {
                foreach (var host in hosts)
                    routes.Add(new ProxyRoute(host, backend, servers.GetValueOrDefault(backend) ?? []));
            }

            if (section.DefaultBackend is { } fallback)
                routes.Add(new ProxyRoute("", fallback, servers.GetValueOrDefault(fallback) ?? []));
            else if (section is { Kind: "listen", Uses.Count: 0, Servers.Count: > 0 })
                routes.Add(new ProxyRoute("", section.Name, section.Servers));
        }

        return routes.DistinctBy(r => (r.Host, r.Service)).ToList();
    }

    private static void Read(Section section, string keyword, List<string> tokens)
    {
        switch (keyword)
        {
            case "server" when section.Kind is "backend" or "listen" && tokens.Count > 2:
                section.Servers.Add(Address(tokens[2]));
                break;
            case "acl" when section.Kind is "frontend" or "listen" && tokens.Count > 3:
                if (HostValues(tokens.Skip(2).ToList()) is { } values)
                {
                    if (!section.Acls.TryGetValue(tokens[1], out var list))
                        section.Acls[tokens[1]] = list = [];
                    list.AddRange(values);
                }

                break;
            case "use_backend" when section.Kind is "frontend" or "listen" && tokens.Count > 1:
                if (tokens.Count == 2)
                {
                    // Without a condition: it serves everything that arrives there, like a default_backend.
                    section.DefaultBackend ??= tokens[1];
                }
                else if (tokens[2] == "if")
                {
                    var hosts = ConditionHosts(section, tokens.Skip(3).ToList());
                    if (hosts.Count > 0)
                        section.Uses.Add((tokens[1], hosts));
                }

                break;
            case "default_backend" when section.Kind is "frontend" or "listen" && tokens.Count > 1:
                section.DefaultBackend = tokens[1];
                break;
        }
    }

    /// <summary>Names of a condition: those of the named acls mentioned (positive), and of anonymous acls "{ hdr(host) -i … }", "or" branches included.</summary>
    private static List<string> ConditionHosts(Section section, List<string> condition)
    {
        var hosts = new List<string>();
        for (var i = 0; i < condition.Count; i++)
        {
            var token = condition[i];
            if (token == "{")
            {
                var end = condition.IndexOf("}", i + 1);
                if (end < 0)
                    break;
                if (HostValues(condition.GetRange(i + 1, end - i - 1)) is { } inline)
                    hosts.AddRange(inline);
                i = end;
            }
            else if (!token.StartsWith('!') && section.Acls.TryGetValue(token, out var values))
            {
                hosts.AddRange(values);
            }
        }

        return hosts.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Values of an acl on the Host header or SNI, formatted ("*.example.com" for a name suffix); null: acl on something else.</summary>
    private static List<string>? HostValues(List<string> acl)
    {
        if (acl.Count < 2)
            return null;
        var criterion = acl[0].ToLowerInvariant();
        var fetch = Fetch(criterion);
        var match = fetch switch
        {
            "hdr(host)" or "req.hdr(host)" or "hdr(host,1)" or "req.hdr(host,1)" or "req.ssl_sni" or "req_ssl_sni" or "ssl_fc_sni" => "str",
            "hdr_dom(host)" => "dom",
            "hdr_beg(host)" => "beg",
            "hdr_end(host)" or "ssl_fc_sni_end" => "end",
            "hdr_reg(host)" or "ssl_fc_sni_reg" => "reg",
            "hdr_sub(host)" => "sub",
            _ => null
        };
        if (match is null)
            return null;
        var values = new List<string>();
        for (var i = 1; i < acl.Count; i++)
        {
            var token = acl[i];
            if (token is "-m" && i + 1 < acl.Count)
                match = acl[++i].ToLowerInvariant();
            else if (token is "-f" or "-M")
                return null;
            else if (token.StartsWith('-') && values.Count == 0)
                continue;
            else
                values.Add(token.ToLowerInvariant());
        }

        return values.Select(v => match switch
        {
            "end" => v.StartsWith('.') ? "*" + v : "*." + v,
            "beg" => v + "*",
            _ => v
        }).ToList();
    }

    /// <summary>The criterion without its converters: cut at the first comma outside parentheses ("hdr(host,1)" stays whole, "req.hdr(host),lower" becomes "req.hdr(host)").</summary>
    private static string Fetch(string criterion)
    {
        var depth = 0;
        for (var i = 0; i < criterion.Length; i++)
        {
            switch (criterion[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case ',' when depth <= 0:
                    return criterion[..i];
            }
        }

        return criterion;
    }

    /// <summary>Address of a server line, without the family prefix (ipv4@).</summary>
    private static string Address(string address)
    {
        var at = address.IndexOf('@', StringComparison.Ordinal);
        return at >= 0 ? address[(at + 1)..] : address;
    }

    /// <summary>Words of a line: spaces, single or double quotes, backslash; the comment ("#" outside quotes) is ignored.</summary>
    internal static List<string> Tokens(string line)
    {
        var tokens = new List<string>();
        var word = new StringBuilder();
        var quote = '\0';
        var started = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
                else
                    word.Append(c);
                continue;
            }

            if (c == '\\' && i + 1 < line.Length)
            {
                word.Append(line[++i]);
                started = true;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                started = true;
            }
            else if (c == '#')
            {
                break;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (started)
                    tokens.Add(word.ToString());
                word.Clear();
                started = false;
            }
            else
            {
                word.Append(c);
                started = true;
            }
        }

        if (started)
            tokens.Add(word.ToString());
        return tokens;
    }
}
