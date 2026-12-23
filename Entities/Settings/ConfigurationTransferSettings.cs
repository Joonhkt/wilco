using Entities.Models;

namespace Entities.Settings;

/// <summary>Administration › Export / Import: export and import of the configuration.</summary>
public static class ConfigurationTransferSettings
{
    public static readonly SettingDefinition ImportMaxMegabytes = new(
        "securite.configuration.import-max", SettingGroups.Security, "Taille maximale d'un fichier de configuration importé",
        "Au-delà, le fichier est refusé avant toute lecture ; chaque fichier du paquet est aussi borné, une fois décompressé.",
        SettingType.Integer, "50", Min: 1, Max: 2048, Unit: "Mo", Public: true, Order: 370);

    public static readonly SettingDefinition PasswordMinLength = new(
        "securite.configuration.mot-de-passe-min", SettingGroups.Security, "Longueur minimale du mot de passe d'export",
        "Un export aux secrets chiffrés (et la base complète) exige un mot de passe d'au moins cette longueur.",
        SettingType.Integer, "8", Min: 8, Max: 128, Unit: "caractères", Public: true, Order: 373);

    public static readonly SettingDefinition CipherMinutes = new(
        "securite.configuration.cle-minutes", SettingGroups.Security, "Durée de garde de la clé d'un fichier importé",
        "Après la saisie du mot de passe d'export, la clé dérivée reste en mémoire ce temps (vérifier, changer de mode, importer), puis elle est oubliée.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "minutes", Order: 374);

    public static readonly SettingDefinition ImportErrorsShown = new(
        "securite.configuration.erreurs-affichees", SettingGroups.Security, "Erreurs listées pour un fichier de configuration refusé",
        "Un fichier refusé liste ses erreurs ensemble, au plus ce nombre, puis le nombre des autres.",
        SettingType.Integer, "50", Min: 1, Max: 500, Order: 375);

    public static readonly SettingDefinition BackupsKept = new(
        "securite.configuration.sauvegardes-gardees", SettingGroups.Security, "Sauvegardes automatiques gardées avant un import de la base",
        "Une sauvegarde de toute la base est faite avant chaque remplacement ; au-delà de ce nombre, les plus anciennes sont effacées.",
        SettingType.Integer, "3", Min: 1, Max: 50, Order: 371);

    public static readonly SettingDefinition BackupsDays = new(
        "securite.configuration.sauvegardes-jours", SettingGroups.Security, "Durée de garde des sauvegardes automatiques",
        "Une sauvegarde d'avant import plus vieille est effacée, même si le nombre gardé n'est pas atteint.",
        SettingType.Integer, "30", Min: 1, Max: 3650, Unit: "jours", Order: 372);
}
