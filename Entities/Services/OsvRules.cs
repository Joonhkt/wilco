using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;

namespace Entities.Services;

/// <summary>A question asked to OSV: a package of an ecosystem at a version ("Ubuntu:20.04:LTS", "php7.4", "7.4.3-4ubuntu2.22").</summary>
public sealed record OsvQuery(string Ecosystem, string Name, string Version)
{
    /// <summary>Cache key (one row per question).</summary>
    public string Key => $"{Ecosystem}|{Name}|{Version}";
}

/// <summary>A version that fixes a vulnerability, for a package of an ecosystem ("Ubuntu:20.04:LTS", "openssl", "1.1.1f-1ubuntu2.22").</summary>
public sealed record OsvFix(string Ecosystem, string Name, string Fixed);

/// <summary>
///     A vulnerability read in OSV: identifier, CVE number, CVSS score (null: no vector), plain rating from the database, preview
///     (one sentence), upstream CVE, full summary, versions that fix it per package (null: record read before they were kept),
///     publication day (null: unknown).
/// </summary>
public sealed record OsvVulnerability(
    string Id,
    string? Cve,
    double? Score,
    VulnerabilitySeverity Rating,
    string Summary,
    IReadOnlyList<string> Upstream,
    string Details = "",
    IReadOnlyList<OsvFix>? Fixes = null,
    DateOnly? Published = null)
{
    /// <summary>Identifier shown: the CVE if known, otherwise that of the database.</summary>
    public string Shown => Cve ?? Id;
}

/// <summary>CVSS severity thresholds (Settings): critical, high, medium; below, low.</summary>
public sealed record SeverityThresholds(double Critical, double High, double Medium)
{
    public static SeverityThresholds Default { get; } = new(9, 7, 4);

    public VulnerabilitySeverity Of(double score) =>
        score >= Critical ? VulnerabilitySeverity.Critical : score >= High ? VulnerabilitySeverity.High : score >= Medium ? VulnerabilitySeverity.Medium : VulnerabilitySeverity.Low;
}

/// <summary>
///     OSV vulnerability database (api.osv.dev, free, no key): ecosystem of a distribution, grouped questions (/v1/querybatch),
///     identifiers of vulnerabilities returned, record of a vulnerability (/v1/vulns/{id}): CVE, CVSS v3 score computed from its
///     vector, otherwise the database rating (Ubuntu, GHSA, AlmaLinux). Pure core, tested on real responses.
/// </summary>
public static class OsvRules
{
    /// <summary>
    ///     OSV ecosystem of a distribution's packages: "Ubuntu:20.04:LTS" (LTS release: even year, April), "Debian:12", "AlmaLinux:9",
    ///     "Rocky Linux:9", "Alpine:v3.19", "openSUSE:Leap 15.5", Red Hat by its version ("Red Hat:enterprise_linux:9", repositories
    ///     added by <see cref="Queries" />; "…:10.0" since 10); null: distribution without a database in OSV (Oracle Linux, CentOS,
    ///     Fedora, SUSE Linux Enterprise: package vulnerabilities unknown).
    /// </summary>
    public static string? Ecosystem(GuestOsRelease? os)
    {
        if (os is null || os.Version.Length == 0)
            return null;
        return os.Id switch
        {
            "ubuntu" when SoftwareVersions.Prefix(os.Version, 2) is var v && v.Length > 0 => IsUbuntuLts(v) ? $"Ubuntu:{v}:LTS" : $"Ubuntu:{v}",
            "debian" when SoftwareVersions.Prefix(os.Version, 1) is { Length: > 0 } v => $"Debian:{v}",
            "almalinux" when SoftwareVersions.Prefix(os.Version, 1) is { Length: > 0 } v => $"AlmaLinux:{v}",
            "rocky" when SoftwareVersions.Prefix(os.Version, 1) is { Length: > 0 } v => $"Rocky Linux:{v}",
            "alpine" when SoftwareVersions.Prefix(os.Version, 2) is { Length: > 0 } v => $"Alpine:v{v}",
            "rhel" => RedHat(os.Version),
            "opensuse-leap" when SoftwareVersions.Prefix(os.Version, 2) is { Length: > 0 } v => $"openSUSE:Leap {v}",
            _ => null
        };
    }

