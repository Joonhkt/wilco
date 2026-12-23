using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Status of a vulnerability for a source package in a Debian release, according to its security tracker.</summary>
public enum DebianTrackerStatus
{
    Open,
    Undetermined,
    Resolved
}

/// <summary>
///     Notice of the Debian security tracker on a vulnerability of a source package in a release ("trixie"): status, fixing version
///     ("0": never affected), urgency ("unimportant", "not yet assigned"…), no security advisory ("no-dsa") and why ("ignored",
///     "postponed"), version in backports.
/// </summary>
public sealed record DebianTrackerEntry(
    string Package,
    string Cve,
    string Release,
    DebianTrackerStatus Status,
    string? Fixed,
    string Urgency,
    bool NoDsa,
    string? NoDsaReason,
    string? Backports);

/// <summary>
///     Debian security tracker (security-tracker.debian.org/tracker/data/json, free, no key): what Debian says about a vulnerability
///     that OSV gives without a fix. Reading of the whole file (≈ 90 MB) keeping only the installed packages; notice applied to each vulnerability
///     (fixable, pending, minor, not affected). Pure core, tested on real responses.
/// </summary>
public static class DebianTrackerRules
{
    /// <summary>Name of each Debian release (the tracker names them this way).</summary>
    private static readonly Dictionary<string, string> _Codenames = new(StringComparer.Ordinal)
    {
        ["10"] = "buster", ["11"] = "bullseye", ["12"] = "bookworm", ["13"] = "trixie", ["14"] = "forky", ["15"] = "duke"
    };

    /// <summary>Debian release of an OSV ecosystem ("Debian:13" → "trixie"), null: not Debian or unknown version.</summary>
    public static string? Release(string? ecosystem) =>
        ecosystem is { } e && e.StartsWith("Debian:", StringComparison.Ordinal) && _Codenames.TryGetValue(e[7..], out var name) ? name : null;

    /// <summary>
    ///     Notices kept from the tracker file: source packages of <paramref name="packages" />, releases of <paramref name="releases" />, vulnerabilities
    ///     named "CVE-…". Read as the text goes, one package at a time (the rest is skipped).
    /// </summary>
    public static IReadOnlyList<DebianTrackerEntry> Parse(ReadOnlySpan<byte> json, IReadOnlySet<string> packages, IReadOnlySet<string> releases)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(releases);
        var entries = new List<DebianTrackerEntry>();
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 16 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("objet attendu");
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var package = reader.GetString() ?? "";
            reader.Read();
            if (!packages.Contains(package) || reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            using var document = JsonDocument.ParseValue(ref reader);
            foreach (var cve in document.RootElement.EnumerateObject())
            {
                if (!cve.Name.StartsWith("CVE-", StringComparison.Ordinal) || cve.Value.ValueKind != JsonValueKind.Object
                    || !cve.Value.TryGetProperty("releases", out var list) || list.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var release in list.EnumerateObject().Where(r => releases.Contains(r.Name) && r.Value.ValueKind == JsonValueKind.Object))
                    entries.Add(Entry(package, cve.Name, release.Name, release.Value));
            }
        }

        return entries;
    }

    private static DebianTrackerEntry Entry(string package, string cve, string release, JsonElement value)
    {
        var status = JsonRead.Str(value, "status") switch
        {
            "resolved" => DebianTrackerStatus.Resolved,
            "undetermined" => DebianTrackerStatus.Undetermined,
            _ => DebianTrackerStatus.Open
        };
        string? backports = null;
        if (value.TryGetProperty("repositories", out var repositories) && repositories.ValueKind == JsonValueKind.Object)
            backports = repositories.EnumerateObject().Where(r => r.Name == release + "-backports" && r.Value.ValueKind == JsonValueKind.String)
                .Select(r => r.Value.GetString()).FirstOrDefault();
        return new DebianTrackerEntry(package, cve, release, status, JsonRead.Str(value, "fixed_version"), JsonRead.Str(value, "urgency") ?? "",
            value.TryGetProperty("nodsa", out _), JsonRead.Str(value, "nodsa_reason") is { Length: > 0 } reason ? reason : null, backports);
    }

    /// <summary>Key of a notice: "package|CVE|release".</summary>
    public static string Key(string package, string cve, string release) => $"{package}|{cve}|{release}";

    /// <summary>Page of a vulnerability on the tracker ("https://security-tracker.debian.org/tracker/CVE-2026-54369"), null without a CVE number or a site.</summary>
    public static string? Link(string? site, string id) =>
        string.IsNullOrWhiteSpace(site) || !IsWebAddress(site) || !id.StartsWith("CVE-", StringComparison.Ordinal) ? null : $"{site.Trim().TrimEnd('/')}/{Uri.EscapeDataString(id)}";

    // Only an http(s) address becomes a link: a "javascript:" saved before the settings check never runs on click.
    private static bool IsWebAddress(string site) =>
        site.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase) || site.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Debian notice applied to an OSV vulnerability for the installed version of the source package:
    ///     <list type="bullet">
    ///         <item>OSV already gives a fixing version: counted, fixable;</item>
    ///         <item>fixed by Debian ("resolved"): not affected if the installed version already is (or "0", never affected), otherwise
    ///         fixable by the Debian version (OSV lagging: fix released);</item>
    ///         <item>open: minor if Debian considers it unimportant, without follow-up or without security advisory (ignored, postponed); otherwise pending;</item>
    ///         <item>unknown to the tracker: pending.</item>
    ///     </list>
    ///     The tracker page and the backports version (lead) are added.
    /// </summary>
    public static VulnerabilityDto Apply(VulnerabilityDto vulnerability, DebianTrackerEntry? entry, string installed, string? site)
    {
        ArgumentNullException.ThrowIfNull(vulnerability);
        ArgumentNullException.ThrowIfNull(installed);
        var shown = vulnerability with { Tracker = Link(site, vulnerability.Id) };
        if (vulnerability.Fixed is not null || vulnerability.FixedBy is not null)
            return shown;
        if (entry is null)
            return shown with { State = VulnerabilityState.Waiting };
        if (entry.Status == DebianTrackerStatus.Resolved)
        {
            return entry.Fixed is not { Length: > 0 } fix || fix == "0" || PackageVersions.Dpkg(fix, installed) <= 0
                ? shown with { State = VulnerabilityState.NotAffected }
                : shown with { State = VulnerabilityState.Counted, Fixed = fix, NoFix = false };
        }

        var hints = entry.Backports is { } backports && PackageVersions.Dpkg(backports, installed) > 0
            ? [string.Format(CultureInfo.CurrentCulture, Messages.Vuln_Hint_Backports, backports, entry.Release + "-backports")]
            : Array.Empty<string>();
        var reason = MinorReason(entry);
        return shown with { State = reason is null ? VulnerabilityState.Waiting : VulnerabilityState.Minor, Reason = reason, Hints = [.. shown.Hints, .. hints] };
    }

    /// <summary>Why Debian considers it minor (unimportant, no security follow-up, ignored, postponed, no advisory), null: it awaits a fix.</summary>
    public static string? MinorReason(DebianTrackerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Urgency switch
        {
            "unimportant" => Messages.Vuln_Minor_Unimportant,
            "end-of-life" => Messages.Vuln_Minor_EndOfLife,
            _ when !entry.NoDsa => null,
            _ => entry.NoDsaReason switch
            {
                "ignored" => Messages.Vuln_Minor_Ignored,
                "postponed" => Messages.Vuln_Minor_Postponed,
                _ => Messages.Vuln_Minor_NoDsa
            }
        };
    }
}
