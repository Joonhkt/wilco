using Entities.Models;

namespace Entities.Settings;

/// <summary>Backup of the host configuration to the PBS: every night, time, copies kept, maximum duration.</summary>
public static class SauvegardeHoteSettings
{
    public static readonly SettingDefinition Nightly = new(
        "hotes.sauvegarde.actif", SettingGroups.Backups, "Sauvegarde des nœuds : chaque nuit",
        "Configuration de chaque nœud joint par la clé SSH (cluster, réseau, clés SSH, /etc, /root, cron) envoyée au PBS par défaut du datacenter.",
        SettingType.Boolean, "true", Order: 400);

    public static readonly SettingDefinition Time = new(
        "hotes.sauvegarde.heure", SettingGroups.Backups, "Sauvegarde des nœuds : heure",
        "Heure de la sauvegarde de nuit, au format HH:MM (heure du serveur de {app}).",
        SettingType.Text, "03:10", Max: 5, Order: 405);

    public static readonly SettingDefinition Keep = new(
        "hotes.sauvegarde.copies", SettingGroups.Backups, "Sauvegarde des nœuds : copies gardées",
        "Copies gardées par nœud dans le PBS (les plus anciennes sont purgées) ; c'est aussi le nombre de nuits du damier.",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "copies", Order: 410);

    public static readonly SettingDefinition MaxMinutes = new(
        "hotes.sauvegarde.duree-max", SettingGroups.Backups, "Sauvegarde des nœuds : durée maximale",
        "Au-delà, une sauvegarde ou une restauration d'un nœud est abandonnée et notée en échec.",
        SettingType.Integer, "30", Min: 1, Max: 240, Unit: "min", Order: 415);
}
