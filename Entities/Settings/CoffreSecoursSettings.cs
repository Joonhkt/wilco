using Entities.Models;

namespace Entities.Settings;

/// <summary>Security: vault backup code (attempts, lockout, refresh of the encrypted copy).</summary>
public static class CoffreSecoursSettings
{
    public static readonly SettingDefinition Attempts = new(
        "securite.coffre.secours-essais", SettingGroups.Security, "Code de secours du coffre : essais avant blocage",
        "Codes faux acceptés avant de bloquer la restauration du coffre par le code de secours.",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "essais", Order: 150);

    public static readonly SettingDefinition LockMinutes = new(
        "securite.coffre.secours-blocage", SettingGroups.Security, "Code de secours du coffre : durée du blocage",
        "Après trop de codes faux, la restauration par le code de secours est refusée pendant cette durée.",
        SettingType.Integer, "15", Min: 1, Max: 1440, Unit: "min", Order: 151);

    public static readonly SettingDefinition RefreshMinutes = new(
        "securite.coffre.secours-copie", SettingGroups.Security, "Code de secours du coffre : copie remise à jour",
        "Tant que le coffre est là, la copie chiffrée par le code de secours reprend ses secrets à cet intervalle.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 152);
}
