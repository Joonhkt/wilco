using System.Text.RegularExpressions;
using System.Net;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>TLS policy of a datacenter or of a PBS, from the safest to the least safe.</summary>
public enum TlsPolicy
{
    /// <summary>Pinned cluster CA: any certificate it signs (any node, renewed certificate).</summary>
    CaPinned,

    /// <summary>Pinned SHA-256 fingerprint: this certificate only.</summary>
    FingerprintPinned,

    /// <summary>Certificate verified by the system authorities.</summary>
    SystemVerified,

    /// <summary>Certificate accepted without verification.</summary>
    Unverified
}

/// <summary>State of an entry URL (main or fallback) according to the last check of the connection.</summary>
public enum EntryState
{
    /// <summary>Not checked yet.</summary>
    Unknown,

    Up,
    Down
}

/// <summary>Link of the access diagram, from the application to a datacenter or a PBS.</summary>
public enum AccessLink
{
    /// <summary>Not checked yet: gray line.</summary>
    Unknown,

    /// <summary>The main URL serves the requests: solid green line.</summary>
    Primary,

    /// <summary>A fallback URL serves the requests (the main one does not answer): orange dashes.</summary>
    Fallback,

    /// <summary>No URL answers: red dots.</summary>
    Down
}

/// <summary>Roughly what the status block of a card says (the text is in the markup).</summary>
public enum EndpointHeadline
{
    /// <summary>Not checked yet (infrastructure just added, API startup).</summary>
    Unchecked,

    /// <summary>Unreachable, token or certificate refused.</summary>
    Unreachable,

    /// <summary>Entry URLs that answer out of the total ("2/3 URLs"), when one of them is silent or a fallback URL serves.</summary>
    Entries,

    /// <summary>Cluster nodes ("3 nodes", "2/3 nodes").</summary>
    Nodes,

    /// <summary>Datastores visible to the token of a PBS.</summary>
    Datastores,

    /// <summary>Reachable, without a readable count (PBS whose datastore list is unreadable).</summary>
    Reachable
}

/// <summary>Entry URL of a datacenter or of a PBS seen by the access diagram and the card.</summary>
/// <param name="Url">Full URL.</param>
/// <param name="Index">0: main URL; 1 to 4: fallback URLs, in the order they are tried.</param>
/// <param name="Serving">It serves the requests.</param>
/// <param name="State">Last known state.</param>
/// <param name="LatencyMs">Response time at the last check, if it answered.</param>
/// <param name="Error">Reason for the failure, if it did not answer.</param>
public sealed record EntryView(string Url, int Index, bool Serving, EntryState State, long? LatencyMs, string? Error)
{
    public bool IsPrimary => Index == 0;

    /// <summary>Host and port, without the domain ("pve-paris-01:8006").</summary>
    public string Compact => InfrastructureRules.CompactHost(Url);

    /// <summary>Full host and port ("pve-paris-01.example.local:8006").</summary>
    public string HostPort => InfrastructureRules.HostPort(Url);
}

/// <summary>Summary of a card: what to show in big, the count, the version, the ping, the fallback URL in use, the worst problem.</summary>
public sealed record EndpointSummary(
    InfraState State,
    EndpointHeadline Headline,
    int Count,
    int Total,
    string? Version,
    long? LatencyMs,
    EntryView? Via,
    string? Issue);

/// <summary>
///     Pure core of the Infrastructure page (connection cards and access diagram): TLS policy, entry URLs and their state, link of the
///     diagram, summary of a card, from the configuration of a datacenter or of a PBS and its last connection check
///     (<see cref="InfraStatusDto" />, the one of the header badges). No network, no clock.
/// </summary>
public static partial class InfrastructureRules
{
    public static TlsPolicy Tls(DatacenterDto endpoint) =>
        endpoint.TlsCaCertificate is not null ? TlsPolicy.CaPinned
        : endpoint.TlsFingerprint is not null ? TlsPolicy.FingerprintPinned
        : endpoint.VerifyTls ? TlsPolicy.SystemVerified
        : TlsPolicy.Unverified;

