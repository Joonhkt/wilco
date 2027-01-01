using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Summary of the audit chain for the wilco status: intact, or line of the first break other than "key changed"; key changed (signed
///     lines that no longer verify with the current key); breaks other than "key changed".
/// </summary>
public sealed record EtatChaine(bool Intact, long? BreakLine, bool KeyChanged = false, bool OtherBreaks = true);

/// <summary>
///     Pure core of the "wilco status" page: level of the lines, silence of a connector, expiry of a certificate
///     and alerts (the same that Health picks up). No reading here: the service gathers the measurements, these rules judge them.
/// </summary>
public static partial class EtatWilcoRules
{
    /// <summary>Line of a reachable component: orange above the slowness threshold, red if unreachable.</summary>
    public static EtatNiveau LinkLevel(bool reachable, long? pingMs, long slowMs) =>
        !reachable ? EtatNiveau.Down : pingMs is { } ping && ping > slowMs ? EtatNiveau.Slow : EtatNiveau.Ok;

    /// <summary>
    ///     Silent connector: tunnel down for at least the threshold (or never seen). An open tunnel is never silent: the connection is kept
    ///     alive by the protocol (keepalive), a silence of orders is not a silence of the connector.
    /// </summary>
    public static bool IsSilent(bool connected, DateTimeOffset? lastContact, DateTimeOffset now, TimeSpan after) =>
        !connected && (lastContact is not { } last || now - last >= after);

    /// <summary>
    ///     Time without a successful exchange with the portal (view pushed then acknowledged): since the last exchange, or since the core started as long
    ///     as none took place (the first link round does not count as a silence).
    /// </summary>
    public static TimeSpan PortalSilence(DateTimeOffset? lastExchange, DateTimeOffset coreStart, DateTimeOffset now) =>
        now - (lastExchange is { } last && last > coreStart ? last : coreStart);

    /// <summary>
    ///     Silent portal: no successful exchange for at least the threshold, link open or not (an open link that no longer exchanges also lets the
    ///     clients' view age).
    /// </summary>
    public static bool IsPortalSilent(DateTimeOffset? lastExchange, DateTimeOffset coreStart, DateTimeOffset now, TimeSpan after) =>
        PortalSilence(lastExchange, coreStart, now) >= after;

    /// <summary>Whole days before expiry (negative: expired); null without a known expiry.</summary>
    public static long? DaysLeft(DateTimeOffset? expires, DateTimeOffset now) =>
        expires is { } at ? (long)Math.Floor((at - now).TotalDays) : null;

    /// <summary>PostgreSQL version number from <c>version()</c> ("PostgreSQL 17.2 (Debian…)" gives "17.2"); null if unreadable.</summary>
    public static string? PostgresVersion(string? banner) =>
        banner is not null && PostgresBanner().Match(banner) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>
    ///     Alerts at the top of the page, in order: production without isolation, silent connectors, certificates close to expiry, audit chain.
    /// </summary>
    /// <param name="pieces">Measured components.</param>
    /// <param name="prodWithoutIsolation">Production datacenters served by the connector of the core's stack.</param>
    /// <param name="chain">Summary of the audit chain, null if unknown (no alert on a doubt).</param>
    /// <param name="now">Now.</param>
    /// <param name="muteAfter">Threshold of the silence of a connector.</param>
    /// <param name="certificateDays">Alert threshold of a certificate, in days.</param>
    /// <param name="portalTrimmed">Clients whose portal view was lightened to fit in a message.</param>
    /// <param name="portalDropped">Clients (or the directory) left out of the portal push, too large even lightened.</param>
    /// <param name="portalMuteAfter">Threshold of the portal silence; null: no "silent portal" alert.</param>
    /// <param name="coreStart">Core startup, from which the silence of a never reached portal is counted.</param>
    /// <param name="outboundLoopback">"Loopback allowed" startup option active: warning at the top.</param>
    /// <param name="auditFailedAt">Last line of the audit log that could not be written; null: none.</param>
    public static IReadOnlyList<EtatAlerteDto> Alerts(IReadOnlyList<EtatPieceDto> pieces, IReadOnlyList<string> prodWithoutIsolation, EtatChaine? chain,
        DateTimeOffset now, TimeSpan muteAfter, long certificateDays, IReadOnlyList<string>? portalTrimmed = null, IReadOnlyList<string>? portalDropped = null,
        TimeSpan? portalMuteAfter = null, DateTimeOffset? coreStart = null, bool outboundLoopback = false, DateTimeOffset? auditFailedAt = null)
    {
        var alerts = new List<EtatAlerteDto>();
        if (outboundLoopback)
            alerts.Add(new EtatAlerteDto { Kind = EtatAlerteKind.OutboundLoopbackAllowed, Severity = HealthSeverity.Warning });
        if (prodWithoutIsolation.Count > 0)
            alerts.Add(new EtatAlerteDto
            {
                Kind = EtatAlerteKind.ProdWithoutIsolation, Severity = HealthSeverity.Warning,
                Subject = string.Join(", ", prodWithoutIsolation.Order(StringComparer.OrdinalIgnoreCase))
            });

        foreach (var piece in pieces.Where(p => p is { Kind: EtatPieceKind.Connector, Local: false, Level: EtatNiveau.Down }))
        {
            if (!IsSilent(false, piece.LastContact, now, muteAfter))
                continue;
            alerts.Add(new EtatAlerteDto
            {
                Kind = EtatAlerteKind.ConnectorSilent, Severity = HealthSeverity.Warning, PieceId = piece.Id, Subject = piece.Name,
                Value = piece.LastContact is { } last ? (long)(now - last).TotalMinutes : null, At = piece.LastContact
            });
        }

        // Silent portal: the cut link was only visible on the diagram; the clients' people keep a view that ages.
        if (portalMuteAfter is { } portalAfter && pieces.FirstOrDefault(p => p.Kind == EtatPieceKind.Portal) is { } portalPiece
            && IsPortalSilent(portalPiece.LastContact, coreStart ?? now, now, portalAfter))
            alerts.Add(new EtatAlerteDto
            {
                Kind = EtatAlerteKind.PortalSilent, Severity = HealthSeverity.Warning, PieceId = portalPiece.Id, Subject = portalPiece.Name,
                Value = (long)PortalSilence(portalPiece.LastContact, coreStart ?? now, now).TotalMinutes, At = portalPiece.LastContact
            });

        foreach (var piece in pieces.Where(p => p.CertificateExpires is not null))
        {
            var days = DaysLeft(piece.CertificateExpires, now)!.Value;
            if (days > certificateDays)
                continue;
            alerts.Add(new EtatAlerteDto
            {
                Kind = EtatAlerteKind.CertificateExpiring, Severity = days <= 0 ? HealthSeverity.Critical : HealthSeverity.Warning, PieceId = piece.Id,
                Subject = piece.Name, Value = Math.Max(0, days), At = piece.CertificateExpires
            });
        }

        // Portal view too large: the left out ones first (they receive nothing any more), otherwise the lightened ones.
        if (portalDropped is { Count: > 0 } || portalTrimmed is { Count: > 0 })
        {
            var dropped = portalDropped is { Count: > 0 };
            var names = dropped ? portalDropped! : portalTrimmed!;
            alerts.Add(new EtatAlerteDto
            {
                Kind = EtatAlerteKind.PortalPushTooBig, Severity = dropped ? HealthSeverity.Critical : HealthSeverity.Warning, PieceId = "portal",
                Subject = string.Join(", ", names.Order(StringComparer.Ordinal)), Value = names.Count
            });
        }

        if (chain is { Intact: false, KeyChanged: true })
            alerts.Add(new EtatAlerteDto { Kind = EtatAlerteKind.AuditKeyChanged, Severity = HealthSeverity.Critical });
        if (chain is { Intact: false, OtherBreaks: true })
            alerts.Add(new EtatAlerteDto { Kind = EtatAlerteKind.AuditChainBroken, Severity = HealthSeverity.Critical, Value = chain.BreakLine });
        if (auditFailedAt is { } failed)
            alerts.Add(new EtatAlerteDto { Kind = EtatAlerteKind.AuditNotWritten, Severity = HealthSeverity.Critical, At = failed });
        return alerts;
    }

    [GeneratedRegex(@"PostgreSQL\s+(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresBanner();
}
