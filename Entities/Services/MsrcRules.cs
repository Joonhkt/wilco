using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Exact Windows build read in the VM (SSH key script): CurrentBuild and UBR ("20348.2700"), version ("22H2",
///     ReleaseId before 20H2), installation ("Server", "Server Core", "Client"), edition, registry name, architecture ("AMD64").
/// </summary>
public sealed record WindowsBuild(int Build, int Ubr, string Version, string Installation, string Edition, string ProductName, string Architecture)
{
    /// <summary>"20348.2700".</summary>
    public string Shown => string.Create(CultureInfo.InvariantCulture, $"{Build}.{Ubr}");
}

/// <summary>A monthly MSRC document (/cvrf/v3.0/updates): identifier ("2026-Oct"), publication, last revision.</summary>
public sealed record MsrcUpdate(string Id, DateTimeOffset Released, string Revised);

/// <summary>Fix of a vulnerability (Remediation "Vendor Fix"): KB, build that fixes it ("10.0.20348.5761"), superseded KBs, products.</summary>
public sealed record MsrcFix(string Kb, string? FixedBuild, IReadOnlyList<string> Supersedes, IReadOnlyList<string> Products);

/// <summary>Vulnerability of an MSRC document: CVE, title, fixes, MSRC rating ("Critical") and CVSS score of each product.</summary>
public sealed record MsrcCve(
    string Cve,
    string Title,
    IReadOnlyList<MsrcFix> Fixes,
    IReadOnlyDictionary<string, string> Severity,
    IReadOnlyDictionary<string, double> Score);

/// <summary>MSRC document reduced to Windows systems: identifier, publication, revision, products (no. → name), vulnerabilities.</summary>
public sealed record MsrcDocument(
    string Id,
    DateTimeOffset Released,
    string Revised,
    IReadOnlyDictionary<string, string> Products,
    IReadOnlyList<MsrcCve> Cves);

/// <summary>Windows vulnerabilities of a VM: MSRC product ("Windows Server 2022"), vulnerabilities of the missing KBs, KB to install (the most recent).</summary>
public sealed record MsrcResult(string Product, IReadOnlyList<VulnerabilityDto> Vulnerabilities, string? LatestKb)
{
    /// <summary>KBs that are enough to fix everything: the missing ones, without those that another missing one supersedes (the most recent cumulative first).</summary>
    public IReadOnlyList<string> Kbs { get; init; } = [];
}

/// <summary>
///     Windows vulnerabilities (MSRC database, Microsoft's public CVRF API): list of monthly documents, document reduced to Windows systems
///     (products with CPE "o:microsoft:windows"), MSRC product of a VM (name, build, installation, architecture), vulnerabilities whose KB is missing.
///     Patch Tuesday is cumulative: a vulnerability is covered when the VM build (CurrentBuild.UBR) reaches the one that fixes it, when
///     its KB is installed, or a KB that supersedes it ("Supercedence" chain). Pure core, tested.
/// </summary>
public static partial class MsrcRules
{
    /// <summary>First version of the SSH key script that reads the Windows build and KBs.</summary>
    public const int Since = 24;

    /// <summary>Page of a vulnerability in Microsoft's security update guide.</summary>
    public const string GuideLink = "https://msrc.microsoft.com/update-guide/vulnerability/";

    private const string WindowsCpe = "cpe:2.3:o:microsoft:windows";

    /// <summary>"Vendor Fix" remediation of the CVRF (the others: help link, KB page).</summary>
    private const int VendorFix = 2;

    /// <summary>"Severity" threat of the CVRF (the others: impact, exploitation).</summary>
    private const int SeverityThreat = 3;

    /// <summary>Page of a vulnerability on the MSRC guide.</summary>
    public static string Link(string cve) => GuideLink + Uri.EscapeDataString(cve);

    /// <summary>"20348|2700|21H2|Server|ServerStandard|Windows Server 2022 Standard|AMD64" ("winver=" line); null: unreadable.</summary>
    public static WindowsBuild? ParseBuild(string? value)
    {
        var fields = (value ?? "").Split('|');
        if (fields.Length < 2 || !int.TryParse(fields[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var build) || build <= 0)
            return null;
        var ubr = int.TryParse(fields[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? u : 0;
        string Field(int i) => fields.Length > i ? Clip(fields[i].Trim()) : "";
        return new WindowsBuild(build, ubr, Field(2), Field(3), Field(4), Field(5), Field(6));
    }

    /// <summary>"KB5041160" from Get-HotFix (case ignored); null: something else ("File 1" of old systems).</summary>
    public static string? HotFix(string? value) =>
        KbRegex().Match((value ?? "").Trim()) is { Success: true } m ? "KB" + m.Groups["n"].Value : null;

    /// <summary>Monthly security documents ("… Security Updates"), from newest to oldest; the Mariner notes are discarded.</summary>
    public static IReadOnlyList<MsrcUpdate> ParseUpdates(string json)
    {
        using var document = JsonDocument.Parse(json);
        var list = new List<MsrcUpdate>();
        foreach (var item in document.RootElement.GetProperty("value").EnumerateArray())
        {
            if (JsonRead.Str(item, "ID") is not { Length: > 0 } id || JsonRead.Str(item, "DocumentTitle") is not { } title
                                                         || !title.EndsWith("Security Updates", StringComparison.Ordinal)
                                                         || Date(JsonRead.Str(item, "InitialReleaseDate")) is not { } released)
                continue;
            list.Add(new MsrcUpdate(id, released, JsonRead.Str(item, "CurrentReleaseDate") ?? ""));
        }

        return [.. list.OrderByDescending(u => u.Released)];
    }

    /// <summary>CVRF document reduced to Windows systems (products, vulnerabilities fixed by a KB); advisories without a CVE ("ADV…") are discarded.</summary>
    public static MsrcDocument ParseDocument(JsonElement root)
    {
        var tracking = root.GetProperty("DocumentTracking");
        var id = tracking.TryGetProperty("Identification", out var ident) && ident.TryGetProperty("ID", out var idNode) ? JsonRead.Str(idNode, "Value") ?? "" : "";
        var products = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("ProductTree", out var tree) && tree.TryGetProperty("FullProductName", out var names))
        {
            foreach (var product in names.EnumerateArray())
            {
                if (JsonRead.Str(product, "ProductID") is { Length: > 0 } pid && JsonRead.Str(product, "Value") is { Length: > 0 } name
                                                                      && JsonRead.Str(product, "CPE")?.StartsWith(WindowsCpe, StringComparison.OrdinalIgnoreCase) == true)
                    products[pid] = name;
            }
        }

        var cves = new List<MsrcCve>();
        if (root.TryGetProperty("Vulnerability", out var vulnerabilities))
        {
            foreach (var vulnerability in vulnerabilities.EnumerateArray())
            {
                if (JsonRead.Str(vulnerability, "CVE") is not { } cve || !cve.StartsWith("CVE-", StringComparison.Ordinal))
                    continue;
                var fixes = new List<MsrcFix>();
                foreach (var remediation in Array(vulnerability, "Remediations"))
                {
                    if (!remediation.TryGetProperty("Type", out var type) || type.GetInt32() != VendorFix)
                        continue;
                    var ids = Ids(remediation).Where(products.ContainsKey).ToList();
                    if (ids.Count == 0 || Kb(remediation.TryGetProperty("Description", out var description) ? JsonRead.Str(description, "Value") : null) is not { } kb)
                        continue;
                    var supersedes = (JsonRead.Str(remediation, "Supercedence") ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
                        .Select(Kb).OfType<string>().ToList();
                    fixes.Add(new MsrcFix(kb, JsonRead.Str(remediation, "FixedBuild") is { Length: > 0 } fixedBuild ? fixedBuild : null, supersedes, ids));
                }

                if (fixes.Count == 0)
                    continue;
                var severity = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var threat in Array(vulnerability, "Threats"))
                {
                    if (threat.TryGetProperty("Type", out var type) && type.GetInt32() == SeverityThreat
                                                                      && threat.TryGetProperty("Description", out var d) && JsonRead.Str(d, "Value") is { Length: > 0 } rating)
                        foreach (var pid in Ids(threat).Where(products.ContainsKey))
                            severity[pid] = rating;
                }

                var score = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var set in Array(vulnerability, "CVSSScoreSets"))
                {
                    if (set.TryGetProperty("BaseScore", out var b) && b.ValueKind == JsonValueKind.Number)
                        foreach (var pid in Ids(set).Where(products.ContainsKey))
                            score[pid] = b.GetDouble();
                }

                var title = vulnerability.TryGetProperty("Title", out var t) ? JsonRead.Str(t, "Value") ?? "" : "";
                cves.Add(new MsrcCve(cve, Clip(title), fixes, severity, score));
            }
        }

        return new MsrcDocument(id, Date(JsonRead.Str(tracking, "InitialReleaseDate")) ?? DateTimeOffset.MinValue, JsonRead.Str(tracking, "CurrentReleaseDate") ?? "", products, cves);
    }

    /// <summary>Document kept in the database (compact JSON of <see cref="MsrcDocument" />).</summary>
    public static string Serialize(MsrcDocument document) => JsonSerializer.Serialize(document);

    /// <summary>Document read back from the database; null: unreadable.</summary>
    public static MsrcDocument? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<MsrcDocument>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     MSRC product of a VM: "Windows Server 2022" ("(Server Core installation)" without a desktop), "Windows 11 Version 24H2 for
    ///     x64-based Systems"; null: system that MSRC does not name that way (Windows 8.1, Server "version 23H2").
    /// </summary>
    public static string? ProductName(GuestOsRelease? os, WindowsBuild build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var caption = os?.Pretty is { Length: > 0 } pretty ? pretty : build.ProductName;
        if (ServerRegex().Match(caption) is { Success: true } server)
            return $"Windows Server {server.Groups["y"].Value}{(server.Groups["r2"].Success ? " R2" : "")}"
                   + (string.Equals(build.Installation, "Server Core", StringComparison.OrdinalIgnoreCase) ? " (Server Core installation)" : "");
        if (caption.Contains("Server", StringComparison.OrdinalIgnoreCase) || build.Build < 10240 || build.Version.Length == 0)
            return null;
        var arch = build.Architecture.ToUpperInvariant() switch
        {
            "ARM64" => "ARM64-based Systems",
            "X86" => "32-bit Systems",
            _ => "x64-based Systems"
        };
        return $"Windows {(build.Build >= 22000 ? "11" : "10")} Version {build.Version} for {arch}";
    }

    /// <summary>
    ///     Does the document cover this build? true: the VM already has the most recent fix of the document for its product (older
    ///     documents are covered too, the cumulative replaces them); false: it is missing; null: the product is not in it.
    /// </summary>
    public static bool? Covers(MsrcDocument document, string product, WindowsBuild build)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(build);
        var ids = Ids(document, product);
        if (ids.Count == 0)
            return null;
        return document.Cves.SelectMany(c => c.Fixes).Where(f => f.Products.Any(ids.Contains)).All(f => BuildCovers(f.FixedBuild, build) != false);
    }

    /// <summary>
    ///     Windows vulnerabilities of a VM: those of its product for which no fix is covered (build reached, KB installed or superseded by an
    ///     installed KB), once per CVE (the most recent document counts), from the most to the least severe; the most recent KB that
    ///     is missing. Null: product absent from the documents read.
    /// </summary>
    public static MsrcResult? Missing(string product, WindowsBuild build, IReadOnlySet<string> installed, IEnumerable<MsrcDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(build);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(documents);
        var docs = documents.Select(d => (Doc: d, Ids: Ids(d, product))).Where(d => d.Ids.Count > 0).OrderByDescending(d => d.Doc.Released).ToList();
        if (docs.Count == 0)
            return null;
        var replaces = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var fix in docs.SelectMany(d => d.Doc.Cves.SelectMany(c => c.Fixes).Where(f => f.Products.Any(d.Ids.Contains))))
        {
            if (!replaces.TryGetValue(fix.Kb, out var set))
                replaces[fix.Kb] = set = new HashSet<string>(StringComparer.Ordinal);
            set.UnionWith(fix.Supersedes);
        }

        // Installed KBs and all those they supersede ("Supercedence" chain).
        var covered = new HashSet<string>(installed, StringComparer.Ordinal);
        var queue = new Queue<string>(covered);
        while (queue.TryDequeue(out var kb))
        {
            foreach (var older in replaces.GetValueOrDefault(kb) ?? [])
                if (covered.Add(older))
                    queue.Enqueue(older);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<(VulnerabilityDto Dto, MsrcFix Fix)>();
        foreach (var (doc, ids) in docs)
        {
            foreach (var cve in doc.Cves)
            {
                var fixes = cve.Fixes.Where(f => f.Products.Any(ids.Contains)).ToList();
                if (fixes.Count == 0 || !seen.Add(cve.Cve))
                    continue;
                if (fixes.Any(f => BuildCovers(f.FixedBuild, build) == true || covered.Contains(f.Kb)))
                    continue;
                var fix = fixes.OrderByDescending(f => f.FixedBuild ?? "", Comparer<string>.Create(SoftwareVersions.Compare)).First();
                var rating = ids.Select(cve.Severity.GetValueOrDefault).FirstOrDefault(r => r is not null);
                double? score = ids.Where(cve.Score.ContainsKey).Select(i => (double?)cve.Score[i]).FirstOrDefault();
                missing.Add((new VulnerabilityDto
                {
                    Id = cve.Cve, OsvId = cve.Cve, Score = score, Severity = Severity(rating), Summary = cve.Title, FixedBy = fix.Kb, Link = Link(cve.Cve)
                }, fix));
            }
        }

        var newest = missing.Select(m => m.Fix).OrderByDescending(f => f.FixedBuild ?? "", Comparer<string>.Create(SoftwareVersions.Compare)).Select(f => f.Kb)
            .Distinct(StringComparer.Ordinal).ToList();
        // A missing KB superseded (step by step) by another missing one is not to be installed: the most recent wins.
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kb in newest)
        {
            var chain = new Queue<string>(replaces.GetValueOrDefault(kb) ?? []);
            while (chain.TryDequeue(out var older))
                if (replaced.Add(older))
                    foreach (var next in replaces.GetValueOrDefault(older) ?? [])
                        chain.Enqueue(next);
        }

        return new MsrcResult(product,
            [.. missing.Select(m => m.Dto).OrderByDescending(v => v.Severity).ThenByDescending(v => v.Score ?? -1).ThenBy(v => v.Id, StringComparer.Ordinal)],
            newest.FirstOrDefault()) { Kbs = [.. newest.Where(kb => !replaced.Contains(kb))] };
    }

    /// <summary>
    ///     Windows vulnerabilities added to the reading of a VM: the system shows its build ("2022 (build 20348.2700)"), the vulnerabilities of the
    ///     missing KBs, their risk and the KB to install; without a build read (script too old) or with a product unknown to MSRC, the reason
    ///     ("not checked"). A Linux VM, or MSRC never read (<paramref name="documents" /> empty), keeps its reading.
    /// </summary>
    public static GuestSoftwareDto Apply(GuestSoftwareDto dto, GuestSoftwareRead read, IReadOnlyCollection<MsrcDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(documents);
        if (read.Os?.Id != "windows" && read.Manager != "windows")
            return dto;
        if (read.Windows is not { } build)
            return dto with { Notice = dto.Notice ?? string.Format(CultureInfo.CurrentCulture, Messages.Software_WindowsNotRead, Since) };
        var product = ProductName(read.Os, build);
        var result = product is null || documents.Count == 0 ? null : Missing(product, build, read.HotFixes, documents);
        var notice = dto.Notice;
        if (documents.Count > 0 && result is null)
            notice ??= string.Format(CultureInfo.CurrentCulture, Messages.Software_WindowsUnsupported, product ?? read.Os?.Pretty ?? build.ProductName);
        var software = dto.Software.Select(s =>
        {
            if (s.Category != SoftwareCategory.System)
                return s;
            var shown = s with { Version = string.Format(CultureInfo.InvariantCulture, "{0} (build {1})", s.Version, build.Shown) };
            if (result is null)
                return shown;
            var count = result.Vulnerabilities.Count;
            var severity = count > 0 ? result.Vulnerabilities.Max(v => v.Severity) : VulnerabilitySeverity.Unknown;
            return shown with
            {
                Vulnerabilities = result.Vulnerabilities, Count = count, Severity = severity,
                Risk = VulnerabilityRules.Risk(severity, count, s.Support.State == SupportState.EndOfLife),
                Advice = s.Advice ?? (AdvisedKb(result) is { } kb ? string.Format(CultureInfo.CurrentCulture, Messages.Software_AdviceInstallKb, kb) : null),
                Fix = count > 0 ? Fix(result.Vulnerabilities, result.Kbs, product) : null
            };
        }).ToList();
        return dto with
        {
            Software = software, Notice = notice, Risk = software.Select(s => s.Risk).Append(dto.Risk).Max(), AtRisk = software.Count(s => s.Risk != SoftwareRisk.None)
        };
    }

    /// <summary>
    ///     KB named by "What to do": the first of those that are enough (<see cref="MsrcResult.Kbs" />), the same as "Fix" offers; the
    ///     most recent by build (<see cref="MsrcResult.LatestKb" />) may be superseded by another missing KB, and the window would install
    ///     another one (one KB named, another installed).
    /// </summary>
    public static string? AdvisedKb(MsrcResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Kbs.Count > 0 ? result.Kbs[0] : result.LatestKb;
    }

    /// <summary>
    ///     What to do for a Windows VM: the KBs that are enough (<see cref="MsrcResult.Kbs" />, otherwise those of the vulnerabilities, "fixed by") and
    ///     how many vulnerabilities they fix; the detail button opens the updates window on these KBs only.
    /// </summary>
    public static FixDto Fix(IReadOnlyList<VulnerabilityDto> vulnerabilities, IReadOnlyList<string> kbs, string? system)
    {
        ArgumentNullException.ThrowIfNull(vulnerabilities);
        ArgumentNullException.ThrowIfNull(kbs);
        if (kbs.Count == 0)
            kbs = [.. vulnerabilities.Select(v => v.FixedBy).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        return new FixDto
        {
            Windows = true, Package = kbs.Count > 0 ? kbs[0] : null, Packages = kbs, Fixed = vulnerabilities.Count(v => v.FixedBy is not null), Total = vulnerabilities.Count,
            System = system
        };
    }

    /// <summary>MSRC rating → severity: Critical, Important (high), Moderate (medium), Low.</summary>
    public static VulnerabilitySeverity Severity(string? rating) => rating?.Trim().ToLowerInvariant() switch
    {
        "critical" => VulnerabilitySeverity.Critical,
        "important" => VulnerabilitySeverity.High,
        "moderate" => VulnerabilitySeverity.Medium,
        "low" => VulnerabilitySeverity.Low,
        _ => VulnerabilitySeverity.Unknown
    };

    /// <summary>
    ///     Does the VM build reach that of the fix ("10.0.20348.5761")? Same build: UBR compared; more recent build (another version
    ///     of Windows): yes; older: no; unreadable fix build: null (only the KB counts).
    /// </summary>
    private static bool? BuildCovers(string? fixedBuild, WindowsBuild build)
    {
        var parts = (fixedBuild ?? "").Split('.');
        if (parts.Length < 4 || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                             || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ubr))
            return null;
        return number == build.Build ? build.Ubr >= ubr : number < build.Build;
    }

    private static HashSet<string> Ids(MsrcDocument document, string product) =>
        document.Products.Where(p => string.Equals(p.Value, product, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> Ids(JsonElement element) =>
        element.TryGetProperty("ProductID", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Select(i => i.GetString()).OfType<string>()
            : [];

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) =>
        element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];

    /// <summary>"5126655" or "KB5126655" → "KB5126655"; null: not a KB.</summary>
    private static string? Kb(string? text) => HotFix(text);

    /// <summary>MSRC date, with or without a time zone ("2026-10-13T07:00:00": UTC).</summary>
    private static DateTimeOffset? Date(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;

    private static string Clip(string text) => TextRules.Cut(text, 200);

    [GeneratedRegex(@"^(?:KB)?(?<n>[0-9]{6,8})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex KbRegex();

    [GeneratedRegex(@"Windows Server (?<y>[0-9]{4})(?<r2> R2)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ServerRegex();
}