    /// <summary>Short label of the TLS policy (card, panel of the diagram, export).</summary>
    public static string TlsLabel(TlsPolicy policy) => policy switch
    {
        TlsPolicy.CaPinned => Messages.Ui_Tls_CaPinned,
        TlsPolicy.FingerprintPinned => Messages.Ui_Tls_FingerprintPinned,
        TlsPolicy.SystemVerified => Messages.Ui_Tls_SystemVerified,
        _ => Messages.Ui_Tls_Unverified
    };

    /// <summary>Icon of the TLS policy: verified badge (CA), pin (fingerprint), shield (system), crossed-out shield (none).</summary>
    public static string TlsIcon(TlsPolicy policy) => policy switch
    {
        TlsPolicy.CaPinned => "bi-patch-check-fill",
        TlsPolicy.FingerprintPinned => "bi-pin-angle-fill",
        TlsPolicy.SystemVerified => "bi-shield-check",
        _ => "bi-shield-exclamation"
    };

    /// <summary>Host and port of a URL ("pve1.example.local:8006"); the URL as is if it is unreadable.</summary>
    public static string HostPort(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}" : url;

    /// <summary>Short name of a host: the first label of a DNS name ("pve-paris-01"), an IP address in full.</summary>
    public static string ShortHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        var host = uri.Host;
        return IPAddress.TryParse(host.Trim('[', ']'), out _) ? host : host.Split('.')[0];
    }

    /// <summary>Description of a card to display: a hyphen stuck to its two words ("pve-demo1..3") becomes a non-breaking hyphen, so that
    /// the line breaks at spaces and never at the hyphen (C19); a hyphen surrounded by spaces stays as is.</summary>
    public static string KeepWordsTogether(string text) => GluedHyphenRegex().Replace(text, "\u2011");

    [GeneratedRegex(@"(?<=\S)-(?=\S)")]
    private static partial Regex GluedHyphenRegex();

    /// <summary>Short name and port ("pve-paris-01:8006").</summary>
    public static string CompactHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsDefaultPort ? $"{ShortHost(url)}:{uri.Port}" : ShortHost(url);

    /// <summary>Name of the token, after the "!" ("wilco" for "wilco@pve!wilco").</summary>
    public static string TokenName(string tokenId)
    {
        var bang = tokenId.LastIndexOf('!');
        return bang >= 0 && bang < tokenId.Length - 1 ? tokenId[(bang + 1)..] : tokenId;
    }

    /// <summary>
    ///     Entry URLs in the order they are tried (main then fallbacks), with their state. The connection check measures each URL
    ///     when there are several; with a single one, its state is that of the infrastructure. Without a check, the state seen by the API
    ///     requests (<see cref="DatacenterDto.EntryPoints" />): URL down since, active URL.
    /// </summary>
    public static IReadOnlyList<EntryView> Entries(DatacenterDto endpoint, InfraStatusDto? status)
    {
        List<string> urls = [endpoint.ApiUrl, .. endpoint.FallbackUrls];
        var entries = new List<EntryView>(urls.Count);
        for (var i = 0; i < urls.Count; i++)
        {
            var url = urls[i];
            var ping = status?.Entries.FirstOrDefault(e => SameUrl(e.Url, url));
            var known = endpoint.EntryPoints.FirstOrDefault(e => SameUrl(e.Url, url));
            EntryState state;
            long? latency = null;
            string? error = null;
            if (ping is not null)
            {
                state = ping.Error is null ? EntryState.Up : EntryState.Down;
                latency = ping.LatencyMs;
                error = ping.Error;
            }
            else if (urls.Count == 1 && status is { State: not InfraState.Unknown })
            {
                state = status.State == InfraState.Down ? EntryState.Down : EntryState.Up;
                latency = state == EntryState.Up ? status.LatencyMs : null;
                error = state == EntryState.Down ? FirstIssue(status) : null;
            }
            else if (known?.DownSince is not null)
            {
                state = EntryState.Down;
                error = known.LastError;
            }
            else
                state = known?.LastSuccess is not null ? EntryState.Up : EntryState.Unknown;

            entries.Add(new EntryView(url, i, false, state, latency, error));
        }

        var serving = ServingIndex(entries, endpoint, status);
        return serving < 0 ? entries : [.. entries.Select(e => e.Index == serving ? e with { Serving = true } : e)];
    }

    /// <summary>
    ///     Link of the diagram: red when no URL answers, orange when a fallback URL serves, green when it is the main one, gray as long
    ///     as nothing is checked.
    /// </summary>
    public static AccessLink Link(IReadOnlyList<EntryView> entries)
    {
        if (entries.Count > 0 && entries.All(e => e.State == EntryState.Down))
            return AccessLink.Down;
        var serving = entries.FirstOrDefault(e => e.Serving);
        return serving is null || serving.State == EntryState.Unknown ? AccessLink.Unknown
            : serving.IsPrimary ? AccessLink.Primary
            : AccessLink.Fallback;
    }

    /// <summary>
    ///     Summary of a card: unreachable; URLs that answer out of the total when one is silent or a fallback URL serves; otherwise the
    ///     nodes of a datacenter (online out of the total if some are missing) or the visible datastores of a PBS. The version and the ping are those
    ///     of the URL that answered; the problem is the worst of the check (degraded or unreachable).
    /// </summary>
    public static EndpointSummary Summary(DatacenterDto endpoint, InfraStatusDto? status)
    {
        var entries = Entries(endpoint, status);
        var state = status?.State ?? InfraState.Unknown;
        var issue = state is InfraState.Degraded or InfraState.Down ? FirstIssue(status!) : null;
        var via = entries.FirstOrDefault(e => e is { Serving: true, IsPrimary: false });
        var down = entries.Count(e => e.State == EntryState.Down);
        var latency = status?.LatencyMs ?? entries.FirstOrDefault(e => e.Serving)?.LatencyMs;

        if (state == InfraState.Down || (entries.Count > 0 && down == entries.Count))
            return new EndpointSummary(InfraState.Down, EndpointHeadline.Unreachable, 0, entries.Count, null, null, null, issue);
        if (state == InfraState.Unknown && down == 0 && via is null)
            return new EndpointSummary(InfraState.Unknown, EndpointHeadline.Unchecked, 0, entries.Count, null, null, null, null);

        // A state known from the API requests (URL down) without a check: orange, as the badge would say it.
        var shown = state == InfraState.Unknown ? InfraState.Degraded : state;
        if (down > 0 || via is not null)
            return new EndpointSummary(shown, EndpointHeadline.Entries, entries.Count - down, entries.Count, status?.Version, latency, via, issue);
        if (endpoint.Kind == EndpointKind.Pbs)
        {
            return status?.DatastoreCount is { } stores
                ? new EndpointSummary(shown, EndpointHeadline.Datastores, stores, stores, status.Version, latency, null, issue)
                : new EndpointSummary(shown, EndpointHeadline.Reachable, 0, 0, status?.Version, latency, null, issue);
        }

        var total = status?.NodesTotal ?? 0;
        return total > 0
            ? new EndpointSummary(shown, EndpointHeadline.Nodes, status!.NodesOnline, total, status.Version, latency, null, issue)
            : new EndpointSummary(shown, EndpointHeadline.Reachable, 0, 0, status?.Version, latency, null, issue);
    }

    /// <summary>
    ///     Serving URL: the one the check says is active if it answers, otherwise the one the API says is active if it is not down,
    ///     otherwise the first one that answers; -1 if nothing is known or everything is down.
    /// </summary>
    private static int ServingIndex(IReadOnlyList<EntryView> entries, DatacenterDto endpoint, InfraStatusDto? status)
    {
        if (status?.Entries.FirstOrDefault(e => e.Active) is { } active
            && entries.FirstOrDefault(e => SameUrl(e.Url, active.Url)) is { State: not EntryState.Down } fromStatus)
            return fromStatus.Index;
        if (status?.ActiveUrl is { } activeUrl && status.State is not (InfraState.Unknown or InfraState.Down)
            && entries.FirstOrDefault(e => SameUrl(e.Url, activeUrl)) is { State: not EntryState.Down } fromUrl)
            return fromUrl.Index;
        if (endpoint.EntryPoints.FirstOrDefault(e => e.Active) is { } known
            && entries.FirstOrDefault(e => SameUrl(e.Url, known.Url)) is { State: EntryState.Up } fromApi)
            return fromApi.Index;
        return entries.FirstOrDefault(e => e.State == EntryState.Up)?.Index ?? -1;
    }

    private static string? FirstIssue(InfraStatusDto status) => status.Issues.Count > 0 ? status.Issues[0].Text : null;

    private static bool SameUrl(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
