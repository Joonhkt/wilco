using Entities.Models;

namespace Entities.Services;

/// <summary>Tone of a severity, common to the checks (health), a client's controls and Ceph.</summary>
public enum SeverityKind
{
    /// <summary>Nothing read (control without response, unreadable Ceph).</summary>
    Unknown,

    Ok,
    Warning,
    Critical
}

/// <summary>
///     Severities to a single tone (G7 of the refactoring): health, a client's controls and the Ceph status give Ok, Warning or
///     Critical; the pages derive their class from it with <see cref="Word" /> ("ok", "warning", "critical", "unknown") or with
///     <see cref="Bootstrap" /> ("success", "warning", "danger", "muted").
/// </summary>
public static class SeverityTone
{
    /// <summary>Health check: nothing or an information, it is fine.</summary>
    public static SeverityKind Of(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => SeverityKind.Critical,
        HealthSeverity.Warning => SeverityKind.Warning,
        _ => SeverityKind.Ok
    };

    /// <summary>A client's control (VPN, certificate, availability); not read: unknown.</summary>
    public static SeverityKind Of(ClientCheckLevel? level) => level switch
    {
        ClientCheckLevel.Critical => SeverityKind.Critical,
        ClientCheckLevel.Warning => SeverityKind.Warning,
        ClientCheckLevel.Ok => SeverityKind.Ok,
        _ => SeverityKind.Unknown
    };

    /// <summary>Ceph status: "to watch" is a warning, degraded or in error is critical.</summary>
    public static SeverityKind Of(CephLevel level) => level switch
    {
        CephLevel.Ok => SeverityKind.Ok,
        CephLevel.Watch => SeverityKind.Warning,
        CephLevel.Degraded or CephLevel.Error => SeverityKind.Critical,
        _ => SeverityKind.Unknown
    };

    /// <summary>Word of a page's class (<c>cc-level-ok</c>, <c>dcs-tone-critical</c>…).</summary>
    public static string Word(SeverityKind tone) => tone switch
    {
        SeverityKind.Ok => "ok",
        SeverityKind.Warning => "warning",
        SeverityKind.Critical => "critical",
        _ => "unknown"
    };

    /// <summary>Bootstrap-style color (<c>text-danger</c>, <c>badge-success</c>…); unknown: muted.</summary>
    public static string Bootstrap(SeverityKind tone) => tone switch
    {
        SeverityKind.Ok => "success",
        SeverityKind.Warning => "warning",
        SeverityKind.Critical => "danger",
        _ => "muted"
    };
}
