using Entities.Models;

namespace Entities.Settings;

/// <summary>Files of a PBS backup (page › Backups › Browse files): opening timeout, search ceilings.</summary>
public static class FichiersSauvegardeSettings
{
    public static readonly SettingDefinition OpenSeconds = new(
        "sauvegardes.fichiers.delai-ouverture", SettingGroups.Backups, "Fichiers d'une sauvegarde : délai d'ouverture",
        "Temps laissé à Proxmox pour ouvrir une sauvegarde PBS et lire un dossier (la première ouverture démarre une petite VM de lecture, 30 s environ).",
        SettingType.Integer, "120", Min: 10, Max: 600, Unit: "s", Order: 112);

    public static readonly SettingDefinition SearchFolders = new(
        "sauvegardes.fichiers.recherche-dossiers", SettingGroups.Backups, "Fichiers d'une sauvegarde : dossiers lus par une recherche",
        "Plafond des dossiers parcourus par une recherche dans le dossier ouvert et ses sous-dossiers ; au-delà, la recherche s'arrête et le dit.",
        SettingType.Integer, "200", Min: 10, Max: 2000, Order: 113);

    public static readonly SettingDefinition SearchResults = new(
        "sauvegardes.fichiers.recherche-resultats", SettingGroups.Backups, "Fichiers d'une sauvegarde : résultats d'une recherche",
        "Plafond des résultats montrés par une recherche dans les fichiers d'une sauvegarde.",
        SettingType.Integer, "100", Min: 10, Max: 1000, Order: 114);

    public static readonly SettingDefinition ReaderIdleMinutes = new(
        "sauvegardes.fichiers.lecture-inactive", SettingGroups.Backups, "Fichiers d'une sauvegarde : fermeture d'une lecture inactive",
        "Temps après lequel Proxmox referme la lecture d'une sauvegarde laissée ouverte (« Parcourir les fichiers ») ; tant qu'elle est ouverte, "
        + "cette sauvegarde ne peut pas être supprimée : le refus dit dans combien de temps réessayer.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "min", Order: 115);
}
