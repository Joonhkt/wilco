using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Neutral repository: general rules, without a list of names to protect. A domain name or mail address is reserved for
///     examples (example.com, .example, .test…) or belongs to a cited public site (documentation, package repositories); no internal network
///     suffix; a public IPv4 address is a documentation address; hard-coded colors only in the theme files;
///     no font loaded from outside; no work log marker in a comment or in a file name; every
///     cited file of the repository exists. In the test projects, names and addresses are only read in comments: their data
///     is fictitious and serves precisely to exercise these rules (internal suffixes, public and private ranges).
/// </summary>
[TestFixture]
public sealed partial class NeutralRepositoryTests
{
    private const int MaxHits = 50;

    private static readonly string[] _Skipped = ["/bin/", "/obj/", "/node_modules/", "/TestResults/", "wwwroot/lib/"];

    private static readonly string[] _TestProjects = ["Wilco.Api.Tests/", "Wilco.Portail.Tests/", "Wilco.Contrats.Tests/"];

    /// <summary>Public third-party sites cited by the code and the help (documentation, package repositories, public services): the name and
    /// its subdomains.</summary>
    private static readonly string[] _PublicSites =
    [
        "microsoft.com", "office.com", "office365.com", "microsoftonline.com", "azure.com", "windows.net", "aka.ms",
        "debian.org", "ubuntu.com", "launchpad.net", "proxmox.com", "rockylinux.org", "almalinux.org", "centos.org", "redhat.com",
        "fedorapeople.org", "fedoraproject.org", "alpinelinux.org", "postgresql.org", "zabbix.com", "docker.com", "docker.io", "ghcr.io",
        "github.com", "githubusercontent.com", "w3.org", "schemastore.org", "adaptivecards.io", "letsencrypt.org",
        "osv.dev", "endoflife.date", "cisa.gov", "cyber.gouv.fr", "nist.gov", "first.org", "cloudbase.it", "ntp.org", "slack.com", "google.com",
        "googleapis.com", "googleusercontent.com", "prometheus.io", "grafana.com", "haproxy.org", "openssh.com", "truenas.com",
        "opentofu.org", "draw.io", "axllent.org", "community-scripts.org", "nip.io", "apalrd.net", "gnu.org", "fsf.org"
    ];

    /// <summary>
    ///     Tenant services (Entra ID, Entra External ID, Odoo Online): the service itself, or an obviously fictitious tenant
    ///     (<see cref="_FictitiousTenants" />); never the name of a real tenant.
    /// </summary>
    private static readonly string[] _TenantServices = ["onmicrosoft.com", "ciamlogin.com", "odoo.com"];

    /// <summary>Tenant names reserved for examples (Microsoft documentation, RFC 2606).</summary>
    private static readonly string[] _FictitiousTenants = ["contoso", "example"];

    /// <summary>Well-known technical names under an internal suffix (metadata service of a cloud, host seen from a container).</summary>
    private static readonly string[] _TechnicalInternalNames = ["metadata.google.internal", "host.docker.internal"];

    /// <summary>Allowed public IPv4 addresses: public resolvers and cloud metadata services.</summary>
    private static readonly string[] _PublicAddresses = ["1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9", "169.254.169.254", "168.63.129.16"];

    /// <summary>Dotted numbers that are not addresses: object identifier (OID subjectAltName), section number of a standard.</summary>
    private static readonly string[] _NotAddresses = ["2.5.29.17", "3.1.3.7"];

    /// <summary>Non-public ranges: private, shared, loopback, link-local, multicast, documentation, trials.</summary>
    private static readonly (uint Network, int Prefix)[] _NonPublic =
    [
        Net("0.0.0.0", 8), Net("10.0.0.0", 8), Net("100.64.0.0", 10), Net("127.0.0.0", 8), Net("169.254.0.0", 16), Net("172.16.0.0", 12),
        Net("192.0.0.0", 24), Net("192.0.2.0", 24), Net("192.168.0.0", 16), Net("198.18.0.0", 15), Net("198.51.100.0", 24),
        Net("203.0.113.0", 24), Net("224.0.0.0", 3)
    ];

