using static Entities.Localization.Text;

namespace Wilco.Pages.Ceph;

/// <summary>What each Ceph flag does, in plain words (Ceph page and window that sets or removes it); failing that, Proxmox's description.</summary>
internal static class CephFlagTexts
{
    public static string Of(string name, string? description) => name switch
    {
        "noout" => T("Les OSD arrêtés ne sont pas sortis du cluster : utile pendant une maintenance, à retirer juste après."),
        "norebalance" => T("Rééquilibrage des PG suspendu."),
        "norecover" => T("Reconstruction suspendue : les données dégradées le restent."),
        "nobackfill" => T("Backfill suspendu : les données mal placées ne bougent plus."),
        "noscrub" => T("Scrub désactivé (vérification légère des copies)."),
        "nodeep-scrub" => T("Deep scrub désactivé (relecture complète des copies)."),
        "noup" => T("Les OSD ne peuvent pas démarrer."),
        "nodown" => T("Pannes ignorées : un OSD mort n'est pas marqué down."),
        "noin" => T("Un OSD sorti n'est pas réintégré à son redémarrage."),
        "pause" => T("Lectures et écritures suspendues : tout le stockage est figé."),
        "notieragent" => T("Cache tiering suspendu."),
        _ => description ?? ""
    };
}