    /// <summary>Red Hat 7, 8, 9 by the major version (its repositories added by <see cref="Queries" />); since 10, by the minor one ("10.0").</summary>
    private static string? RedHat(string version)
    {
        var major = SoftwareVersions.Prefix(version, 1);
        if (major is "7" or "8" or "9")
            return $"Red Hat:enterprise_linux:{major}";
        return int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 10 && SoftwareVersions.Prefix(version, 2) is var minor
               && minor.Contains('.', StringComparison.Ordinal)
            ? $"Red Hat:enterprise_linux:{minor}"
            : null;
    }

    /// <summary>Ubuntu LTS: 20.04, 22.04, 24.04… (even year, April release).</summary>
    public static bool IsUbuntuLts(string version) =>
        version.Split('.') is [var year, "04"] && int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y % 2 == 0;

    /// <summary>
    ///     Questions for a package, according to the OSV records (api.osv.dev): Debian, Ubuntu and Alpine by their source package and its
    ///     version; Rocky and openSUSE by their .src.rpm; AlmaLinux and Red Hat by the package itself ("openssl-libs"); rpm as
    ///     "epoch:version-release". Red Hat 8 and 9: BaseOS and AppStream repositories, 7: Server. None without an ecosystem.
    /// </summary>
    public static IReadOnlyList<OsvQuery> Queries(string? ecosystem, InstalledPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (ecosystem is null)
            return [];
        var (name, version) = ecosystem.Split(':')[0] switch
        {
            "Ubuntu" or "Debian" or "Alpine" => (package.Source ?? package.Name, package.SourceVersion ?? package.Version),
            "Rocky Linux" or "openSUSE" => (package.Source ?? package.Name, package.Version),
            _ => (package.Name, package.Version)
        };
        string[] streams = ecosystem switch
        {
            "Red Hat:enterprise_linux:7" => [ecosystem + "::server"],
            "Red Hat:enterprise_linux:8" or "Red Hat:enterprise_linux:9" => [ecosystem + "::baseos", ecosystem + "::appstream"],
            _ => [ecosystem]
        };
        return [.. streams.Select(e => new OsvQuery(e, name, version))];
    }

    /// <summary>Questions per /v1/querybatch call (OSV limit).</summary>
    public const int BatchSize = 1000;

    /// <summary>Body of /v1/querybatch; a question already partly read carries the next page ("page_token").</summary>
    public static string BatchRequest(IReadOnlyList<OsvQuery> queries, IReadOnlyList<string?>? pageTokens = null)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var array = new JsonArray();
        for (var i = 0; i < queries.Count; i++)
        {
            var query = queries[i];
            var item = new JsonObject
            {
                ["package"] = new JsonObject { ["name"] = query.Name, ["ecosystem"] = query.Ecosystem },
                ["version"] = query.Version
            };
            if (pageTokens is not null && i < pageTokens.Count && pageTokens[i] is { Length: > 0 } token)
                item["page_token"] = token;
            array.Add(item);
        }

