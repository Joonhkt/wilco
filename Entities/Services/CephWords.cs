using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A row of the Placement groups tab: label, cumulated PGs, raw Ceph states (tooltip), healthy or not.</summary>
public sealed record CephPgLine(string Label, int Count, string States, bool Clean);

/// <summary>
///     Ceph vocabulary in plain sentences: check codes (POOL_TOO_FEW_PGS…) and placement group states
///     ("active+clean"…); the raw code stays in the tooltip. Pure core, tested.
/// </summary>
public static partial class CephWords
{
    private static readonly IReadOnlyDictionary<string, string> _Checks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["OSD_DOWN"] = "Disque Ceph (OSD) arrêté",
        ["OSD_HOST_DOWN"] = "Nœud Ceph arrêté",
        ["OSD_NEARFULL"] = "Disque Ceph presque plein",
        ["OSD_BACKFILLFULL"] = "Disque Ceph trop plein pour recevoir des données",
        ["OSD_FULL"] = "Disque Ceph plein : écritures bloquées",
        ["POOL_NEARFULL"] = "Pool presque plein",
        ["POOL_FULL"] = "Pool plein : écritures bloquées",
        ["POOL_TOO_FEW_PGS"] = "Trop peu de placement groups dans un pool",
        ["POOL_TOO_MANY_PGS"] = "Trop de placement groups dans un pool",
        ["TOO_FEW_PGS"] = "Trop peu de placement groups",
        ["TOO_MANY_PGS"] = "Trop de placement groups",
        ["PG_DEGRADED"] = "Données avec une copie manquante",
        ["PG_AVAILABILITY"] = "Données momentanément inaccessibles",
        ["PG_DAMAGED"] = "Données abîmées à réparer",
        ["PG_NOT_SCRUBBED"] = "Vérification légère en retard",
        ["PG_NOT_DEEP_SCRUBBED"] = "Vérification complète en retard",
        ["OBJECT_MISPLACED"] = "Données en cours de déplacement",
        ["OSDMAP_FLAGS"] = "Flags posés sur le cluster",
        ["MON_DOWN"] = "Moniteur arrêté",
        ["MON_CLOCK_SKEW"] = "Horloges des moniteurs décalées",
        ["MGR_DOWN"] = "Aucun manager actif",
        ["RECENT_CRASH"] = "Un service Ceph a planté récemment",
        ["SLOW_OPS"] = "Opérations lentes",
        ["POOL_APP_NOT_ENABLED"] = "Pool sans application déclarée",
        ["AUTH_INSECURE_GLOBAL_ID_RECLAIM_ALLOWED"] = "Ancienne authentification encore permise",
        ["MDS_INSUFFICIENT_STANDBY"] = "Pas de serveur CephFS de secours",
        ["MDS_ALL_DOWN"] = "Aucun serveur CephFS actif",
        ["MDS_DEGRADED"] = "CephFS dégradé",
        ["FS_DEGRADED"] = "CephFS dégradé",
        ["FS_WITH_FAILED_MDS"] = "CephFS sans serveur actif",
        ["MDS_SLOW_REQUEST"] = "Requêtes CephFS lentes",
        ["MON_DISK_LOW"] = "Disque d'un moniteur presque plein",
        ["MON_DISK_CRIT"] = "Disque d'un moniteur plein",
        ["OSD_SLOW_PING_TIME_BACK"] = "Réseau Ceph lent",
        ["OSD_SLOW_PING_TIME_FRONT"] = "Réseau Ceph lent",
        ["OSD_NO_DOWN_OUT_INTERVAL"] = "Sortie automatique des OSD désactivée",
        ["OSD_ORPHAN"] = "OSD orphelin",
        ["OSD_OUT_OF_ORDER_FULL"] = "Seuils de remplissage incohérents",
        ["OSD_FLAGS"] = "Flags posés sur un OSD",
        ["OBJECT_UNFOUND"] = "Données introuvables",
        ["PG_RECOVERY_FULL"] = "Reconstruction bloquée : disques pleins",
        ["PG_BACKFILL_FULL"] = "Déplacement bloqué : disques pleins",
        ["PG_SLOW_SNAP_TRIMMING"] = "Purge des snapshots en retard",
        ["POOL_NO_REDUNDANCY"] = "Pool sans copie de secours",
        ["POOL_TARGET_SIZE_BYTES_OVERCOMMITTED"] = "Pools réservés au-delà de la capacité",
        ["POOL_TARGET_SIZE_RATIO_OVERCOMMITTED"] = "Pools réservés au-delà de la capacité",
        ["POOL_BACKFILLFULL"] = "Pool trop plein pour recevoir des données",
        ["BLUESTORE_SLOW_OP_ALERT"] = "Disque lent",
        ["BLUESTORE_SPURIOUS_READ_ERRORS"] = "Lectures de disque à refaire",
        ["BLUEFS_SPILLOVER"] = "Métadonnées d'un OSD débordent sur le disque lent",
        ["BLUESTORE_DISK_SIZE_MISMATCH"] = "Taille de disque incohérente",
        ["DEVICE_HEALTH"] = "Disque en mauvaise santé",
        ["DEVICE_HEALTH_TOOMANY"] = "Trop de disques en mauvaise santé",
        ["MGR_MODULE_ERROR"] = "Module d'un manager en erreur",
        ["MGR_MODULE_DEPENDENCY"] = "Module d'un manager incomplet",
        ["TELEMETRY_CHANGED"] = "Télémétrie à réactiver"
    };

    /// <summary>
    ///     English message of a Ceph check, in French when it is known (number taken from the message); null otherwise: the caller keeps
    ///     Ceph's raw text ("Ceph message"), which also stays as a detail when it is translated.
    /// </summary>
    public static string? CheckMessage(string? code, string? message)
    {
        if (code is null || string.IsNullOrWhiteSpace(message))
            return null;
        var count = LeadingCountRegex().Match(message) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : (int?)null;
        if (count is not { } n)
            return null;
        return code.ToUpperInvariant() switch
        {
            "BLUESTORE_SLOW_OP_ALERT" when message.Contains("slow operation", StringComparison.OrdinalIgnoreCase) =>
                Words.Format(n, T("{0} OSD avec des opérations lentes dans BlueStore@@un"), T("{0} OSD avec des opérations lentes dans BlueStore")),
            "OSD_DOWN" when message.Contains("down", StringComparison.OrdinalIgnoreCase) =>
                Words.Format(n, T("{0} OSD arrêté"), T("{0} OSD arrêtés")),
            "PG_NOT_SCRUBBED" when message.Contains("not scrubbed", StringComparison.OrdinalIgnoreCase) =>
                Words.Format(n, T("{0} PG sans vérification légère à temps"), T("{0} PG sans vérification légère à temps@@pluriel")),
            "PG_NOT_DEEP_SCRUBBED" when message.Contains("not deep-scrubbed", StringComparison.OrdinalIgnoreCase) =>
                Words.Format(n, T("{0} PG sans vérification complète à temps"), T("{0} PG sans vérification complète à temps@@pluriel")),
            "RECENT_CRASH" when message.Contains("crashed", StringComparison.OrdinalIgnoreCase) =>
                Words.Format(n, T("{0} service Ceph a planté récemment"), T("{0} services Ceph ont planté récemment")),
            _ => null
        };
    }

    [GeneratedRegex(@"^(\d+)\s", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingCountRegex();

    /// <summary>Check as a short sentence; an unknown code is left as is (Ceph's English message stays in the detail).</summary>
    public static string Check(string? code) => code is not null && _Checks.TryGetValue(code, out var text) ? text : code ?? "";

    /// <summary>
    ///     Rows of the Placement groups tab: one per label, with the PGs of the Ceph states that mean the same thing cumulated (no more two
    ///     "relocating" rows), in the order received; the raw states stay in the tooltip.
    /// </summary>
    public static IReadOnlyList<CephPgLine> PgLines(IEnumerable<CephPgStateDto> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        return
        [
            .. states.GroupBy(s => PgState(s.State), StringComparer.Ordinal)
                .Select(g => new CephPgLine(g.Key, g.Sum(s => s.Count), string.Join(", ", g.Select(s => s.State)), g.All(s => CephPgStates.IsClean(s.State))))
        ];
    }

    /// <summary>
    ///     State of a placement group in plain words: "active+clean" → "healthy"; otherwise the most serious word (damaged, unreachable, copies
    ///     missing, moving, being checked…).
    /// </summary>
    public static string PgState(string? state)
    {
        var parts = (state ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (parts.Count == 0)
            return "";
        if (parts.Contains("inconsistent") || parts.Contains("damaged"))
            return "abîmés, à réparer";
        if (parts.Contains("down") || parts.Contains("incomplete") || parts.Contains("stale"))
            return "inaccessibles";
        // A PG that is getting going again (peering, activating, right after a move) is not "unreachable".
        if (parts.Contains("peering") || parts.Contains("activating"))
            return "en mise en route";
        if (!parts.Contains("active"))
            return "inaccessibles";
        if (parts.Contains("degraded") || parts.Contains("undersized"))
            return "copie manquante";
        // One label per actual state: in progress or waiting, no more two identical "relocating" rows.
        if (parts.Contains("recovering"))
            return "en reconstruction";
        if (parts.Contains("recovery_wait"))
            return "en attente de reconstruction";
        if (parts.Contains("backfilling"))
            return "en déplacement";
        if (parts.Contains("backfill_wait"))
            return "en attente de déplacement";
        if (parts.Contains("remapped"))
            return "en déplacement";
        if (parts.Contains("scrubbing") || parts.Contains("deep"))
            return parts.Contains("deep") ? "en vérification complète" : "en vérification";
        return parts.Contains("clean") ? "sains" : string.Join(" ", parts);
    }
}
