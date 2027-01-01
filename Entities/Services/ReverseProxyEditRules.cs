using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>An SSH command of the closed catalog for writing a reverse proxy: its verb and its exact text.</summary>
public sealed record ReverseProxyCommand(ReverseProxyVerb Verb, string Text)
{
    /// <summary>The content of a written file (base64) never goes into a log: only the verb.</summary>
    public override string ToString() => $"{nameof(ReverseProxyCommand)} {{ Verb = {Verb} }}";
}

/// <summary>Verbs of the catalog: nothing else goes to the proxy.</summary>
public enum ReverseProxyVerb
{
    Read,
    Write,
    Remove
}

/// <summary>
///     Pure core of writing the sites of a reverse proxy: Traefik, one file per site written by wilco in the directory of the
///     "file" provider (never a hand-written file); HAProxy, blocks marked "# wilco begin &lt;site&gt;" … "# wilco end
///     &lt;site&gt;" in haproxy.cfg (nothing else is touched). The content is built by rules from a validated input
///     (<see cref="ReverseProxySiteValidator" />), the SSH commands come out of a closed catalog, arguments revalidated and quoted; the content
///     of a file goes in base64, never as text in the command.
/// </summary>
public static partial class ReverseProxyEditRules
{
    /// <summary>Traefik router and service of a wilco site: "wilco-site-&lt;site&gt;" (a hand-written "site-a" router is not one).</summary>
    public const string ServicePrefix = "wilco-site-";

    /// <summary>HAProxy backend and acl of a wilco site: "wilco_site_&lt;site&gt;".</summary>
    public const string BackendPrefix = "wilco_site_";

    public const string Header = "# Écrit par wilco : modifié depuis la page Reverse proxy, pas à la main.";
    public const string NewSuffix = ".wilco-new";
    public const string PreviousSuffix = ".wilco-prev";

    /// <summary>Root script of HAProxy, <c>put</c>: <c>haproxy -c</c> refuses the new version, removed; nothing is changed or reloaded.</summary>
    public const int CheckExit = 5;

    /// <summary>Root script of HAProxy, <c>put</c>: the new version is not loaded, the old one put back and reloaded.</summary>
    public const int RestoredExit = 6;

    /// <summary>Root script of HAProxy, <c>put</c>: the new version is not loaded and the old one not put back or not reloaded (proxy to check).</summary>
    public const int RestoreFailedExit = 7;

    /// <summary>
    ///     Root script of HAProxy, <c>put</c>: a line that is not wilco's has been added, removed, changed or moved (of section or
    ///     order), or a wilco line is out of its place (<see cref="HaproxyForeignLine" />); nothing is changed.
    /// </summary>
    public const int ForeignLineExit = 9;

    /// <summary>Root script of HAProxy, <c>put</c>: haproxy.cfg is no longer the one wilco read (fingerprint checked again under the lock); nothing
    /// is changed.</summary>
    public const int ChangedExit = 10;

    /// <summary>Root script of HAProxy, <c>put</c>: another write holds the lock; nothing is changed.</summary>
    public const int LockedExit = 11;

    /// <summary>Root script of HAProxy, <c>status</c>: HAProxy is stopped.</summary>
    public const int StoppedExit = 12;

    /// <summary>Root script, <c>gate</c>: the order is not one of wilco's; nothing is run.</summary>
    public const int GateExit = 13;

    /// <summary>Root script: order or arguments unknown to it (script of an earlier version).</summary>
    public const int UnknownOrderExit = 2;

    /// <summary>
    ///     Lines wilco adds to or removes from haproxy.cfg (<see cref="HaproxyWith" />, <see cref="HaproxyWithout" />), as ERE read
    ///     identically by .NET and by awk (root script). Closed alphabet: no "$", quote, "\" or path; any other keyword
    ///     (program, lua-load, setenv, errorfile, .if…) is not one. acl (current or old form) and use_backend: only in a
    ///     frontend or a listen.
    /// </summary>
    public const string HaproxyRouteLine =
        "^[ \\t]*(acl wilco_site_[a-z0-9_-]+ (req[.]hdr[(]host[)],field[(]1,:[)]|hdr[(]host[)]) -i [a-z0-9][a-z0-9.-]*( [a-z0-9][a-z0-9.-]*)*|" +
        "use_backend wilco_site_[a-z0-9_-]+ if wilco_site_[a-z0-9_-]+)[ \\t]*$";