        return new JsonObject { ["queries"] = array }.ToJsonString();
    }

    /// <summary>
    ///     Response of /v1/querybatch: for each question, in order, the identifiers of vulnerabilities and their modification date, and
    ///     the next page ("next_page_token") if there is one.
    /// </summary>
    public static IReadOnlyList<(IReadOnlyList<(string Id, string Modified)> Vulns, string? NextPage)> ParseBatch(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var results = new List<(IReadOnlyList<(string, string)>, string?)>();
        if (!document.RootElement.TryGetProperty("results", out var array) || array.ValueKind != JsonValueKind.Array)
            return results;
        foreach (var result in array.EnumerateArray())
        {
            var vulns = new List<(string, string)>();
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("vulns", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var vuln in list.EnumerateArray())
                {
                    if (JsonRead.Str(vuln, "id") is { } id)
                        vulns.Add((id, JsonRead.Str(vuln, "modified") ?? ""));
                }
            }

            results.Add((vulns, result.ValueKind == JsonValueKind.Object && JsonRead.Str(result, "next_page_token") is { Length: > 0 } next ? next : null));
        }

        return results;
    }

    /// <summary>
    ///     Record of a vulnerability (/v1/vulns/{id}): CVE (the identifier itself, its only CVE alias or its only upstream CVE), CVSS v3
    ///     score (the highest of its vectors), database rating ("Ubuntu": medium, GHSA: HIGH, AlmaLinux: "Important:" at the head of the
    ///     summary), summary.
    /// </summary>
    public static OsvVulnerability? ParseVulnerability(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || JsonRead.Str(root, "id") is not { } id)
            return null;
        var cves = new List<string>();
        if (id.StartsWith("CVE-", StringComparison.Ordinal))
            cves.Add(id);
        foreach (var field in new[] { "aliases", "upstream" })
        {
            if (root.TryGetProperty(field, out var list) && list.ValueKind == JsonValueKind.Array)
                cves.AddRange(list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
                    .Where(c => c.StartsWith("CVE-", StringComparison.Ordinal)));
        }

        cves = [.. cves.Distinct(StringComparer.Ordinal)];
        double? score = null;
        var rating = VulnerabilitySeverity.Unknown;
        if (root.TryGetProperty("severity", out var severities) && severities.ValueKind == JsonValueKind.Array)
        {
            foreach (var severity in severities.EnumerateArray())
            {
                var type = JsonRead.Str(severity, "type");
                var value = JsonRead.Str(severity, "score") ?? "";
                if (type == "CVSS_V3" && Cvss3(value) is { } computed)
                    score = Math.Max(score ?? 0, computed);
                else if (type == "Ubuntu")
                    rating = Max(rating, Rating(value));
            }
        }

        if (root.TryGetProperty("database_specific", out var specific) && specific.ValueKind == JsonValueKind.Object && JsonRead.Str(specific, "severity") is { } text)
            rating = Max(rating, Rating(text));
        var summary = JsonRead.Str(root, "summary") ?? "";
        if (summary.Split(':', 2) is [var prefix, _] && Rating(prefix) is var advisory && advisory != VulnerabilitySeverity.Unknown && prefix.Length <= 10)
            rating = Max(rating, advisory);
        var details = Flat(summary.Length > 0 ? summary : JsonRead.Str(root, "details") ?? "");
        if (summary.Length == 0)
            summary = FirstSentence(details);
        DateOnly? published = JsonRead.Str(root, "published") is { Length: >= 10 } day
                              && DateOnly.TryParseExact(day[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
        return new OsvVulnerability(id, cves.Count == 1 ? cves[0] : null, score, rating, summary, cves, details, Fixes(root), published);
    }

    /// <summary>Versions that fix, per package: affected[].package (ecosystem, name) and affected[].ranges[].events[].fixed.</summary>
    private static List<OsvFix> Fixes(JsonElement root)
    {
        var fixes = new List<OsvFix>();
        if (!root.TryGetProperty("affected", out var affected) || affected.ValueKind != JsonValueKind.Array)
            return fixes;
        foreach (var entry in affected.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("package", out var package) || JsonRead.Str(package, "ecosystem") is not { } ecosystem
                || JsonRead.Str(package, "name") is not { } name || !entry.TryGetProperty("ranges", out var ranges) || ranges.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var range in ranges.EnumerateArray())
            {
                if (range.ValueKind != JsonValueKind.Object || !range.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
                    continue;
                fixes.AddRange(events.EnumerateArray().Select(e => JsonRead.Str(e, "fixed")).OfType<string>().Where(f => f.Length > 0)
                    .Select(f => new OsvFix(ecosystem, name, f)));
            }
        }

        return [.. fixes.Distinct()];
    }

    /// <summary>
    ///     Version that fixes the vulnerability for the package and ecosystem of the question: the lowest of the fixed versions above the
    ///     installed version (one branch per range), in package manager order (<see cref="PackageVersions" />: epoch, "~");
    ///     Red Hat: all repositories together. Null: none.
    /// </summary>
    public static string? FixedFor(IReadOnlyList<OsvFix> fixes, OsvQuery query)
    {
        ArgumentNullException.ThrowIfNull(fixes);
        ArgumentNullException.ThrowIfNull(query);
        static string Base(string ecosystem) => ecosystem.Split("::", 2)[0];
        var mine = fixes.Where(f => f.Name == query.Name && f.Ecosystem == query.Ecosystem).ToList();
        if (mine.Count == 0)
            mine = [.. fixes.Where(f => f.Name == query.Name && Base(f.Ecosystem) == Base(query.Ecosystem))];
        var order = PackageVersions.For(query.Ecosystem);
        return mine.Select(f => f.Fixed).Where(f => order.Compare(f, query.Version) > 0).OrderBy(f => f, order).FirstOrDefault();
    }

    /// <summary>
    ///     Severity of a vulnerability: by its CVSS score and the thresholds; without a score, the database rating; otherwise unknown.
    /// </summary>
    public static VulnerabilitySeverity Severity(OsvVulnerability vulnerability, SeverityThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(vulnerability);
        ArgumentNullException.ThrowIfNull(thresholds);
        return vulnerability.Score is { } score ? thresholds.Of(score) : vulnerability.Rating;
    }

    /// <summary>
    ///     Vulnerabilities of a question, one per CVE: a record that groups several CVEs (USN, ALSA) is only kept if one of them has no
    ///     record of its own; for a same CVE, the best rated record. Sorted from most to least severe, then by identifier.
    /// </summary>
    /// <remarks>
    ///     With the question: the version that fixes each vulnerability for this package ("no fix yet" if the record gives none); with the
    ///     OSV site: its links (OSV, NVD, advisory of the distribution or of GitHub).
    /// </remarks>
    public static IReadOnlyList<VulnerabilityDto> Merge(IEnumerable<OsvVulnerability> vulnerabilities, SeverityThresholds thresholds, OsvQuery? query = null,
        string? osvSite = null)
    {
        ArgumentNullException.ThrowIfNull(vulnerabilities);
        var all = vulnerabilities.ToList();
        var single = all.Where(v => v.Cve is not null).Select(v => v.Cve!).ToHashSet(StringComparer.Ordinal);
        var kept = all.Where(v => v.Cve is not null || v.Upstream.Count == 0 || v.Upstream.Any(c => !single.Contains(c)));
        return
        [
            .. kept.GroupBy(v => v.Shown, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(v => v.Score ?? -1).ThenByDescending(v => v.Rating).First())
                .Select(v =>
                {
                    var fixedIn = v.Fixes is { } fixes && query is not null ? FixedFor(fixes, query) : null;
                    return new VulnerabilityDto
                    {
                        Id = v.Shown, OsvId = v.Id, Score = v.Score, Severity = Severity(v, thresholds), Summary = v.Summary, Details = v.Details,
                        Fixed = fixedIn, NoFix = fixedIn is null && v.Fixes is not null && query is not null, Published = v.Published,
                        Links = osvSite is null ? [] : VulnerabilityLinks.For(osvSite, v.Id, v.Shown, query?.Ecosystem)
                    };
                })
                .OrderByDescending(v => v.Severity).ThenByDescending(v => v.Score ?? -1).ThenBy(v => v.Id, StringComparer.Ordinal)
        ];
    }

    /// <summary>Plain rating of a database ("critical", "HIGH", "Important", "MODERATE", "medium", "low", "negligible").</summary>
    public static VulnerabilitySeverity Rating(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "critical" => VulnerabilitySeverity.Critical,
        "high" or "important" => VulnerabilitySeverity.High,
        "medium" or "moderate" => VulnerabilitySeverity.Medium,
        "low" or "negligible" => VulnerabilitySeverity.Low,
        _ => VulnerabilitySeverity.Unknown
    };

    /// <summary>
    ///     CVSS v3.0 / v3.1 base score of a vector ("CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:H/I:H/A:H" → 9.8), according to the FIRST
    ///     specification; null if the vector is incomplete.
    /// </summary>
    public static double? Cvss3(string vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if (!vector.StartsWith("CVSS:3.", StringComparison.Ordinal))
            return null;
        var metrics = vector.Split('/').Skip(1).Select(p => p.Split(':')).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        string? M(string name) => metrics.GetValueOrDefault(name);
        var changed = M("S") switch { "C" => true, "U" => false, _ => (bool?)null };
        double? av = M("AV") switch { "N" => 0.85, "A" => 0.62, "L" => 0.55, "P" => 0.2, _ => null };
        double? ac = M("AC") switch { "L" => 0.77, "H" => 0.44, _ => null };
        double? pr = M("PR") switch { "N" => 0.85, "L" => changed == true ? 0.68 : 0.62, "H" => changed == true ? 0.5 : 0.27, _ => null };
        double? ui = M("UI") switch { "N" => 0.85, "R" => 0.62, _ => null };
        double? Cia(string name) => M(name) switch { "H" => 0.56, "L" => 0.22, "N" => 0, _ => null };
        if (changed is not { } scope || av is not { } a || ac is not { } c || pr is not { } p || ui is not { } u || Cia("C") is not { } conf || Cia("I") is not { } integ
            || Cia("A") is not { } avail)
            return null;
        var iss = 1 - (1 - conf) * (1 - integ) * (1 - avail);
        var impact = scope ? 7.52 * (iss - 0.029) - 3.25 * Math.Pow(iss - 0.02, 15) : 6.42 * iss;
        var exploitability = 8.22 * a * c * p * u;
        if (impact <= 0)
            return 0;
        return RoundUp(Math.Min((scope ? 1.08 : 1) * (impact + exploitability), 10));
    }

    /// <summary>Round up to one decimal as in the CVSS 3.1 specification (without floating point error).</summary>
    private static double RoundUp(double value)
    {
        var integer = (long)Math.Round(value * 100000);
        return integer % 10000 == 0 ? integer / 100000.0 : (Math.Floor(integer / 10000.0) + 1) / 10.0;
    }

    /// <summary>Link to the search for a package on the OSV site ("https://osv.dev/list?ecosystem=Ubuntu&amp;q=php7.4").</summary>
    public static string SearchLink(string site, OsvQuery query)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(query);
        var ecosystem = query.Ecosystem.Split(':')[0];
        return $"{site.TrimEnd('/')}/list?ecosystem={Uri.EscapeDataString(ecosystem)}&q={Uri.EscapeDataString(query.Name)}";
    }

    /// <summary>Link to a vulnerability on the OSV site.</summary>
    public static string VulnerabilityLink(string site, string id)
    {
        ArgumentNullException.ThrowIfNull(site);
        return $"{site.TrimEnd('/')}/vulnerability/{Uri.EscapeDataString(id)}";
    }

    private static VulnerabilitySeverity Max(VulnerabilitySeverity a, VulnerabilitySeverity b) => a >= b ? a : b;

    /// <summary>Text on one line (line breaks and repeated spaces reduced to one space).</summary>
    private static string Flat(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Preview: the first sentence, cut at 160 characters (closed line); the full summary is kept apart.</summary>
    private static string FirstSentence(string text)
    {
        var flat = Flat(text);
        var dot = flat.IndexOf(". ", StringComparison.Ordinal);
        var sentence = dot > 0 ? flat[..(dot + 1)] : flat;
        return sentence.Length > 160 ? sentence[..157].TrimEnd() + "..." : sentence;
    }
}