    private static readonly Lazy<IReadOnlyList<RepositoryFile>> _Files = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    [Test]
    public void Files_WhenScanned_ShouldOnlyNameReservedOrPublicDomains()
    {
        var hits = Hits(f => f.Scanned, (f, line) => DomainCandidates(f.Path, line).Where(h => !IsInternalName(h) && !IsAllowedDomain(h)));

        Assert.That(hits, Is.Empty, "domaine hors des noms réservés aux exemples (example.com, .example, .test…) et des sites publics cités :\n"
                                    + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldOnlyWriteMailsInReservedOrPublicDomains()
    {
        var hits = Hits(f => f.Scanned, (_, line) => Mail().Matches(line).Select(m => m.Groups[1].Value)
            .Where(d => !TechnicalSuffix().IsMatch(d) && !IsAllowedDomain(d)));

        Assert.That(hits, Is.Empty, "adresse mail hors d'un domaine réservé aux exemples (example.com…) :\n" + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldNameNoInternalNetworkSuffix()
    {
        var hits = Hits(f => f.Scanned, (_, line) => InternalName().Matches(line).Select(m => m.Groups[1].Value)
            .Where(h => !Reserved().IsMatch(h.ToLowerInvariant()) && !_TechnicalInternalNames.Contains(h.ToLowerInvariant(), StringComparer.Ordinal)));

        Assert.That(hits, Is.Empty, "nom en .lan, .internal, .interne, .corp ou .local (hors example.local) :\n" + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldOnlyWriteDocumentationPublicAddresses()
    {
        var hits = Hits(f => f.Scanned, (_, line) =>
        {
            var text = SvgPath().Replace(line, "");
            return Ipv4().Matches(text)
                .Where(m => !VersionBefore().IsMatch(text[..m.Index]) && !QuotedVersion(text, m.Index))
                .Select(m => m.Groups[1].Value)
                .Where(a => !_PublicAddresses.Contains(a, StringComparer.Ordinal) && !_NotAddresses.Contains(a, StringComparer.Ordinal) && !IsNonPublic(a));
        });

        Assert.That(hits, Is.Empty, "adresse IPv4 publique : 192.0.2.0/24, 198.51.100.0/24 ou 203.0.113.0/24 à la place :\n" + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldKeepHardCodedColorsInThemeFiles()
    {
        // Style rule: style sheets and markup read tokens; colors are only written in the theme files.
        var hits = Hits(f => IsStyleOrMarkup(f.Path) && !IsThemeFile(f.Path) ? f.Lines : [], (_, line) => Color().Matches(line).Select(m => m.Value));

        Assert.That(hits, Is.Empty, "couleur en dur hors d'un fichier de thème : la mettre dans theme.css (jeton) et lire le jeton :\n"
                                    + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldLoadNoExternalFont()
    {
        var hits = Hits(f => f.Lines, (_, line) => ExternalFont().Matches(line).Select(m => m.Value))
            .Concat(_Files.Value.Where(f => f.Path.EndsWith(".css", StringComparison.Ordinal))
                .Where(f => ExternalFontFace().IsMatch(string.Join("\n", f.Lines)))
                .Select(f => $"{f.Path} : @font-face chargée par une adresse"))
            .Take(MaxHits)
            .ToList();

        Assert.That(hits, Is.Empty, "police chargée de l'extérieur : polices du système ou fichier livré avec le thème :\n" + string.Join("\n", hits));
    }

    [Test]
    public void Files_WhenScanned_ShouldKeepNoWorkLogInComments()
    {
        // "PO" (the author) may stay; log dates, working versions, tickets and test sessions are refused.
        // A text in quotes shows a display ("le 18/10", "03/10 à 14:20"): it is data, not a log.
        var hits = Hits(f => f.Comments, (_, line) => WorkLog().Matches(Quoted().Replace(line, "« »")).Select(m => m.Value));

        Assert.That(hits, Is.Empty, "journal de travail dans un commentaire : garder l'explication, retirer la date, la version ou le code :\n"
                                    + string.Join("\n", hits));
    }

    [Test]
    public void Paths_WhenScanned_ShouldCarryNoWorkLogMarker()
    {
        var paths = _Files.Value.Select(f => f.Path).Where(p => WorkLogPath().IsMatch(Path.GetFileName(p))).Take(MaxHits).ToList();

        Assert.That(paths, Is.Empty, "nom de fichier qui porte un marqueur de journal (tour, nuit, planche, étape, lot, ticket) : le nommer d'après ce qu'il fait :\n"
                                     + string.Join("\n", paths));
    }

    [Test]
    public void Files_WhenScanned_ShouldOnlyCiteExistingRepositoryFiles()
    {
        var root = RepositoryRoot();
        var tops = Directory.GetDirectories(root).Select(Path.GetFileName).OfType<string>()
            .Where(d => !d.StartsWith('.') && d is not ("bin" or "obj")).ToList();
        var cited = new Regex($@"(?<![\w./\\-])((?:{string.Join("|", tops.Select(Regex.Escape))})/[\w./-]*\w\.[A-Za-z0-9]+)(?![\w/*{{-]|\.\w)");
        var hits = Hits(f => f.Lines, (_, line) => cited.Matches(line).Select(m => m.Groups[1].Value)
            .Where(p => !File.Exists(Path.Combine(root, p)) && !Directory.Exists(Path.Combine(root, p))));

        Assert.That(hits, Is.Empty, "fichier du dépôt cité mais absent : retirer le renvoi ou corriger le chemin :\n" + string.Join("\n", hits));
    }

    private static List<string> Hits(Func<RepositoryFile, IReadOnlyList<string?>> text, Func<RepositoryFile, string, IEnumerable<string>> find) =>
        _Files.Value
            .SelectMany(f => text(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => !string.IsNullOrEmpty(l.Text))
            .SelectMany(l => find(l.File, l.Text!).Distinct(StringComparer.Ordinal).Select(v => $"{l.File.Path}:{l.Line}: {v}"))
            .Take(MaxHits)
            .ToList();

    /// <summary>Hosts of web addresses, and domain names written alone outside style sheets (where "tag.class" is a selector).</summary>
    private static IEnumerable<string> DomainCandidates(string path, string line) =>
        UrlHost().Matches(line).Concat(path.EndsWith(".css", StringComparison.Ordinal) ? Enumerable.Empty<Match>() : BareDomain().Matches(line)).Select(m => m.Groups[1].Value).Where(h => !h.All(c => char.IsDigit(c) || c == '.'));

    private static bool IsAllowedDomain(string host)
    {
        var h = host.ToLowerInvariant().TrimEnd('.');
        return Reserved().IsMatch(h) || _PublicSites.Any(s => h == s || h.EndsWith("." + s, StringComparison.Ordinal))
               || _TenantServices.Any(s => h == s || _FictitiousTenants.Any(t => h == $"{t}.{s}" || h.EndsWith($".{t}.{s}", StringComparison.Ordinal)));
    }

    /// <summary>Dotted number quoted on a line that talks about a version ("1.0.0.2"): a version number, not an address.</summary>
    private static bool QuotedVersion(string text, int index) => QuoteOpen().IsMatch(text[..index]) && VersionWord().IsMatch(text);

    private static bool IsInternalName(string host) => InternalName().IsMatch(host);

    private static bool IsNonPublic(string address)
    {
        var value = ToUInt(IPAddress.Parse(address));
        return _NonPublic.Any(n => (value & Mask(n.Prefix)) == n.Network);
    }

    private static (uint Network, int Prefix) Net(string address, int prefix) => (ToUInt(IPAddress.Parse(address)) & Mask(prefix), prefix);

    private static uint Mask(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);

    private static uint ToUInt(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];
    }

    private static bool IsStyleOrMarkup(string path) => path.EndsWith(".css", StringComparison.Ordinal) || path.EndsWith(".razor", StringComparison.Ordinal);

    private static bool IsThemeFile(string path) => Path.GetFileName(path) == "theme.css" || path.StartsWith("themes/", StringComparison.Ordinal);

    private static IReadOnlyList<RepositoryFile> Load()
    {
        var root = RepositoryRoot();
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Path: Relative(root, f)))
            .Where(f => !IsGit(f.Path) && !_Skipped.Any(s => ("/" + f.Path).Contains(s, StringComparison.Ordinal)))
            .Select(f => (f.Path, Lines: Lines(f.Full)))
            .Where(f => f.Lines is not null)
            .Select(f =>
            {
                var comments = Comments(f.Path, f.Lines!);
                var scanned = _TestProjects.Any(p => f.Path.StartsWith(p, StringComparison.Ordinal)) ? comments : f.Lines!;
                return new RepositoryFile(f.Path, f.Lines!, comments, scanned);
            })
            .ToList();
    }

    // ".git" is a folder in a clone and a file ("gitdir: " pointer) in a worktree: both are outside the repository.
    private static bool IsGit(string relative) => relative.Split('/').Contains(".git", StringComparer.Ordinal);

    /// <summary>Lines of a text file; null for a binary file.</summary>
    private static string?[]? Lines(string file)
    {
        var bytes = File.ReadAllBytes(file);
        return Array.IndexOf(bytes, (byte)0) >= 0 ? null : Encoding.UTF8.GetString(bytes).Split('\n');
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    /// <summary>
    ///     Text of the comments, line by line (null outside a comment): "//", "/* */" and "@* *@" in the code, the style sheets and
    ///     the markup; "#" at the start of a line in scripts, configuration and Dockerfiles; "&lt;!-- --&gt;" in XML and Markdown.
    /// </summary>
    private static string?[] Comments(string path, IReadOnlyList<string?> lines)
    {
        var kind = KindOf(path);
        var result = new string?[lines.Count];
        string? blockEnd = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i] ?? "";
            if (kind == CommentKind.Hash)
            {
                var t = line.TrimStart();
                result[i] = t.StartsWith('#') && !t.StartsWith("#!", StringComparison.Ordinal) ? t : null;
                continue;
            }

            if (kind == CommentKind.None)
                continue;

            var text = new StringBuilder();
            var inString = false;
            for (var j = 0; j < line.Length;)
            {
                if (blockEnd is not null)
                {
                    var end = line.IndexOf(blockEnd, j, StringComparison.Ordinal);
                    text.Append(end < 0 ? line[j..] : line[j..end]).Append(' ');
                    if (end < 0)
                        break;
                    j = end + blockEnd.Length;
                    blockEnd = null;
                    continue;
                }

                if (kind == CommentKind.Xml)
                {
                    if (string.CompareOrdinal(line, j, "<!--", 0, 4) == 0)
                    {
                        blockEnd = "-->";
                        j += 4;
                        continue;
                    }

                    j++;
                    continue;
                }

                var c = line[j];
                if (inString)
                {
                    if (c == '\\')
                        j++;
                    else if (c == '"')
                        inString = false;
                    j++;
                    continue;
                }

                if (c == '"')
                    inString = true;
                else if (string.CompareOrdinal(line, j, "//", 0, 2) == 0 && kind == CommentKind.Code && (j == 0 || line[j - 1] != ':'))
                {
                    text.Append(line[(j + 2)..]);
                    break;
                }
                else if (string.CompareOrdinal(line, j, "/*", 0, 2) == 0)
                {
                    blockEnd = "*/";
                    j += 2;
                    continue;
                }
                else if (string.CompareOrdinal(line, j, "@*", 0, 2) == 0 && path.EndsWith(".razor", StringComparison.Ordinal))
                {
                    blockEnd = "*@";
                    j += 2;
                    continue;
                }

                j++;
            }

            result[i] = text.Length > 0 ? text.ToString() : null;
        }

        return result;
    }

    private static CommentKind KindOf(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (name.StartsWith(".env", StringComparison.Ordinal) || name.StartsWith("Dockerfile", StringComparison.Ordinal) || name is ".gitignore" or ".dockerignore" or ".gitattributes" or ".editorconfig")
            return CommentKind.Hash;
        return extension switch
        {
            ".cs" or ".js" or ".ts" or ".razor" or ".cshtml" => CommentKind.Code,
            ".css" or ".scss" => CommentKind.Style,
            ".sh" or ".yml" or ".yaml" or ".py" or ".ps1" or ".toml" or ".conf" or ".ini" or ".service" or ".timer" => CommentKind.Hash,
            ".xml" or ".csproj" or ".props" or ".targets" or ".resx" or ".html" or ".htm" or ".svg" or ".slnx" or ".md" => CommentKind.Xml,
            _ => CommentKind.None
        };
    }

    private enum CommentKind
    {
        None,
        Code,
        Style,
        Hash,
        Xml
    }

    private sealed record RepositoryFile(string Path, IReadOnlyList<string?> Lines, IReadOnlyList<string?> Comments, IReadOnlyList<string?> Scanned);

    /// <summary>Names reserved for examples and trials (RFC 2606, RFC 6761): example.com/.org/.net, example.local, .example, .test,
    /// .invalid, .localhost.</summary>
    [GeneratedRegex(@"(?:^|\.)(?:example\.(?:com|org|net|local)|example|test|invalid|localhost)$")]
    private static partial Regex Reserved();

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://(?:[^\s/@""'<>]*@)?([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)")]
    private static partial Regex UrlHost();

    /// <summary>Domain name written alone, in lowercase, under a common public suffix (.NET code names start with a capital).</summary>
    [GeneratedRegex(@"(?<![\w.@/:-])((?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+(?:com|net|org|fr|be|eu|io|de|ch|lu|nl|uk|dev|cloud|info|biz|app|co|it|es|us|ms|date|gov|ai|me))(?![\w-]|\.[a-z])")]
    private static partial Regex BareDomain();

    [GeneratedRegex(@"(?<![\w.+-])[A-Za-z0-9._%+-]+@((?:[a-z0-9-]+\.)+[a-z]{2,})(?![\w-]|\.[a-z])")]
    private static partial Regex Mail();

    /// <summary>systemd units and file extensions that follow an "@" without being a domain ("wilco-maint@2.service").</summary>
    [GeneratedRegex(@"\.(?:service|socket|timer|target|mount|path|slice|device|json|count|cs|md|xml|yml|yaml|sh|txt|log|conf)$")]
    private static partial Regex TechnicalSuffix();

    [GeneratedRegex(@"(?<![\w.@-])((?:[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?\.)+(?:lan|internal|interne|corp|local|intra))(?![\w-]|\.[a-z])")]
    private static partial Regex InternalName();

    [GeneratedRegex(@"(?<![\w.])((?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3})(?![\w.]|\.\d)")]
    private static partial Regex Ipv4();

    /// <summary>Dotted number preceded by a version word ("version", "v") or by a "|" column of a software inventory.</summary>
    [GeneratedRegex(@"(?:\b[Vv]ersion|\bv|\|)\s*[:=]?\s*$")]
    private static partial Regex VersionBefore();

    /// <summary>SVG path (d attribute): numbers, never addresses.</summary>
    [GeneratedRegex(@"\bd=""[^""]*""")]
    private static partial Regex SvgPath();

    [GeneratedRegex(@"[«""]\s*$")]
    private static partial Regex QuoteOpen();

    [GeneratedRegex(@"\b[Vv]ersions?\b")]
    private static partial Regex VersionWord();

    /// <summary>Text between quotes « … » or "…" (up to the end of the line if they do not close on it).</summary>
    [GeneratedRegex(@"«[^»]*(?:»|$)|""[^""]*(?:""|$)")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?<![\w&])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3,4})\b|\b(?:rgba?|hsla?)\(\s*\d")]
    private static partial Regex Color();

    [GeneratedRegex(@"fonts\.googleapis\.com|fonts\.gstatic\.com|use\.typekit\.net|fonts\.bunny\.net", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalFont();

    [GeneratedRegex(@"@font-face\s*\{[^}]*url\(\s*['""]?(?:https?:)?//", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalFontFace();

    /// <summary>
    ///     Log markers: day/month date without year or time (a date followed by the year, by a time or preceded by the day of the
    ///     week describes trial data; "172.16/12" is a range), 0.x.y working version, ticket (letter F or B and three
    ///     digits), branch code, batch, numbered session, night session. The numbered steps of a window or a wizard ("Step 1") describe the screen: allowed.
    /// </summary>
    [GeneratedRegex(@"(?<!(?i:lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche|monday|tuesday|wednesday|thursday|friday|saturday|sunday)\s)(?<![.\d])\b(?:0[1-9]|[12][0-9]|3[01])(?:-(?:0[1-9]|[12][0-9]|3[01]))?/(?:0[1-9]|1[0-2])\b(?!/\d|\s*(?:(?:à|at)\s*)?\d{1,2}[:h]\d{2})|(?<![\d.vV])0\.[1-9][0-9]?\.[0-9]+(?:\.[0-9]+)?(?![\d.])|\b[FB][0-9]{3}\b|\br2[0-9]{2,3}\b|\b[Ll]ots? L?[0-9]+\b|\b[Tt]ours? [0-9]+\b|\b[Tt]our de nuit\b|\b[Nn]uits? du\b|\b[Pp]lanches?\b")]
    private static partial Regex WorkLog();

    [GeneratedRegex(@"Tour[0-9]|Night[A-Z0-9]|Nuit[A-Z0-9]|Planche|Step[0-9]|(?<![A-Za-z])Lot[A-Z0-9]|(?<![A-Za-z0-9])R[0-9]{3}")]
    private static partial Regex WorkLogPath();
}