    /// <summary>Header of a wilco backend ("backend wilco_site_&lt;site&gt;"): the only section wilco adds or removes.</summary>
    public const string HaproxyBackendLine = "^backend wilco_site_[a-z0-9_-]+[ \\t]*$";

    /// <summary>
    ///     server of a site: only in a wilco backend (<see cref="HaproxyBackendLine" />), target accepted by the input
    ///     validator (<see cref="ReverseProxySiteValidator.TargetPattern" />, same definition) and only the options wilco writes.
    /// </summary>
    public const string HaproxyServerLine = "^[ \\t]*server s1 " + ReverseProxySiteValidator.TargetPattern + "( ssl verify none)? check[ \\t]*$";

    /// <summary>Keywords of the HAProxy 3.x sections (<see cref="IsSection" /> and <see cref="HaproxySectionLine" />).</summary>
    private const string SectionKeywords =
        "global|defaults|frontend|backend|listen|resolvers|peers|userlist|cache|program|mailers|http-errors|ring|crt-store|fcgi-app|log-forward|traces|" +
        "log-profile|acme";

    /// <summary>Section header: the section of a line is the last header above it.</summary>
    public const string HaproxySectionLine = "^[ \\t]*(" + SectionKeywords + ")([ \\t]|$)";

    /// <summary>Section where wilco puts its acl and use_backend: a frontend or a listen already there.</summary>
    public const string HaproxyFrontendLine = "^[ \\t]*(frontend|listen)[ \\t]";

    /// <summary>Empty line or only a comment ("# wilco begin/end" marks): free.</summary>
    public const string HaproxyBlankLine = "^[ \\t]*(#.*)?$";

    [GeneratedRegex(HaproxyRouteLine, RegexOptions.CultureInvariant)]
    private static partial Regex RouteLine();

    [GeneratedRegex(HaproxyBackendLine, RegexOptions.CultureInvariant)]
    private static partial Regex BackendLine();

    [GeneratedRegex(HaproxyServerLine, RegexOptions.CultureInvariant)]
    private static partial Regex ServerLine();

    [GeneratedRegex(HaproxySectionLine, RegexOptions.CultureInvariant)]
    private static partial Regex SectionLine();

    [GeneratedRegex(HaproxyFrontendLine, RegexOptions.CultureInvariant)]
    private static partial Regex FrontendLine();

    [GeneratedRegex(HaproxyBlankLine, RegexOptions.CultureInvariant)]
    private static partial Regex BlankLine();

    /// <summary>
    ///     server of a wilco backend already in the file read, whatever its target (site set before an address rule, edited by hand):
    ///     its removal ("Remove", "Edit") is always permitted, only the addition of a target is bounded (<see cref="HaproxyServerLine" />).
    /// </summary>
    public const string HaproxyOldServerLine = "^[ \\t]*server s1 ";

    [GeneratedRegex(HaproxyOldServerLine, RegexOptions.CultureInvariant)]
    private static partial Regex OldServerLine();

    /// <summary>
    ///     Lines of haproxy.cfg that are not wilco's, in order, each with the header of its section: neither empty nor comments, nor a
    ///     wilco backend, nor a server in a wilco backend, nor a wilco acl or use_backend in a frontend or a listen.
    ///     <paramref name="kept" /> null (file read): every "server s1" of a wilco backend goes in (<see cref="HaproxyOldServerLine" />);
    ///     otherwise (new file) only a server with a permitted target or a server of <paramref name="kept" /> (same backend, same text) remain wilco's.
    ///     Ahead: first wilco use_backend placed before a use_backend that is not wilco's in the same section, with the latter.
    /// </summary>
    private static (List<(string Section, string Line)> Others, List<string> Acls, HashSet<string> Servers, (string Wilco, string Hand)? Ahead) HaproxyScan(
        string? config, HashSet<string>? kept = null)
    {
        var (others, acls, servers) = (new List<(string Section, string Line)>(), new List<string>(), new HashSet<string>(StringComparer.Ordinal));
        (string Wilco, string Hand)? ahead = null;
        string? route = null;
        var section = "";
        foreach (var raw in (config ?? "").Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (BlankLine().IsMatch(line))
                continue;
            if (SectionLine().IsMatch(line))
                (section, route) = (line, null);
            var key = section + "\n" + line;
            if (BackendLine().IsMatch(section) && (line == section || ServerLine().IsMatch(line) || (kept is null ? OldServerLine().IsMatch(line) && (servers.Add(key) || true) : kept.Contains(key))))
                continue;
            if (RouteLine().IsMatch(line) && FrontendLine().IsMatch(section))
            {
                if (Fields(line) is ["acl", ..])
                    acls.Add(line);
                else
                    route ??= line;
            }
            else
            {
                if (route is not null && Fields(line) is ["use_backend", ..])
                    ahead ??= (route, line);
                others.Add((section, line));
            }
        }

        return (others, acls, servers, ahead);
    }

