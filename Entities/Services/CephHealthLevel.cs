using System.Text.Json.Serialization;
using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Ceph health level shown on screen (overview tile, Ceph page, OSD window).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephLevel>))]
public enum CephLevel
{
    /// <summary>Ceph unreadable or unknown status.</summary>
    Unknown,

    /// <summary>HEALTH_OK, data complete.</summary>
    Ok,

    /// <summary>HEALTH_WARN without degraded data (late check, flag, recent crash…).</summary>
    Watch,

    /// <summary>Degraded data: PGs not healthy, OSD or monitor out of service.</summary>
    Degraded,

    /// <summary>HEALTH_ERR.</summary>
    Error
}

/// <summary>
///     Single rule for Ceph health on screen (pure core, tested): "In error" for HEALTH_ERR, "Degraded" as soon as a PG does not have
///     all its copies or an OSD or a monitor is out of service (even under HEALTH_WARN), "To watch" for a plain HEALTH_WARN
///     (including PGs that are only misplaced), "Healthy" otherwise. Degraded and In error are red.
/// </summary>
public static class CephHealthLevel
{
    public static CephLevel Of(string? health, int pgsTotal, int pgsComplete, int osdsDown, int monsDown) => health switch
    {
        null => CephLevel.Unknown,
        CephHealth.Err => CephLevel.Error,
        _ when pgsComplete < pgsTotal || osdsDown > 0 || monsDown > 0 => CephLevel.Degraded,
        CephHealth.Warn => CephLevel.Watch,
        CephHealth.Ok => CephLevel.Ok,
        _ => CephLevel.Unknown
    };

    /// <summary>Level of the Ceph view (Ceph page, OSD window); unreadable: unknown.</summary>
    public static CephLevel Of(CephOverviewDto overview) =>
        !overview.Available
            ? CephLevel.Unknown
            : Of(overview.Health, overview.Pgs.Total, overview.Pgs.Complete, overview.Osds.Down, overview.Monitors.Count(m => !m.InQuorum));

    /// <summary>Level of a datacenter's summary (overview tile, Ceph card).</summary>
    public static CephLevel Of(CephDatacenterDto ceph) => Of(ceph.Health, ceph.PgsTotal, ceph.PgsComplete ?? ceph.PgsClean, ceph.Osds?.Down ?? 0, ceph.MonsDown);

    /// <summary>Word shown: "Healthy", "To watch", "Degraded", "In error", "?".</summary>
    public static string Word(CephLevel level) => level switch
    {
        CephLevel.Ok => Entities.Localization.Text.T("Sain"),
        CephLevel.Watch => Entities.Localization.Text.T("À surveiller"),
        CephLevel.Degraded => Entities.Localization.Text.T("Dégradé"),
        CephLevel.Error => Entities.Localization.Text.T("En erreur"),
        _ => "?"
    };

    /// <summary>Phrase d'explication (infobulle).</summary>
    public static string Text(CephLevel level) => level switch
    {
        CephLevel.Ok => Entities.Localization.Text.T("Sain : toutes les données ont leurs copies, rien à signaler."),
        CephLevel.Watch => Entities.Localization.Text.T("À surveiller : les données sont complètes, mais une vérification demande un regard."),
        CephLevel.Degraded => Entities.Localization.Text.T("Dégradé : des données n'ont pas toutes leurs copies, ou un disque ou un moniteur est hors service."),
        CephLevel.Error => Entities.Localization.Text.T("En erreur : des données sont ou risquent d'être inaccessibles, à traiter tout de suite."),
        _ => Entities.Localization.Text.T("Statut inconnu.")
    };

    /// <summary>Tint: ok, warn, bad (Degraded and In error), unknown.</summary>
    public static string Tone(CephLevel level) => level switch
    {
        CephLevel.Ok => "ok",
        CephLevel.Watch => "warn",
        CephLevel.Degraded or CephLevel.Error => "bad",
        _ => "unknown"
    };

    /// <summary>Badge class (<c>ceph-health-*</c> from proxmox.css).</summary>
    public static string Css(CephLevel level) => level switch
    {
        CephLevel.Ok => "ceph-health-ok",
        CephLevel.Watch => "ceph-health-warn",
        CephLevel.Degraded or CephLevel.Error => "ceph-health-err",
        _ => "ceph-health-unknown"
    };

    /// <summary>Bootstrap icon.</summary>
    public static string Icon(CephLevel level) => level switch
    {
        CephLevel.Ok => "bi-check-circle-fill",
        CephLevel.Watch => "bi-exclamation-triangle-fill",
        CephLevel.Degraded or CephLevel.Error => "bi-x-octagon-fill",
        _ => "bi-question-circle"
    };
}
