using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Pure core of the last MCP tools: preview of the release upgrade of a node and line of a Health diagnosis.</summary>
public static partial class InfraMcpRules
{
    /// <summary>
    ///     Identifier of the preview of "Upgrade to 9": what the screen shows before "Run" (versions, prerequisites and their outcome, pve8to9,
    ///     third-party repositories, "Confirm" still valid, blocking reason) and the accepted repositories; it changes as soon as a line changes or
    ///     the confirmation lapses.
    /// </summary>
    public static string MajorPreviewId(string datacenterId, string node, NodeMajorUpgradeDto state, IEnumerable<string> keepRepos,
        IReadOnlyDictionary<string, string>? arrivalStorages = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(keepRepos);
        var i = CultureInfo.InvariantCulture;
        return McpPreviewRules.Id("start_node_major_upgrade", datacenterId,
        [
            "from=" + state.From, "to=" + state.To, "blocked=" + state.Blocked, "validated=" + (state.ValidatedAt is not null ? "1" : "0"),
            "pve8to9=" + (state.Pve8to9 is { } report ? string.Create(i, $"{report.Passed}/{report.Warnings}/{report.Failures}/{report.Error}") : ""),
            .. state.Prerequisites.Select(p => $"check={p.Label}:{p.Status}"),
            .. state.Repos.Select(r => $"repo={r.Name}:{r.Current}"),
            .. keepRepos.Select(k => "keep=" + k.Trim()),
            .. (arrivalStorages ?? new Dictionary<string, string>()).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"arrival={a.Key}={a.Value}")
        ], node, false);
    }

    /// <summary>Line of the preview: the retained destination storages ("pve2=local-lvm"), nothing without a choice.</summary>
    public static string? ArrivalStoragesLine(IReadOnlyDictionary<string, string> arrivalStorages) =>
        arrivalStorages.Count == 0
            ? null
            : string.Format(C, Messages.Mcp_Trous_ArrivalStorages, string.Join(", ", arrivalStorages.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}")));

    /// <summary>Lines of a raw data file: the final line ending does not count as one more line.</summary>
    public static IReadOnlyList<string> RawLines(string text)
    {
        var lines = (text ?? "").Split('\n', StringSplitOptions.TrimEntries).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>Request of a deep scrub: a PG or a pool, an empty field being equivalent to an absent field.</summary>
    public static CephScrubRequest ScrubRequest(string? pg, string? pool) => new() { Pg = TextRules.NullIfBlank(pg), Pool = TextRules.NullIfBlank(pool) };

    /// <summary>
    ///     Test of a connection by the tool: to the address of a registered datacenter, its fallback addresses and its pinned CA are taken over,
    ///     as on the screen (otherwise the destination "changes" and its stored secret is refused); to another address, neither of them.
    /// </summary>
    public static DatacenterUpsertRequest DatacenterTest(DatacenterDto? saved, string apiUrl, string apiAccount, string? tokenSecret, bool verifyTls,
        string? tlsFingerprint)
    {
        var same = saved is not null && string.Equals(Validation.ProxmoxValidator.NormalizeUrl(apiUrl), Validation.ProxmoxValidator.NormalizeUrl(saved.ApiUrl),
            StringComparison.Ordinal);
        return new DatacenterUpsertRequest
        {
            Name = saved?.Name ?? "test", ApiUrl = apiUrl.Trim(), TokenId = apiAccount.Trim(), TokenSecret = TextRules.NullIfBlank(tokenSecret),
            VerifyTls = verifyTls, TlsFingerprint = TextRules.NullIfBlank(tlsFingerprint), FallbackUrls = same ? saved!.FallbackUrls : [],
            TlsCaCertificate = same ? saved!.TlsCaCertificate : null
        };
    }

    /// <summary>
    ///     Host given by its name to an SSH tool, which is that of both a PBS and a visible datacenter: "ambiguous" refusal (null otherwise);
    ///     the identifier of the PBS or the number of the datacenter settles it.
    /// </summary>
    public static string? AmbiguousHost(string host, string pbsId, DatacenterDto? datacenter) =>
        datacenter is null || string.Equals(host.Trim(), pbsId, StringComparison.Ordinal)
            ? null
            : string.Format(C, Messages.Mcp_SNoeuds_AmbiguousHost, host.Trim(), pbsId, datacenter.Number);

    /// <summary>A line of light Health diagnosis: the point (check, object), the cause, the suggested action.</summary>
    public static string HealthFixRow(HealthFixDto fix, bool onPbs = false)
    {
        ArgumentNullException.ThrowIfNull(fix);
        var point = string.IsNullOrWhiteSpace(fix.Subject) ? fix.Check : fix.Check + " / " + fix.Subject;
        return point + " : " + HealthFix(fix, onPbs).ReplaceLineEndings(" | ");
    }

    /// <summary>
    ///     Destination storages given as text "node=storage" (pve2=local-lvm), one per destination node, like the choices of the window;
    ///     null if an entry is unreadable or if a node is given twice.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? ArrivalStorages(IEnumerable<string>? entries)
    {
        var read = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries ?? [])
        {
            var parts = (entry ?? "").Split('=', 2);
            if (parts.Length != 2 || parts[0].Trim().Length == 0 || parts[1].Trim().Length == 0 || !read.TryAdd(parts[0].Trim(), parts[1].Trim()))
                return null;
        }

        return read;
    }

    /// <summary>"Upgrade the release" of a VM: what the button offers (from which version to which), or that it is not offered.</summary>
    public static string DistOffer(DistUpgradeOfferDto offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return offer.Offered ? string.Format(C, Messages.Mcp_Trous_OfferYes, offer.From, offer.To) : Messages.Mcp_Trous_OfferNo;
    }
}