    /// <summary>Fields of a line as awk splits them (spaces and tabs).</summary>
    private static string[] Fields(string line) => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    [GeneratedRegex(":[0-9]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PortSuffix();

    /// <summary>
    ///     Word of a line compared with a host name, like the root script: ASCII lowercase, without single or double quotes (read by HAProxy
    ///     and by the screen, <see cref="HaproxyConfig.Tokens" />), without final ":port", without final ".".
    /// </summary>
    public static string HostWord(string word)
    {
        var lower = string.Concat(word.Where(c => c is not ('"' or '\'')).Select(c => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c));
        lower = PortSuffix().Replace(lower, "");
        return lower.EndsWith('.') ? lower[..^1] : lower;
    }

    /// <summary>
    ///     Names a line that is not wilco's can serve: only an acl or a use_backend, words after the first two, up to the
    ///     comment (neither http-check, nor server, nor end of line "# …"). Same rule in the root script.
    /// </summary>
    private static IEnumerable<string> ServedWords(string line) =>
        Fields(line) is ["acl" or "use_backend", _, .. var rest] ? rest.TakeWhile(w => !w.StartsWith('#')).Select(HostWord) : [];

    /// <summary>
    ///     Breakage RPCF: wilco acl added (absent from <paramref name="before" />) of which a name appears (<see cref="ServedWords" />) in an acl
    ///     or a use_backend that is not wilco's: a hand-set site that the screen refuses (Error_ProxySite_HostTaken); the wilco acl and the
    ///     hand-written line, null otherwise. A name wilco does not read (wildcard, regex, file, map, "${…}") is protected by order
    ///     (<see cref="HaproxyScan" />, Ahead): wilco routes come after the hand-written ones. Same rule in the root script.
    /// </summary>
    private static string? HaproxyTakenAcl(string? before, string after)
    {
        var scan = HaproxyScan(before);
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, line) in scan.Others)
        {
            foreach (var word in ServedWords(line))
                taken[word] = line;
        }

        var known = scan.Acls.ToHashSet(StringComparer.Ordinal);
        foreach (var acl in HaproxyScan(after, scan.Servers).Acls.Where(a => !known.Contains(a)))
        {
            if (Fields(acl).Skip(4).Select(h => h.EndsWith('.') ? h[..^1] : h).FirstOrDefault(taken.ContainsKey) is { } host)
                return $"{acl.Trim()} / {taken[host].Trim()}";
        }

        return null;
    }

    /// <summary>
    ///     First line that is not wilco's (<see cref="HaproxyScan" />) added, removed, changed or moved (of section or order)
    ///     between <paramref name="before" /> and <paramref name="after" />, otherwise the first wilco acl added on a name already served by hand
    ///     (<see cref="HaproxyTakenAcl" />); null if only wilco lines, in their place, come in or go out.
    ///     A line already there (hand-written lua-load…) stays and does not block. Same rule in the root script
    ///     (<c>ReverseProxyAgentRules.HaproxyHelper</c>).
    /// </summary>
    public static string? HaproxyForeignLine(string? before, string after)
    {
        var read = HaproxyScan(before);
        var next = HaproxyScan(after, read.Servers);
        var (old, now) = (read.Others, next.Others);
        for (var i = 0; i < Math.Max(old.Count, now.Count); i++)
        {
            // wilco route before a hand-written route (same section): it would take its traffic (wildcard, map, regex…).
            if (next.Ahead is { } ahead && i < now.Count && now[i].Line == ahead.Hand)
                return $"{ahead.Wilco.Trim()} / {ahead.Hand.Trim()}";
            if (i < old.Count && i < now.Count && old[i] == now[i])
                continue;
            // Line removed (the next one of the current takes its place): it; otherwise the new one (added, changed or moved).
            return i >= now.Count || (i + 1 < old.Count && old[i + 1] == now[i]) ? old[i].Line : now[i].Line;
        }

        return next.Ahead is { } late ? $"{late.Wilco.Trim()} / {late.Hand.Trim()}" : HaproxyTakenAcl(before, after);
    }

    public const int MissingExit = 3;

    [GeneratedRegex(@"^\s*#\s*wilco (begin|end) ([a-z0-9_-]+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    private static bool IsBegin(string line) => Marker().Match(line) is { Success: true } marker && marker.Groups[1].Value == "begin";

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,252}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Key();

    // ------------------------------------------------------------------ keys

    /// <summary>Key of a new site: its first name, "." turned into "_" (status.example.com → status_example_com).</summary>
    public static string SiteKey(string firstHost) => firstHost.Trim().ToLowerInvariant().Replace('.', '_');

    /// <summary>wilco site of a Traefik service (wilco-x@file) or a HAProxy backend (wilco_x): its key; null for a hand-written site.</summary>
    public static string? SiteOfService(string? service)
    {
        var name = (service ?? "").Split('@')[0].Trim();
        foreach (var prefix in new[] { ServicePrefix, BackendPrefix })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal) && Key().IsMatch(name[prefix.Length..]))
                return name[prefix.Length..];
        }

        return null;
    }

    /// <summary>Is the site (its names) the address wilco is opened through?</summary>
    public static bool ServesWilco(IEnumerable<string> hosts, string? wilcoHost) =>
        wilcoHost is { Length: > 0 } && hosts.Any(h => string.Equals(h.Trim().TrimEnd('.'), wilcoHost.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase));

    /// <summary>Host name of an address (https://wilco.example.com/ → wilco.example.com), null if unreadable.</summary>
    public static string? HostOf(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host.ToLowerInvariant() : null;

    // ------------------------------------------------------------------ Traefik

    /// <summary>File of a wilco site in the directory of the "file" provider.</summary>
    public static string TraefikFile(string directory, string site) => $"{directory.TrimEnd('/')}/{ServicePrefix}{site}.yml";

    /// <summary>Temporary file (extension ignored by Traefik), renamed once fully written.</summary>
    public static string TraefikTemp(string directory, string site) => $"{directory.TrimEnd('/')}/.{ServicePrefix}{site}.yml.tmp";

    /// <summary>
    ///     Directory of the "file" provider read in the YAML static configuration of Traefik (providers › file › directory); null if there
    ///     is none (a single "filename" file, or no "file" provider) or if it is not a safe absolute path under /etc/traefik/
    ///     (<see cref="ReverseProxyValidator.IsTraefikFilesDirectory" />: root writes there through the sudo rules).
    /// </summary>
    public static string? TraefikDirectory(string? staticConfig)
    {
        var path = new List<(int Indent, string Key)>();
        foreach (var raw in (staticConfig ?? "").Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var hash = line.IndexOf(" #", StringComparison.Ordinal);
            if (hash >= 0)
                line = line[..hash];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                continue;
            var indent = line.Length - line.TrimStart().Length;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
                continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim().Trim('"', '\'');
            while (path.Count > 0 && path[^1].Indent >= indent)
                path.RemoveAt(path.Count - 1);
            if (key == "directory" && path.Count >= 2 && path[^1].Key == "file" && path[^2].Key == "providers" && value.Length > 0)
                return ReverseProxyValidator.IsTraefikFilesDirectory(value) ? value.TrimEnd('/') : null;
            if (value.Length == 0)
                path.Add((indent, key));
        }

        return null;
    }

    /// <summary>YAML file of a wilco site: one router and one service named "wilco-&lt;site&gt;", nothing else.</summary>
    public static string TraefikContent(string site, ReverseProxySiteRequest request)
    {
        var hosts = ReverseProxySiteValidator.Hosts(request.Hosts);
        var name = ServicePrefix + site;
        var text = new StringBuilder();
        text.Append(Header).Append('\n');
        text.Append("http:\n  routers:\n    ").Append(name).Append(":\n");
        text.Append("      rule: \"").Append(string.Join(" || ", hosts.Select(h => $"Host(`{h}`)"))).Append("\"\n");
        text.Append("      entryPoints:\n        - ").Append(request.EntryPoint).Append('\n');
        if (request.Middlewares.Count > 0)
        {
            text.Append("      middlewares:\n");
            foreach (var middleware in request.Middlewares)
                text.Append("        - ").Append(middleware).Append('\n');
        }

        text.Append("      service: ").Append(name).Append('\n');
        if (request.Tls == ReverseProxySiteTls.Resolver)
            text.Append("      tls:\n        certResolver: ").Append(request.CertResolver).Append('\n');
        else if (request.Tls == ReverseProxySiteTls.ProxyCertificate)
            text.Append("      tls: {}\n");
        text.Append("  services:\n    ").Append(name).Append(":\n      loadBalancer:\n        servers:\n          - url: \"")
            .Append(request.TargetHttps ? "https" : "http").Append("://").Append(request.Target.Trim()).Append("\"\n");
        return text.ToString();
    }

    [GeneratedRegex("Host\\(`([^`]+)`\\)", RegexOptions.CultureInvariant)]
    private static partial Regex RuleHost();

    [GeneratedRegex("url: \"(https?)://([0-9.]+:[0-9]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ServerUrl();

    /// <summary>The site as wilco wrote it (<see cref="TraefikContent" />), to fill in "Edit"; null if the file is not wilco's.</summary>
    public static ReverseProxySiteRequest? ParseTraefik(string site, string? content)
    {
        if (content is null || !content.StartsWith(Header, StringComparison.Ordinal))
            return null;
        var lines = content.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var list = (string key) =>
        {
            var at = lines.FindIndex(l => l.Trim() == key + ":");
            return at < 0 ? [] : lines.Skip(at + 1).TakeWhile(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal)).Select(l => l.Trim()[2..].Trim()).ToList();
        };
        var resolver = lines.FirstOrDefault(l => l.Trim().StartsWith("certResolver:", StringComparison.Ordinal))?.Split(':', 2)[1].Trim();
        var server = ServerUrl().Match(content);
        return new ReverseProxySiteRequest
        {
            Change = ReverseProxySiteChange.Edit, Site = site, Hosts = [.. RuleHost().Matches(content).Select(m => m.Groups[1].Value)],
            Target = server.Success ? server.Groups[2].Value : "", TargetHttps = server.Success && server.Groups[1].Value == "https",
            EntryPoint = list("entryPoints").FirstOrDefault(), Middlewares = list("middlewares"),
            Tls = resolver is { Length: > 0 } ? ReverseProxySiteTls.Resolver : lines.Any(l => l.Trim() == "tls: {}") ? ReverseProxySiteTls.ProxyCertificate : ReverseProxySiteTls.None,
            CertResolver = resolver
        };
    }

    // ------------------------------------------------------------------ HAProxy

    /// <summary>Frontends of haproxy.cfg and whether they serve HTTPS (bind … ssl), in file order.</summary>
    public static IReadOnlyList<(string Name, bool Tls)> HaproxyFrontends(string? config)
    {
        var result = new List<(string Name, bool Tls)>();
        foreach (var line in Lines(config))
        {
            var tokens = Words(line);
            if (tokens.Count == 0)
                continue;
            if (IsSection(tokens[0]))
            {
                if (tokens[0] == "frontend" && tokens.Count > 1)
                    result.Add((tokens[1], false));
                else if (result.Count > 0 && result[^1].Name.Length > 0)
                    result.Add(("", false));
                continue;
            }

            if (result.Count > 0 && result[^1].Name.Length > 0 && tokens[0] == "bind" && tokens.Contains("ssl"))
                result[^1] = (result[^1].Name, true);
        }

        return result.Where(f => f.Name.Length > 0).DistinctBy(f => f.Name).ToList();
    }

    /// <summary>Keys of the wilco sites present in haproxy.cfg (marked blocks).</summary>
    public static IReadOnlyList<string> HaproxySites(string? config) =>
        Lines(config).Select(l => Marker().Match(l)).Where(m => m.Success && m.Groups[1].Value == "begin").Select(m => m.Groups[2].Value)
            .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    ///     Are the site's blocks complete (each "# wilco begin" followed by its "# wilco end", without orphan "end")? A "begin" without
    ///     "end" (file edited by hand) would make <see cref="HaproxyWithout" /> remove all the rest of the file: refused before.
    /// </summary>
    public static bool HaproxyIntact(string? config, string site)
    {
        var inside = false;
        foreach (var marker in Lines(config).Select(l => Marker().Match(l)).Where(m => m.Success))
        {
            if (marker.Groups[2].Value != site)
            {
                // Block of another site stored inside its own: removing it would take the other one away (file written by an old version).
                if (inside)
                    return false;
                continue;
            }

            var begin = marker.Groups[1].Value == "begin";
            if (begin == inside)
                return false;
            inside = begin;
        }

        return !inside;
    }

    /// <summary>haproxy.cfg without the site's blocks (the rest identical).</summary>
    public static string HaproxyWithout(string config, string site)
    {
        var kept = new List<string>();
        var inside = false;
        foreach (var line in Lines(config))
        {
            var marker = Marker().Match(line);
            if (marker.Success && marker.Groups[2].Value == site)
            {
                inside = marker.Groups[1].Value == "begin";
                continue;
            }

            if (!inside)
                kept.Add(line);
        }

        return Join(kept, config);
    }

    /// <summary>Name of the Host header without its port (Host: nom:8443 matches too).</summary>
    private const string HostFetch = "req.hdr(host),field(1,:)";

    /// <summary>Form written before: read again, never rewritten differently except with an "Edit".</summary>
    private const string LegacyHostFetch = "hdr(host)";

    /// <summary>
    ///     haproxy.cfg with the site: its old blocks removed, a marked acl and use_backend in the chosen frontend (before its
    ///     default_backend, otherwise at its end), a marked backend at the end of the file; null if the frontend does not exist.
    /// </summary>
    public static string? HaproxyWith(string config, string site, ReverseProxySiteRequest request)
    {
        var lines = Lines(HaproxyWithout(config, site)).ToList();
        var start = lines.FindIndex(l => Words(l) is ["frontend", var name, ..] && name == request.EntryPoint);
        if (start < 0)
            return null;
        var end = lines.FindIndex(start + 1, l => Words(l) is [var first, ..] && IsSection(first));
        if (end < 0)
            end = lines.Count;
        var at = lines.FindIndex(start + 1, end - start - 1, l => l.TrimStart().StartsWith("default_backend", StringComparison.Ordinal));
        if (at < 0)
        {
            at = end;
            // Empty lines, and the "# wilco begin" that opens the marked backend of another site: it belongs to the next section, not to this frontend.
            while (at > start + 1 && (lines[at - 1].Trim().Length == 0 || IsBegin(lines[at - 1])))
                at--;
        }

        // After the last hand-written use_backend (even placed after default_backend): a hand-written route keeps priority (root script: refusal otherwise).
        var hand = lines.FindLastIndex(end - 1, end - start - 1, l => Words(l) is ["use_backend", ..] && !RouteLine().IsMatch(l));
        if (hand >= at)
            at = hand + 1;

        var indent = lines.Skip(start + 1).Take(end - start - 1).FirstOrDefault(l => l.Trim().Length > 0) is { } sample ? sample[..(sample.Length - sample.TrimStart().Length)] : "    ";
        var name = BackendPrefix + site;
        var hosts = string.Join(' ', ReverseProxySiteValidator.Hosts(request.Hosts));
        lines.InsertRange(at,
        [
            $"{indent}# wilco begin {site}",
            $"{indent}acl {name} {HostFetch} -i {hosts}",
            $"{indent}use_backend {name} if {name}",
            $"{indent}# wilco end {site}"
        ]);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            lines.RemoveAt(lines.Count - 1);
        lines.AddRange(
        [
            "",
            $"# wilco begin {site}",
            $"backend {name}",
            $"    server s1 {request.Target.Trim()}{(request.TargetHttps ? " ssl verify none" : "")} check",
            $"# wilco end {site}"
        ]);
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>The wilco site as written in haproxy.cfg (to fill in "Edit"); null if it is not there.</summary>
    public static ReverseProxySiteRequest? ParseHaproxy(string? config, string site)
    {
        var name = BackendPrefix + site;
        string? frontend = null;
        string? current = null;
        var hosts = new List<string>();
        string? target = null;
        var https = false;
        var inside = false;
        foreach (var line in Lines(config))
        {
            var tokens = Words(line);
            var marker = Marker().Match(line);
            if (marker.Success)
            {
                inside = marker.Groups[2].Value == site && marker.Groups[1].Value == "begin";
                continue;
            }

            if (tokens.Count > 1 && IsSection(tokens[0]))
                current = tokens[0] == "frontend" ? tokens[1] : null;
            if (!inside)
                continue;
            if (tokens is ["acl", var acl, var fetch, "-i", ..] && acl == name && fetch is HostFetch or LegacyHostFetch)
            {
                hosts.AddRange(tokens.Skip(4));
                frontend = current;
            }
            else if (tokens is ["server", _, var address, ..])
                (target, https) = (address, tokens.Contains("ssl"));
        }

        return target is null || hosts.Count == 0
            ? null
            : new ReverseProxySiteRequest
            {
                Change = ReverseProxySiteChange.Edit, Site = site, Hosts = hosts, Target = target, TargetHttps = https, EntryPoint = frontend,
                Tls = HaproxyFrontends(config).FirstOrDefault(f => f.Name == frontend).Tls ? ReverseProxySiteTls.ProxyCertificate : ReverseProxySiteTls.None
            };
    }

    private static bool IsSection(string keyword) => SectionKeywords.Split('|').Contains(keyword, StringComparer.Ordinal);

    /// <summary>Words of a haproxy.cfg line as the proxy reading sees them (spaces or tabs, quotes, comment ignored).</summary>
    private static List<string> Words(string line) => HaproxyConfig.Tokens(line);

    private static IEnumerable<string> Lines(string? text) => (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Join(List<string> lines, string original) => string.Join('\n', lines) is var joined && !original.EndsWith('\n') ? joined.TrimEnd('\n') : joined;

    // ------------------------------------------------------------------ preview

    /// <summary>
    ///     Preview lines: added, removed, and <paramref name="context" /> neighbouring lines; "…" between two distant chunks. Secrets
    ///     masked (<see cref="MaskSecrets(IEnumerable{string})" />): a neighbouring "stats auth" or userlist line went out in clear.
    /// </summary>
    public static IReadOnlyList<DiffLine> Preview(string before, string after, int context = 3)
    {
        var diff = DockerComposeRules.Diff(before, after);
        var masked = MaskSecrets(diff.Select(l => l.Text));
        var all = diff.Select((l, i) => l with { Text = masked[i] }).ToList();
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Kind == DiffKind.Same)
                continue;
            for (var j = Math.Max(0, i - context); j <= Math.Min(all.Count - 1, i + context); j++)
                keep[j] = true;
        }

        var result = new List<DiffLine>();
        for (var i = 0; i < all.Count; i++)
        {
            if (keep[i])
                result.Add(all[i]);
            else if (result.Count > 0 && result[^1].Text != "…" && i + 1 < all.Count && keep.Skip(i + 1).Any(k => k))
                result.Add(new DiffLine(DiffKind.Same, "…"));
        }

        return result;
    }

    // ------------------------------------------------------------------ command catalog

    /// <summary>Paths wilco may write on a Traefik: the file of a wilco site, or its temporary file, in the folder that is read.</summary>
    public static bool IsTraefikWritable(string directory, string path) =>
        ReverseProxyValidator.IsConfigPath(path) && path.StartsWith(directory.TrimEnd('/') + "/", StringComparison.Ordinal)
                                                 && Path.GetFileName(path) is var file
                                                 && ((file.StartsWith(ServicePrefix, StringComparison.Ordinal) && file.EndsWith(".yml", StringComparison.Ordinal)
                                                      && Key().IsMatch(file[ServicePrefix.Length..^4]))
                                                     || (file.StartsWith("." + ServicePrefix, StringComparison.Ordinal) && file.EndsWith(".yml.tmp", StringComparison.Ordinal)
                                                         && Key().IsMatch(file[(ServicePrefix.Length + 1)..^8])))
                                                 && path.LastIndexOf('/') == directory.TrimEnd('/').Length;

    private static string Sudo(string user) => user == "root" ? "" : "sudo -n ";

    /// <summary>
    ///     Traefik: read, through the instance's root script (<see cref="ReverseProxyAgentRules.HelperPath" />), the file of a wilco site
    ///     (<c>read</c> and its key), or else the static configuration set in the script (<c>static</c>); missing: exit <see cref="MissingExit" />.
    /// </summary>
    public static ReverseProxyCommand TraefikRead(string user, string tag, string path) =>
        new(ReverseProxyVerb.Read, $"{Sudo(user)}{Helper(tag)} " + (SiteOf(path) is { } site ? $"read {HelperSite(site)}" : "static"));

    /// <summary>Traefik: write a site's file through the root script (<c>put</c>); the content is sent as base64 (closed alphabet), decoded on the proxy and read from standard input.</summary>
    public static ReverseProxyCommand TraefikPut(string user, string tag, string site, string content) =>
        new(ReverseProxyVerb.Write,
            $"printf '%s' '{Convert.ToBase64String(Encoding.UTF8.GetBytes(content))}' | base64 -d | {Sudo(user)}{Helper(tag)} put {HelperSite(site)}");

    /// <summary>Traefik: remove a site's file through the root script (<c>rm</c>).</summary>
    public static ReverseProxyCommand TraefikRemove(string user, string tag, string site) => new(ReverseProxyVerb.Remove, $"{Sudo(user)}{Helper(tag)} rm {HelperSite(site)}");

    /// <summary>HAProxy: read haproxy.cfg through the instance's root script (<c>read</c>); missing: exit <see cref="MissingExit" />.</summary>
    public static ReverseProxyCommand HaproxyRead(string user, string tag) => new(ReverseProxyVerb.Read, $"{Sudo(user)}{Helper(tag)} read");

    /// <summary>HAProxy: does the root script know this version's orders, and does HAProxy run (<c>status</c>)? Stopped: exit <see cref="StoppedExit" />.</summary>
    public static ReverseProxyCommand HaproxyStatus(string user, string tag) => new(ReverseProxyVerb.Read, $"{Sudo(user)}{Helper(tag)} status");

    /// <summary>Harmless order that no key of wilco accepts on a proxy: <see cref="IsKeyLimited" /> reads its answer.</summary>
    public static ReverseProxyCommand KeyProbe { get; } = new(ReverseProxyVerb.Read, "echo " + ProbeText);

    private const string ProbeText = "wilco-probe";

    /// <summary>
    ///     Was <see cref="KeyProbe" /> refused? Write account: by the root script (<see cref="GateExit" />); read account: the forced <c>cat</c>
    ///     answered the file instead.
    /// </summary>
    public static bool IsKeyLimited(bool write, int exit, string output) =>
        write ? exit == GateExit : exit == 0 && output.Trim() is { Length: > 0 } text && text != ProbeText;

    /// <summary>
    ///     HAProxy: new version through the root script (<c>put</c>: checked by <c>haproxy -c</c>, the old one kept, put in place, reloaded,
    ///     the old one restored if HAProxy does not load it); the content is sent as base64 (closed alphabet), decoded on the proxy and read from standard input.
    ///     <paramref name="before" />: the file read by wilco, whose SHA-256 hash is checked again by the script under the lock (changed
    ///     in the meantime: exit <see cref="ChangedExit" />, nothing written); <paramref name="lockWaitSeconds" />: wait for the lock (1 to 99 s),
    ///     below the command's timeout.
    /// </summary>
    public static ReverseProxyCommand HaproxyPut(string user, string tag, string content, string? before, int lockWaitSeconds) =>
        new(ReverseProxyVerb.Write,
            $"printf '%s' '{Convert.ToBase64String(Encoding.UTF8.GetBytes(content))}' | base64 -d | {Sudo(user)}{Helper(tag)} put {TextRules.Sha256Hex(before ?? "")} " +
            (lockWaitSeconds is >= 1 and <= 99 ? lockWaitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(nameof(lockWaitSeconds))));

    /// <summary>Wait for the haproxy.cfg lock for a command bounded to <paramref name="timeout" />: half of it (1 to 60 s), the rest to check and reload.</summary>
    public static int HaproxyLockWait(TimeSpan timeout) => Math.Clamp((int)timeout.TotalSeconds / 2, 1, 60);

    private static string Helper(string tag) =>
        ReverseProxyAgentRules.IsTag(tag) ? ReverseProxyAgentRules.HelperPath(tag) : throw new ArgumentException("Étiquette refusée", nameof(tag));

    private static string HelperSite(string site) => ReverseProxySiteValidator.IsSiteKey(site) ? site : throw new ArgumentException("Site refusé", nameof(site));

    /// <summary>
    ///     Site key of a wilco site file path ("wilco-site-…"): never null for such a path, even too long or malformed
    ///     (<see cref="HelperSite" /> then refuses it); null only for another file, read as the static configuration.
    /// </summary>
    private static string? SiteOf(string path) =>
        Path.GetFileName(path) is var file && file.StartsWith(ServicePrefix, StringComparison.Ordinal)
            ? file.EndsWith(".yml", StringComparison.Ordinal) ? file[ServicePrefix.Length..^4] : file
            : null;

}
